using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Channels;
using QobearVPN.Core.Geo;
using QobearVPN.Core.Ipc;
using QobearVPN.Core.Models;
using QobearVPN.Core.Native;
using QobearVPN.Core.Probe;
using QobearVPN.Core.Proxy;
using QobearVPN.Core.Relay;
using QobearVPN.Core.Storage;

namespace QobearVPN.Service;

public sealed class TunnelSessionManager : IDisposable
{
    private const string Tag = "SessionMgr";
    private const int StopGraceMs = 5_000;
    private const int ConnectDeadlineMs = 55_000;

    private sealed record InternalCommand(
        PipeConnectCommand? Connect = null,
        bool Disconnect = false,
        Session? Finished = null,
        Session? DeadlineExpired = null
    );

    private readonly WindowsNetworkManager _net;
    private readonly bool _runningAsService;
    private readonly Channel<InternalCommand> _commands = Channel.CreateUnbounded<InternalCommand>();
    private readonly CancellationTokenSource _lifecycleCts = new();
    private readonly object _stateGate = new();

    private OpenVpnConnection _connection = new();
    private Session? _activeSession;
    private Task? _runningTask;
    private uint _lastPhysIf;
    private bool _appliedLocalProxy;

    public event Action<OpenVpnConnection>? StateChanged;
    public event Action<bool, string?>? SystemProxyActionRequested;
    public event Action<bool, string?>? AccountAuthReported;

    public OpenVpnConnection CurrentState
    {
        get { lock (_stateGate) return _connection; }
    }

    public TunnelSessionManager(WindowsNetworkManager net, bool runningAsService)
    {
        _net = net;
        _runningAsService = runningAsService;
        _net.RecoverFromPreviousCrashIfNeeded();
        _lastPhysIf = QobearCoreInterop.GetPhysicalRoute()?.IfIndex ?? 0u;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        _ = Task.Run(CommandLoopAsync);
    }

    public void EnqueueConnect(PipeConnectCommand cmd)
    {
        if (!QobearCoreInterop.IsAvailable())
        {
            UpdateState(_ => new OpenVpnConnection(
                Phase: ConnectionPhase.Error,
                ProfileId: cmd.ProfileId,
                AccountId: cmd.AccountId,
                BypassRegion: cmd.BypassRegion,
                Error: "CORE_UNAVAILABLE",
                UsingService: _runningAsService));
            return;
        }

        if (!CurrentState.Active)
        {
            UpdateState(_ => new OpenVpnConnection(
                Phase: ConnectionPhase.Connecting,
                ProfileId: cmd.ProfileId,
                AccountId: cmd.AccountId,
                BypassRegion: cmd.BypassRegion,
                ConnectionMode: cmd.ConnectionMode,
                ProxyPort: cmd.ProxyPort,
                UsingService: _runningAsService));
        }
        _commands.Writer.TryWrite(new InternalCommand(Connect: cmd));
    }

    public void EnqueueDisconnect()
    {
        _activeSession?.UserStop();
        _commands.Writer.TryWrite(new InternalCommand(Disconnect: true));
    }

    public void ResetNetwork()
    {
        EnqueueDisconnect();
        _net.CleanupTunnelPolicies();
        RequestSystemProxy(false, null);
        ConnectionLogStore.Append(Tag, "Network routes, NRPT DNS, and proxy reset cleanly");
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        var route = QobearCoreInterop.GetPhysicalRoute();
        if (route == null || route.Value.IfIndex == 0) return;
        uint cur = route.Value.IfIndex;
        uint prev = Interlocked.Exchange(ref _lastPhysIf, cur);

        var session = _activeSession;
        var st = CurrentState;
        if (prev > 0 && cur != prev &&
            st.Phase == ConnectionPhase.Connected &&
            session != null &&
            session.Cmd.AutoReconnect &&
            !session.UserStopped)
        {
            ConnectionLogStore.Append(Tag, $"Physical NIC changed ({prev} -> {cur}); reconnecting");
            _commands.Writer.TryWrite(new InternalCommand(Connect: session.Cmd));
        }
    }

    private async Task CommandLoopAsync()
    {
        await foreach (var cmd in _commands.Reader.ReadAllAsync(_lifecycleCts.Token).ConfigureAwait(false))
        {
            try
            {
                if (cmd.DeadlineExpired != null)
                {
                    if (!ReferenceEquals(_activeSession, cmd.DeadlineExpired)) continue;
                    cmd.DeadlineExpired.TimeOut();
                    await JoinRunningWithTimeoutAsync().ConfigureAwait(false);
                    _runningTask = null;
                    _activeSession = null;
                    HandleSessionFinished(cmd.DeadlineExpired, "CONNECT_DEADLINE");
                    continue;
                }

                if (cmd.Finished != null)
                {
                    if (!ReferenceEquals(_activeSession, cmd.Finished)) continue;
                    await JoinRunningWithTimeoutAsync().ConfigureAwait(false);
                    _runningTask = null;
                    _activeSession = null;
                    HandleSessionFinished(cmd.Finished, null);
                    continue;
                }

                _activeSession?.UserStop();
                if (!await JoinRunningWithTimeoutAsync().ConfigureAwait(false))
                {
                    _activeSession?.Abandon();
                }
                _runningTask = null;
                _activeSession = null;
                _net.CleanupTunnelPolicies();
                RequestSystemProxy(false, null);

                if (cmd.Disconnect || cmd.Connect == null)
                {
                    UpdateState(old => new OpenVpnConnection(
                        Phase: ConnectionPhase.Disconnected,
                        BypassRegion: old.BypassRegion,
                        UsingService: _runningAsService));
                    continue;
                }

                StartSession(cmd.Connect);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ConnectionLogStore.Append(Tag, $"Command loop error: {ex.Message}", isError: true);
            }
        }
    }

    private async Task<bool> JoinRunningWithTimeoutAsync()
    {
        var task = _runningTask;
        if (task == null) return true;
        var completed = await Task.WhenAny(task, Task.Delay(StopGraceMs)).ConfigureAwait(false);
        return ReferenceEquals(completed, task);
    }

    private void StartSession(PipeConnectCommand cmd)
    {
        var session = new Session(this, cmd);
        _activeSession = session;

        UpdateState(_ => new OpenVpnConnection(
            Phase: ConnectionPhase.Connecting,
            ProfileId: cmd.ProfileId,
            AccountId: cmd.AccountId,
            BypassRegion: cmd.BypassRegion,
            ConnectionMode: cmd.ConnectionMode,
            ProxyPort: cmd.ProxyPort,
            Detail: cmd.DpiBypassEnabled && cmd.SupportsTcpRelay ? "DPI_RELAY" : "DIRECT",
            UsingService: _runningAsService));

        _runningTask = Task.Run(() => session.RunAsync());

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(ConnectDeadlineMs, session.SessionToken).ConfigureAwait(false);
                var st = CurrentState;
                if (ReferenceEquals(_activeSession, session) &&
                    st.Phase != ConnectionPhase.Connected &&
                    !st.ConnectedAt.HasValue)
                {
                    _commands.Writer.TryWrite(new InternalCommand(DeadlineExpired: session));
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private void HandleSessionFinished(Session finished, string? forcedError)
    {
        _net.CleanupTunnelPolicies();
        RequestSystemProxy(false, null);

        var terminal = finished.TerminalError ?? forcedError;
        if (forcedError != null || terminal != null)
        {
            bool shouldReportError = !finished.UserStopped || finished.TimedOut;
            UpdateState(old => new OpenVpnConnection(
                Phase: shouldReportError && terminal != null ? ConnectionPhase.Error : ConnectionPhase.Disconnected,
                ProfileId: old.ProfileId,
                AccountId: old.AccountId,
                BypassRegion: finished.Cmd.BypassRegion,
                Error: shouldReportError ? terminal : null,
                UsingService: _runningAsService));
        }
        else
        {
            UpdateState(old => new OpenVpnConnection(
                Phase: ConnectionPhase.Disconnected,
                BypassRegion: finished.Cmd.BypassRegion,
                UsingService: _runningAsService));
        }
    }

    private void RequestSystemProxy(bool enable, string? endpoint)
    {
        if (!enable && !_appliedLocalProxy) return;
        _appliedLocalProxy = enable;
        if (_runningAsService)
        {
            SystemProxyActionRequested?.Invoke(enable, endpoint);
        }
        else
        {
            WindowsNetworkManager.SetCurrentUserSystemProxy(enable, endpoint);
        }
    }

    private void UpdateState(Func<OpenVpnConnection, OpenVpnConnection> transform)
    {
        OpenVpnConnection next;
        lock (_stateGate)
        {
            next = transform(_connection);
            _connection = next;
        }
        StateChanged?.Invoke(next);
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _activeSession?.UserStop();
        _net.CleanupTunnelPolicies();
        RequestSystemProxy(false, null);
        _lifecycleCts.Cancel();
        _commands.Writer.TryComplete();
        _lifecycleCts.Dispose();
    }

    private sealed class Session
    {
        private readonly TunnelSessionManager _mgr;
        public PipeConnectCommand Cmd { get; }
        private readonly CancellationTokenSource _sessionCts = new();
        private CancellationTokenSource? _verifyCts;

        private long _nativeHandle;
        private int _stopped;
        private int _userStopped;
        private int _verifyGen;
        private SplitBypassRelay? _relay;
        private LocalProxyServer? _localProxy;
        private volatile WindowsTunnelRouter? _tunnelRouter;
        private (uint IfIndex, ulong IfLuid, string NextHopV4, string LocalIpV4)? _physRoute;
        private long _lastTrafficMs;
        private long _lastRx;
        private long _lastTx;

        public CancellationToken SessionToken => _sessionCts.Token;
        public bool UserStopped => Volatile.Read(ref _userStopped) != 0;
        public bool TimedOut { get; private set; }
        public string? TerminalError { get; private set; }

        public Session(TunnelSessionManager mgr, PipeConnectCommand cmd)
        {
            _mgr = mgr;
            Cmd = cmd;
        }

        public void TimeOut()
        {
            TimedOut = true;
            TerminalError ??= "CONNECT_DEADLINE";
            StopNative();
        }

        public void UserStop()
        {
            Interlocked.Exchange(ref _userStopped, 1);
            StopNative();
        }

        private void StopNative()
        {
            Interlocked.Exchange(ref _stopped, 1);
            _verifyCts?.Cancel();
            if (ReferenceEquals(_mgr._activeSession, this) && _mgr.CurrentState.Active)
            {
                _mgr.UpdateState(old => old with { Phase = ConnectionPhase.Disconnecting });
            }
            long h = Interlocked.Read(ref _nativeHandle);
            if (h != 0) QobearCoreInterop.StopClient(h);
        }

        public void Abandon()
        {
            StopNative();
            _relay?.Dispose(); _relay = null;
            _localProxy?.Dispose(); _localProxy = null;
            _tunnelRouter = null;
            _sessionCts.Cancel();
        }

        public async Task RunAsync()
        {
            try
            {
                var eval = QobearCoreInterop.Evaluate(Cmd.EffectiveConfig);
                if (!string.IsNullOrEmpty(eval))
                {
                    TerminalError = eval;
                    return;
                }
                if (Volatile.Read(ref _stopped) != 0) return;

                _physRoute = QobearCoreInterop.GetPhysicalRoute();
                uint physIf = _physRoute?.IfIndex ?? 0u;

                var resolvedSplit = GeoBypassRouter.ParseSplitRules(
                    Cmd.SplitRules,
                    resolveDomains: Cmd.ConnectionMode == ConnectionMode.Vpn);

                var countryCidrs = GeoBypassRouter.LoadCountryCidrs(Cmd.BypassRegion);
                var bypassCidrs = Cmd.ConnectionMode == ConnectionMode.Proxy
                    ? Array.Empty<string>()
                    : GeoBypassRouter.BuildBypassCidrs(
                            countryCidrs,
                            Cmd.LanBypass,
                            Cmd.SplitMode == SplitTunnelMode.Exclude ? resolvedSplit.Cidrs : null)
                        .Select(c => c.Format())
                        .ToArray();

                string configForConnect = Cmd.EffectiveConfig;
                if (Cmd.DpiBypassEnabled && Cmd.SupportsTcpRelay && Cmd.RelayEndpoints.Count > 0)
                {
                    var eps = Cmd.RelayEndpoints.Select(ep =>
                    {
                        var idx = ep.LastIndexOf(':');
                        return idx > 0 && int.TryParse(ep[(idx + 1)..], out int p)
                            ? (ep[..idx], p)
                            : (ep, Cmd.RelayTargetPort);
                    }).ToArray();

                    _relay = new SplitBypassRelay(
                        eps,
                        Cmd.BypassRegion.EffectiveDpiRelay(true)!,
                        () => physIf);
                    _relay.Start();
                    configForConnect = RewriteRemoteToRelay(configForConnect, _relay.LocalPort, Cmd.ForceTcpForTunnelBear);
                }

                configForConnect = ApplyWindowsSplitConfig(
                    configForConnect,
                    Cmd.ConnectionMode == ConnectionMode.Proxy,
                    Cmd.SplitMode,
                    resolvedSplit);

                if (Volatile.Read(ref _stopped) != 0) return;

                if (Cmd.ConnectionMode == ConnectionMode.Proxy)
                {
                    try
                    {
                        _localProxy = new LocalProxyServer(
                            port: Cmd.ProxyPort,
                            routerProvider: () => _tunnelRouter,
                            adBlockEnabledProvider: () => Cmd.AdBlockEnabled,
                            bypassMatcherProvider: () =>
                            {
                                if (Cmd.SplitMode == SplitTunnelMode.All) return null;
                                var parsed = GeoBypassRouter.ParseSplitRules(Cmd.SplitRules, resolveDomains: false);
                                return parsed.MatchesHostOrIp;
                            },
                            splitModeProvider: () => Cmd.SplitMode);
                        _localProxy.Start();
                    }
                    catch (Exception ex)
                    {
                        ConnectionLogStore.Append(Tag, $"Failed starting local proxy on port {Cmd.ProxyPort}: {ex.Message}", isError: true);
                        TerminalError = "PROXY_BIND_FAILED";
                        return;
                    }
                }

                long handle = QobearCoreInterop.CreateClient();
                if (handle == 0)
                {
                    TerminalError = "CORE_UNAVAILABLE";
                    return;
                }
                Interlocked.Exchange(ref _nativeHandle, handle);
                if (Volatile.Read(ref _stopped) != 0) QobearCoreInterop.StopClient(handle);

                ConnectionLogStore.Append(
                    Tag,
                    $"Starting Windows OpenVPN 3 session ({Cmd.BypassRegion.ToId()}, mode={Cmd.ConnectionMode.ToId()}, bypassRoutes={bypassCidrs.Length})");

                string err = await Task.Run(() => QobearCoreInterop.ConnectClient(
                    handle: handle,
                    ovpnConfig: configForConnect,
                    username: Cmd.Username,
                    password: Cmd.Password,
                    proxyMode: Cmd.ConnectionMode == ConnectionMode.Proxy,
                    physIfIndex: physIf,
                    onEvent: (name, isErr) => OnCoreEvent(name, isErr, bypassCidrs),
                    onLog: line =>
                    {
                        if (ReferenceEquals(_mgr._activeSession, this) && Volatile.Read(ref _stopped) == 0)
                            ConnectionLogStore.Append("OpenVPN3", line);
                    },
                    onTraffic: OnCoreTraffic,
                    onTunnelReady: OnTunnelReady), CancellationToken.None).ConfigureAwait(false);

                if (err == "CREDENTIALS_REJECTED") MarkAuthRejected();
                if (TerminalError == null && !string.IsNullOrEmpty(err)) TerminalError = err;
            }
            catch (Exception ex)
            {
                ConnectionLogStore.Append(Tag, $"Session failure: {ex.Message}", isError: true);
                TerminalError ??= "CONNECTION_FAILED";
            }
            finally
            {
                _verifyCts?.Cancel();
                _relay?.Dispose(); _relay = null;
                _localProxy?.Dispose(); _localProxy = null;
                _tunnelRouter = null;
                _mgr._net.CleanupTunnelPolicies();
                _mgr.RequestSystemProxy(false, null);

                long h = Interlocked.Exchange(ref _nativeHandle, 0L);
                if (h != 0) QobearCoreInterop.ReleaseClient(h);
                _sessionCts.Cancel();
                _mgr._commands.Writer.TryWrite(new InternalCommand(Finished: this));
            }
        }

        private void OnTunnelReady(uint ifIndex, ulong ifLuid, string vpnIp4, string vpnIp6, int mtu)
        {
            if (!ReferenceEquals(_mgr._activeSession, this) || Volatile.Read(ref _stopped) != 0) return;

            IPAddress? ip = CidrPrefix.TryParseIpv4(vpnIp4, out var parsed) ? parsed : null;
            _tunnelRouter = new WindowsTunnelRouter(ifIndex, ip, Cmd.DnsServers);
            ConnectionLogStore.Append(Tag, $"Wintun ready (ifIndex={ifIndex}, ip={vpnIp4}, mtu={mtu})");

            var physLuid = _physRoute?.IfLuid ?? 0UL;
            var physHop = _physRoute?.NextHopV4 ?? string.Empty;
            var countryCidrs = GeoBypassRouter.LoadCountryCidrs(Cmd.BypassRegion);
            var resolvedSplit = GeoBypassRouter.ParseSplitRules(Cmd.SplitRules, resolveDomains: false);
            var bypassCidrs = Cmd.ConnectionMode == ConnectionMode.Proxy
                ? Array.Empty<string>()
                : GeoBypassRouter.BuildBypassCidrs(
                        countryCidrs,
                        Cmd.LanBypass,
                        Cmd.SplitMode == SplitTunnelMode.Exclude ? resolvedSplit.Cidrs : null)
                    .Select(c => c.Format())
                    .ToArray();

            _ = Task.Run(() => _mgr._net.ApplyTunnelPolicies(
                tunLuid: ifLuid,
                proxyMode: Cmd.ConnectionMode == ConnectionMode.Proxy,
                dnsServers: Cmd.DnsServers,
                physLuid: physLuid,
                physNextHopV4: physHop,
                bypassCidrs: bypassCidrs));
        }

        private void OnCoreEvent(string name, bool isError, string[] bypassCidrs)
        {
            if (!ReferenceEquals(_mgr._activeSession, this) || Volatile.Read(ref _stopped) != 0) return;
            ConnectionLogStore.Append("OpenVPN3", $"Event: {name}", isError);

            ConnectionPhase? mapped = name switch
            {
                "CONNECTED" => null,
                "RECONNECTING" or "PAUSE" or "RESOLVE" or "WAIT" or "CONNECTING" =>
                    _mgr.CurrentState.ConnectedAt.HasValue ? ConnectionPhase.Reconnecting : ConnectionPhase.Connecting,
                "DISCONNECTED" => ConnectionPhase.Disconnecting,
                _ => null,
            };

            if (name == "AUTH_FAILED")
            {
                MarkAuthRejected();
            }
            else if (isError && TerminalError == null)
            {
                TerminalError = name is "CERT_VERIFY_FAIL" or "TLS_VERSION_MIN" or "CONNECTION_TIMEOUT" or "NETWORK_UNREACHABLE"
                    ? name
                    : "CONNECTION_FAILED";
            }

            if (mapped.HasValue)
            {
                _mgr.UpdateState(old => old with { Phase = mapped.Value, Detail = name });
            }

            if (name == "CONNECTED")
            {
                TerminalError = null;
                if (!string.IsNullOrEmpty(Cmd.AccountId) &&
                    Cmd.AccountId != "@profile" &&
                    Cmd.AccountId != "@custom")
                {
                    _mgr.AccountAuthReported?.Invoke(true, Cmd.AccountId);
                }

                if (Cmd.ConnectionMode == ConnectionMode.Proxy && Cmd.AutoSystemProxy)
                {
                    _mgr.RequestSystemProxy(true, $"127.0.0.1:{Cmd.ProxyPort}");
                }

                _mgr.UpdateState(old => old with
                {
                    Phase = old.Phase == ConnectionPhase.Reconnecting ? ConnectionPhase.Connecting : old.Phase,
                    Detail = "VERIFYING",
                });

                int gen = Interlocked.Increment(ref _verifyGen);
                _verifyCts?.Cancel();
                _verifyCts = new CancellationTokenSource();
                var vToken = _verifyCts.Token;
                _ = Task.Run(() => VerifyThroughTunnelAsync(gen, vToken), vToken);
            }
            else if (name == "DISCONNECTED")
            {
                _mgr._net.CleanupTunnelPolicies();
                _mgr.RequestSystemProxy(false, null);
            }
        }

        private async Task VerifyThroughTunnelAsync(int generation, CancellationToken ct)
        {
            if (Cmd.ConnectionMode == ConnectionMode.Vpn && Cmd.SplitMode == SplitTunnelMode.Include)
            {
                if (Volatile.Read(ref _stopped) != 0 || !ReferenceEquals(_mgr._activeSession, this) || Volatile.Read(ref _verifyGen) != generation)
                    return;
                _mgr.UpdateState(old => old with
                {
                    Phase = ConnectionPhase.Connected,
                    Detail = null,
                    ConnectedAt = old.ConnectedAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
                ConnectionLogStore.Append(Tag, "Tunnel connected (whitelist split mode)");
                return;
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (ct.IsCancellationRequested || Volatile.Read(ref _stopped) != 0 ||
                    !ReferenceEquals(_mgr._activeSession, this) || Volatile.Read(ref _verifyGen) != generation)
                    return;

                (string Ip, string? Country)? exit = null;
                try
                {
                    exit = Cmd.ConnectionMode == ConnectionMode.Proxy
                        ? await OpenVpnExitProbe.ProbeViaProxyAsync(Cmd.ProxyPort, 6_000, ct).ConfigureAwait(false)
                        : await OpenVpnExitProbe.ProbeDirectVpnAsync(6_000, ct).ConfigureAwait(false);
                }
                catch { }

                if (exit != null)
                {
                    if (Volatile.Read(ref _stopped) != 0 || !ReferenceEquals(_mgr._activeSession, this) || Volatile.Read(ref _verifyGen) != generation)
                        return;
                    _mgr.UpdateState(old => old with
                    {
                        Phase = ConnectionPhase.Connected,
                        Detail = null,
                        ConnectedAt = old.ConnectedAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        ExitIp = exit.Value.Ip,
                        ExitCountry = exit.Value.Country,
                    });
                    ConnectionLogStore.Append(Tag, $"Tunnel verified: exit {exit.Value.Ip} ({exit.Value.Country ?? "--"})");
                    return;
                }
                if (attempt < 2)
                {
                    try { await Task.Delay(1_800, ct).ConfigureAwait(false); } catch { return; }
                }
            }

            if (Volatile.Read(ref _stopped) != 0 || !ReferenceEquals(_mgr._activeSession, this) || Volatile.Read(ref _verifyGen) != generation)
                return;

            long rxNow = _mgr.CurrentState.Received;
            if (rxNow > 2_048L)
            {
                ConnectionLogStore.Append(Tag, $"Exit IP lookup unreachable, but tunnel carries data ({rxNow} B RX)");
                _mgr.UpdateState(old => old with
                {
                    Phase = ConnectionPhase.Connected,
                    Detail = null,
                    ConnectedAt = old.ConnectedAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
            }
            else
            {
                ConnectionLogStore.Append(Tag, "Tunnel verification timed out (NO_DATA)", isError: true);
                TerminalError = "NO_DATA";
                long h = Interlocked.Read(ref _nativeHandle);
                if (h != 0) QobearCoreInterop.StopClient(h);
            }
        }

        private void OnCoreTraffic(long bytesOut, long bytesIn)
        {
            if (!ReferenceEquals(_mgr._activeSession, this) || Volatile.Read(ref _stopped) != 0) return;
            long now = Environment.TickCount64;
            long rx = Math.Max(0L, bytesIn);
            long tx = Math.Max(0L, bytesOut);
            long prevMs = _lastTrafficMs;
            long dtMs = Math.Max(1L, now - prevMs);
            long rxSpeed = prevMs == 0 ? 0L : (Math.Max(0L, rx - _lastRx) * 1000L) / dtMs;
            long txSpeed = prevMs == 0 ? 0L : (Math.Max(0L, tx - _lastTx) * 1000L) / dtMs;
            _lastTrafficMs = now;
            _lastRx = rx;
            _lastTx = tx;

            _mgr.UpdateState(old =>
            {
                var hist = old.History.Append(new TrafficSample(rxSpeed, txSpeed)).TakeLast(30).ToArray();
                return old with
                {
                    Received = rx,
                    Sent = tx,
                    RxSpeedBps = rxSpeed,
                    TxSpeedBps = txSpeed,
                    SpeedHistory = hist,
                };
            });
        }

        private void MarkAuthRejected()
        {
            if (Cmd.AccountId is "@custom" or "@profile")
            {
                TerminalError = "CUSTOM_AUTH_FAILED";
            }
            else
            {
                TerminalError = Cmd.ProfileId.Contains("proton", StringComparison.OrdinalIgnoreCase)
                    ? "PROTON_AUTH_FAILED"
                    : "AUTH_FAILED";
                if (!string.IsNullOrEmpty(Cmd.AccountId))
                    _mgr.AccountAuthReported?.Invoke(false, Cmd.AccountId);
            }
        }

        private static string RewriteRemoteToRelay(string baseConfig, int relayPort, bool isTb)
        {
            var lines = baseConfig.Replace("\r\n", "\n").Split('\n').ToList();
            bool replaced = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var t = lines[i].Trim();
                var key = t.Split(' ', 2)[0].ToLowerInvariant();
                if (key == "proto")
                {
                    lines[i] = "proto tcp-client";
                }
                else if (key == "remote")
                {
                    if (isTb || !replaced)
                    {
                        replaced = true;
                        lines[i] = $"remote 127.0.0.1 {relayPort} tcp-client";
                    }
                    else
                    {
                        lines[i] = string.Empty;
                    }
                }
                else if (key is "explicit-exit-notify" or "remote-random")
                {
                    lines[i] = string.Empty;
                }
            }
            return string.Join('\n', lines.Where(l => !string.IsNullOrWhiteSpace(l)));
        }

        private static string ApplyWindowsSplitConfig(
            string baseConfig,
            bool proxyMode,
            SplitTunnelMode splitMode,
            ResolvedSplitRules resolvedSplit)
        {
            if (!proxyMode && splitMode != SplitTunnelMode.Include)
                return baseConfig;

            var lines = baseConfig.Replace("\r\n", "\n").Split('\n').ToList();
            if (proxyMode)
            {
                lines.Add("route-nopull");
                lines.Add("pull-filter ignore \"redirect-gateway\"");
                lines.Add("pull-filter ignore \"route\"");
                lines.Add("pull-filter ignore \"dhcp-option DNS\"");
                lines.Add("pull-filter ignore \"dns\"");
                return string.Join('\n', lines);
            }

            var filtered = lines.Where(l =>
            {
                var key = l.Trim().Split(' ', 2)[0].ToLowerInvariant();
                return key != "redirect-gateway" && key != "route";
            }).ToList();
            filtered.Add("pull-filter ignore \"redirect-gateway\"");
            filtered.Add("pull-filter ignore \"route\"");
            foreach (var cidr in resolvedSplit.Cidrs)
            {
                filtered.Add($"route {cidr.ToIPAddress()} {cidr.NetmaskString()}");
            }
            return string.Join('\n', filtered);
        }
    }
}
