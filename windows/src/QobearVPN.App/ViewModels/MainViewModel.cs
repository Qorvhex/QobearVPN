using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Windows;
using QobearVPN.App.Services;
using QobearVPN.App.Themes;
using QobearVPN.Core.Ipc;
using QobearVPN.Core.Localization;
using QobearVPN.Core.Models;
using QobearVPN.Core.Native;
using QobearVPN.Core.Probe;
using QobearVPN.Core.Profiles;
using QobearVPN.Core.Storage;

namespace QobearVPN.App.ViewModels;

public enum NavTab
{
    Connect,
    Servers,
    Split,
    Settings,
    Logs,
}

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private const int AutoBestTargetCount = 5;

    private readonly QobearRepository _repo = QobearRepository.Instance;
    private readonly SettingsStore _settingsStore = SettingsStore.Instance;
    private readonly SplitTunnelStore _splitStore = SplitTunnelStore.Instance;
    private readonly PipeClientManager _pipeClient = new();
    private readonly Dictionary<string, (string User, string Pass)> _transientCustomCreds = new();
    private readonly object _probeGate = new();

    private CancellationTokenSource? _batchProbeCts;
    private CancellationTokenSource? _autoPickCts;
    private CancellationTokenSource? _bannerCts;
    private long _activeProbeToken;
    private string? _lastConnectedProbeKey;
    private bool _redirectedForCurrentError;
    private TrayIconService? _trayService;

    private QobearCatalog _catalog;
    private AppSettings _settings;
    private SplitTunnelConfig _splitConfig;
    private OpenVpnConnection _connection = new();
    private IReadOnlyList<LogEntry> _logs = Array.Empty<LogEntry>();
    private HashSet<string> _probingIds = new();
    private int _probeTotal;
    private string? _bannerMessage;
    private NavTab _activeTab = NavTab.Connect;
    private bool _serviceInstalled;
    private bool _serviceRunning;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<Profile>? CustomAuthRequested;
    public event Action? AccountSettingsRedirectRequested;

    public MainViewModel()
    {
        _catalog = _repo.Current;
        _settings = _settingsStore.Current;
        _splitConfig = _splitStore.Current;
        _logs = ConnectionLogStore.Snapshot();
        RefreshServiceStatus();

        _repo.CatalogChanged += c => Dispatch(() =>
        {
            Catalog = c;
        });
        _settingsStore.SettingsChanged += s => Dispatch(() =>
        {
            Settings = s;
            Strings = QobearStrings.Of(s.Language);
            ThemeManager.ApplyTheme(s.ThemeMode, System.Windows.Application.Current?.MainWindow);
            _trayService?.Update(Connection, s.Language, s.BypassRegion);
            OnPropertyChanged(nameof(Strings));
            OnPropertyChanged(nameof(IsDarkTheme));
            OnPropertyChanged(nameof(IsRtl));
        });
        _splitStore.ConfigChanged += cfg => Dispatch(() =>
        {
            SplitConfig = cfg;
        });
        ConnectionLogStore.LogsChanged += entries => Dispatch(() =>
        {
            Logs = entries;
        });
        _pipeClient.ConnectionUpdated += conn => Dispatch(() =>
        {
            OnConnectionUpdatedFromPipe(conn);
        });
        _pipeClient.AccountAuthReported += (accepted, accId) =>
        {
            Task.Run(() =>
            {
                try
                {
                    _repo.UpdateAccount(accId, acc => acc with
                    {
                        Auth = accepted ? AuthState.Accepted : AuthState.Failed,
                        LastConnected = accepted ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : acc.LastConnected,
                        LastError = accepted ? null : (acc.Provider == AccountProvider.Proton ? "PROTON_AUTH_FAILED" : "AUTH_FAILED"),
                    });
                }
                catch { }
            });
        };

        _ = _pipeClient.EnsureConnectedAsync(allowElevatedHelperPrompt: false);
    }

    public QobearStrings Strings { get; private set; } = QobearStrings.Of(SettingsStore.Instance.Current.Language);

    public bool IsDarkTheme => ThemeManager.IsDarkActive(_settings.ThemeMode);
    public bool IsRtl => _settings.Language == AppLanguage.Fa;

    public QobearCatalog Catalog
    {
        get => _catalog;
        private set { _catalog = value; OnPropertyChanged(); }
    }

    public AppSettings Settings
    {
        get => _settings;
        private set { _settings = value; OnPropertyChanged(); }
    }

    public SplitTunnelConfig SplitConfig
    {
        get => _splitConfig;
        private set { _splitConfig = value; OnPropertyChanged(); }
    }

    public OpenVpnConnection Connection
    {
        get => _connection;
        private set { _connection = value; OnPropertyChanged(); }
    }

    public IReadOnlyList<LogEntry> Logs
    {
        get => _logs;
        private set { _logs = value; OnPropertyChanged(); }
    }

    public IReadOnlySet<string> ProbingIds
    {
        get => _probingIds;
        private set { _probingIds = value.ToHashSet(); OnPropertyChanged(); }
    }

    public int ProbeTotal
    {
        get => _probeTotal;
        private set { _probeTotal = value; OnPropertyChanged(); }
    }

    public string? BannerMessage
    {
        get => _bannerMessage;
        private set { _bannerMessage = value; OnPropertyChanged(); }
    }

    public NavTab ActiveTab
    {
        get => _activeTab;
        set { _activeTab = value; OnPropertyChanged(); }
    }

    public bool ServiceInstalled
    {
        get => _serviceInstalled;
        private set { _serviceInstalled = value; OnPropertyChanged(); }
    }

    public bool ServiceRunning
    {
        get => _serviceRunning;
        private set { _serviceRunning = value; OnPropertyChanged(); }
    }

    public void AttachTray(TrayIconService tray)
    {
        _trayService = tray;
        _trayService.Update(Connection, Settings.Language, Settings.BypassRegion);
    }

    public void RefreshServiceStatus()
    {
        ServiceInstalled = ServiceInstaller.IsServiceInstalled();
        ServiceRunning = ServiceInstaller.IsServiceRunning();
    }

    private void OnConnectionUpdatedFromPipe(OpenVpnConnection conn)
    {
        Connection = conn;
        _trayService?.Update(conn, Settings.Language, Settings.BypassRegion);
        RefreshServiceStatus();

        if (conn.Phase == ConnectionPhase.Connected && conn.ProfileId != null && conn.ConnectedAt.HasValue)
        {
            _redirectedForCurrentError = false;
            var key = $"{conn.ProfileId}:{conn.ConnectedAt.Value}";
            if (_lastConnectedProbeKey != key)
            {
                _lastConnectedProbeKey = key;
                var profile = Catalog.Profiles.FirstOrNull(p => p.Id == conn.ProfileId);
                if (profile != null) PingSingle(profile);
            }
        }
        else if (conn.Phase == ConnectionPhase.Error && conn.Error is "AUTH_FAILED" or "PROTON_AUTH_FAILED")
        {
            if (!_redirectedForCurrentError)
            {
                _redirectedForCurrentError = true;
                ShowBanner(conn.Error);
                ActiveTab = NavTab.Settings;
                AccountSettingsRedirectRequested?.Invoke();
            }
        }
        else
        {
            _redirectedForCurrentError = false;
        }
    }

    public void ShowBanner(string code)
    {
        Dispatch(() =>
        {
            BannerMessage = code;
            _bannerCts?.Cancel();
            _bannerCts = new CancellationTokenSource();
            var tok = _bannerCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(4_500, tok).ConfigureAwait(false);
                    Dispatch(() => { if (!tok.IsCancellationRequested) BannerMessage = null; });
                }
                catch { }
            });
        });
    }

    public void ClearBanner() => Dispatch(() =>
    {
        _bannerCts?.Cancel();
        BannerMessage = null;
    });

    public void CompleteOnboarding(BypassRegion region, bool dpiBypass, AppLanguage lang)
    {
        _settingsStore.Update(s => s with
        {
            OnboardingCompleted = true,
            BypassRegion = region,
            DpiBypassEnabled = dpiBypass,
            Language = lang,
        });
    }

    public void ResetStorage()
    {
        Task.Run(() =>
        {
            try
            {
                _repo.ResetCorruptStorage();
                ClearBanner();
            }
            catch (Exception ex)
            {
                ConnectionLogStore.Append("Vault", $"Reset failed: {ex.Message}", isError: true);
                ShowBanner("SAVE_FAILED");
            }
        });
    }

    public async Task<string?> SaveAccountAsync(
        string? id,
        AccountProvider provider,
        string username,
        string password,
        bool verifyOnline)
    {
        if (verifyOnline)
        {
            var verifyRes = await AccountVerifier.VerifyAsync(
                provider,
                username,
                password,
                Catalog.Profiles,
                Settings.BypassRegion,
                Settings.DpiBypassEnabled).ConfigureAwait(false);

            switch (verifyRes)
            {
                case AccountVerifyResult.AuthFailed:
                    return "VERIFY_AUTH_FAILED";
                case AccountVerifyResult.NetworkError ne:
                    return $"VERIFY_NETWORK:{ne.Reason}";
            }
        }

        try
        {
            var acc = _repo.SaveAccount(
                id,
                username,
                password,
                provider,
                verifyOnline ? AuthState.Accepted : AuthState.Unknown);
            _repo.SelectAccount(acc.Id);
            if (Connection.Error is "AUTH_FAILED" or "ACCOUNT_REQUIRED" or "PROTON_AUTH_FAILED" or "PROTON_ACCOUNT_REQUIRED")
                ClearError();
            ShowBanner(verifyOnline ? "ACCOUNT_VERIFIED" : "ACCOUNT_SAVED");
            return null;
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append("Account", $"Save failed: {ex.Message}", isError: true);
            ShowBanner("SAVE_FAILED");
            return "SAVE_FAILED";
        }
    }

    public void SelectAccount(string id) => Task.Run(() =>
    {
        try { _repo.SelectAccount(id); }
        catch { ShowBanner("SAVE_FAILED"); }
    });

    public void RemoveAccount(string id) => Task.Run(async () =>
    {
        try
        {
            if (Connection.Active && Connection.AccountId == id)
                await DisconnectAsync().ConfigureAwait(false);
            else if (!Connection.Active && Connection.AccountId == id && Connection.Error != null)
                ClearError();
            _repo.RemoveAccount(id);
        }
        catch { ShowBanner("SAVE_FAILED"); }
    });

    public void SetBypassRegion(BypassRegion region) => _settingsStore.Update(s => s with { BypassRegion = region });
    public void SetLanguage(AppLanguage lang) => _settingsStore.Update(s => s with { Language = lang });
    public void SetThemeMode(AppThemeMode mode) => _settingsStore.Update(s => s with { ThemeMode = mode });
    public void SetDns(DnsPreset preset, string customDns) => _settingsStore.Update(s => s with { DnsPreset = preset, CustomDns = customDns });
    public void SetLanBypass(bool enabled) => _settingsStore.Update(s => s with { LanBypass = enabled });
    public void SetAutoReconnect(bool enabled) => _settingsStore.Update(s => s with { AutoReconnect = enabled });
    public void SetDpiBypassEnabled(bool enabled) => _settingsStore.Update(s => s with { DpiBypassEnabled = enabled });
    public void SetAdBlockEnabled(bool enabled) => _settingsStore.Update(s => s with { AdBlockEnabled = enabled });
    public void SetConnectionMode(ConnectionMode mode) => _settingsStore.Update(s => s with { ConnectionMode = mode });
    public void SetProxyPort(int port)
    {
        if (port is >= 1024 and <= 65535) _settingsStore.Update(s => s with { ProxyPort = port });
    }
    public void SetAutoSystemProxy(bool enabled) => _settingsStore.Update(s => s with { AutoSystemProxy = enabled });
    public void SetMinimizeToTray(bool enabled) => _settingsStore.Update(s => s with { MinimizeToTray = enabled });
    public void SetStartWithWindows(bool enabled)
    {
        if (StartupManager.SetEnabled(enabled, startMinimized: true))
            _settingsStore.Update(s => s with { StartWithWindows = enabled });
    }
    public void SetAutoConnectOnStartup(bool enabled) => _settingsStore.Update(s => s with { AutoConnectOnStartup = enabled });
    public void SetLastServerFilter(ServerFilter filter) => _settingsStore.Update(s => s with { LastServerFilter = filter });
    public void SetSortByFastest(bool enabled) => _settingsStore.Update(s => s with { SortByFastest = enabled });
    public void SetOnlyReachable(bool enabled) => _settingsStore.Update(s => s with { OnlyReachable = enabled });

    public void SelectProfile(string profileId, bool clearAutoFastest = true)
    {
        if (clearAutoFastest) _settingsStore.Update(s => s with { AutoFastestSelected = false });
        Task.Run(() => _repo.SelectProfile(profileId));
    }

    public void ToggleFavorite(string profileId) =>
        Task.Run(() => _repo.UpdateProfile(profileId, p => p with { Favorite = !p.Favorite }));

    public void RemoveCustomProfiles(IReadOnlySet<string> ids) => Task.Run(async () =>
    {
        if (ids.Count == 0) return;
        if (Connection.Active && Connection.ProfileId != null && ids.Contains(Connection.ProfileId))
            await DisconnectAsync().ConfigureAwait(false);
        lock (_transientCustomCreds)
        {
            foreach (var id in ids) _transientCustomCreds.Remove(id);
        }
        _repo.RemoveCustomProfiles(ids);
        if (ids.Count > 1) ShowBanner($"DELETED_CUSTOM:{ids.Count}");
    });

    public void SetTransientProfileCredentials(string profileId, string user, string pass)
    {
        lock (_transientCustomCreds) _transientCustomCreds[profileId] = (user, pass);
    }

    public void SaveCustomProfileCredentials(string profileId, string user, string pass, Action onSaved) => Task.Run(() =>
    {
        try
        {
            _repo.SaveProfileCredentials(profileId, user, pass);
            Dispatch(onSaved);
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append("Vault", $"Save custom creds failed: {ex.Message}", isError: true);
            ShowBanner("SAVE_FAILED");
        }
    });

    public static string? ResolveAccountId(Profile profile, string? activeTb, string? activeProton, bool hasTransientCustom)
    {
        if (ProfileRuntime.IsTunnelBear(profile)) return activeTb;
        if (ProfileRuntime.IsProton(profile)) return activeProton;
        if (profile.SelfContained) return "@profile";
        if (profile.HasSavedCredentials || hasTransientCustom) return "@custom";
        return null;
    }

    public void PingSingle(Profile profile)
    {
        lock (_probeGate)
        {
            if (_probingIds.Contains(profile.Id)) return;
            var next = _probingIds.ToHashSet();
            next.Add(profile.Id);
            ProbingIds = next;
        }

        var region = Settings.BypassRegion;
        var dpi = Settings.DpiBypassEnabled;
        long tokenAtStart = Interlocked.Read(ref _activeProbeToken);

        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(8_500);
                ProbeResult res;
                try
                {
                    res = await OpenVpnLatency.MeasureAsync(profile, region, dpi, cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    res = new ProbeResult(null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "TIMEOUT", "NO_RESPONSE");
                }
                _repo.UpdateProfile(profile.Id, p => p with { Probe = res });
            }
            finally
            {
                if (Interlocked.Read(ref _activeProbeToken) == tokenAtStart)
                {
                    Dispatch(() =>
                    {
                        var next = _probingIds.ToHashSet();
                        next.Remove(profile.Id);
                        ProbingIds = next;
                    });
                }
            }
        });
    }

    public void PingAll()
    {
        if (_batchProbeCts != null || _autoPickCts != null)
        {
            CancelProbes();
            return;
        }
        var profiles = Catalog.Profiles;
        if (profiles.Count == 0) return;

        var region = Settings.BypassRegion;
        var dpi = Settings.DpiBypassEnabled;
        var ownIds = profiles.Select(p => p.Id).ToHashSet();
        long token = Interlocked.Increment(ref _activeProbeToken);
        var cts = new CancellationTokenSource();
        _batchProbeCts = cts;

        Dispatch(() =>
        {
            ProbingIds = ownIds;
            ProbeTotal = profiles.Count;
        });

        _ = Task.Run(async () =>
        {
            using var sem = new SemaphoreSlim(12);
            try
            {
                var tasks = profiles.Select(async p =>
                {
                    await sem.WaitAsync(cts.Token).ConfigureAwait(false);
                    try
                    {
                        using var pCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                        pCts.CancelAfter(8_500);
                        ProbeResult res;
                        try
                        {
                            res = await OpenVpnLatency.MeasureAsync(p, region, dpi, pCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (cts.IsCancellationRequested)
                        {
                            return;
                        }
                        catch
                        {
                            res = new ProbeResult(null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "TIMEOUT", "NO_RESPONSE");
                        }
                        _repo.UpdateProfileProbeInMemory(p.Id, res);
                        if (Interlocked.Read(ref _activeProbeToken) == token)
                        {
                            Dispatch(() =>
                            {
                                var next = _probingIds.ToHashSet();
                                next.Remove(p.Id);
                                ProbingIds = next;
                            });
                        }
                    }
                    finally
                    {
                        sem.Release();
                    }
                }).ToArray();

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                try { _repo.PersistCatalog(); } catch { }
                _batchProbeCts = null;
                cts.Dispose();
                if (Interlocked.Read(ref _activeProbeToken) == token)
                {
                    Dispatch(() =>
                    {
                        var next = _probingIds.ToHashSet();
                        next.ExceptWith(ownIds);
                        ProbingIds = next;
                        if (ProbingIds.Count == 0) ProbeTotal = 0;
                    });
                }
            }
        });
    }

    public void CancelProbes()
    {
        Interlocked.Increment(ref _activeProbeToken);
        _batchProbeCts?.Cancel();
        _autoPickCts?.Cancel();
        _batchProbeCts = null;
        _autoPickCts = null;
        Dispatch(() =>
        {
            ProbingIds = new HashSet<string>();
            ProbeTotal = 0;
        });
    }

    public void LaunchProfileConnection(Profile profile, bool switchToConnectTab = false)
    {
        bool hasTransient;
        lock (_transientCustomCreds) hasTransient = _transientCustomCreds.ContainsKey(profile.Id);
        var accountId = ResolveAccountId(profile, Catalog.ActiveAccountId, Catalog.ActiveProtonAccountId, hasTransient);

        if (accountId != null)
        {
            _ = ConnectProfileAsync(profile, preserveAutoFastest: false);
            if (switchToConnectTab) ActiveTab = NavTab.Connect;
        }
        else if (!ProfileRuntime.IsTunnelBear(profile) && !ProfileRuntime.IsProton(profile))
        {
            SelectProfile(profile.Id);
            CustomAuthRequested?.Invoke(profile);
        }
        else if (ProfileRuntime.IsProton(profile))
        {
            SelectProfile(profile.Id);
            ShowBanner("PROTON_ACCOUNT_REQUIRED");
            ActiveTab = NavTab.Settings;
        }
        else
        {
            SelectProfile(profile.Id);
            ShowBanner("ACCOUNT_REQUIRED");
            ActiveTab = NavTab.Settings;
        }
    }

    public async Task ConnectProfileAsync(Profile profile, bool preserveAutoFastest = false)
    {
        CancelProbes();
        var data = Catalog;
        var live = data.Profiles.FirstOrNull(p => p.Id == profile.Id) ?? profile;
        bool hasTransient;
        lock (_transientCustomCreds) hasTransient = _transientCustomCreds.ContainsKey(live.Id);
        var accountId = ResolveAccountId(live, data.ActiveAccountId, data.ActiveProtonAccountId, hasTransient);
        if (accountId == null)
        {
            ShowBanner(ProfileRuntime.IsTunnelBear(live) ? "ACCOUNT_REQUIRED"
                : (ProfileRuntime.IsProton(live) ? "PROTON_ACCOUNT_REQUIRED" : "CUSTOM_AUTH_FAILED"));
            return;
        }

        if (!preserveAutoFastest) _settingsStore.Update(s => s with { AutoFastestSelected = false });
        _ = Task.Run(() => _repo.SelectProfile(live.Id));

        if (!QobearCoreInterop.IsAvailable())
        {
            Dispatch(() => Connection = new OpenVpnConnection(
                Phase: ConnectionPhase.Error,
                ProfileId: live.Id,
                AccountId: accountId,
                BypassRegion: Settings.BypassRegion,
                Error: "CORE_UNAVAILABLE"));
            return;
        }

        string user = "", pass = "";
        if (accountId == "@profile")
        {
            var own = live.OwnCredentials;
            user = own?.Username ?? "";
            pass = own?.Password ?? "";
        }
        else if (accountId == "@custom")
        {
            (string User, string Pass)? creds = null;
            lock (_transientCustomCreds)
            {
                if (_transientCustomCreds.TryGetValue(live.Id, out var c))
                    creds = c;
            }
            creds ??= _repo.ProfileCredentials(live.Id);
            if (creds == null)
            {
                ShowBanner("CUSTOM_AUTH_FAILED");
                return;
            }
            user = creds.Value.User;
            pass = creds.Value.Pass;
        }
        else
        {
            var acc = data.Accounts.FirstOrNull(a => a.Id == accountId);
            if (acc == null)
            {
                ShowBanner("ACCOUNT_REQUIRED");
                return;
            }
            user = acc.Username;
            pass = _repo.Password(accountId);
        }

        var settings = Settings;
        var split = SplitConfig;
        var dns = settings.EffectiveDnsServers();
        var isTb = ProfileRuntime.IsTunnelBear(live);
        var effectiveCfg = ProfileRuntime.Effective(live, forceTcp: isTb, relayPort: null, customDns: dns);

        var rawHosts = (live.Probe?.HealthyHosts ?? Array.Empty<string>())
            .Concat(new[] { live.Remotes[0].Host })
            .Distinct()
            .ToArray();

        var relayEndpoints = new List<string>();
        foreach (var h in rawHosts)
        {
            try
            {
                var ips = await Dns.GetHostAddressesAsync(h).ConfigureAwait(false);
                foreach (var ip in ips.Where(a => a.AddressFamily == AddressFamily.InterNetwork))
                {
                    int port = isTb ? ProfileRuntime.TunnelBearTcpPort : live.Remotes[0].Port;
                    relayEndpoints.Add($"{ip}:{port}");
                }
            }
            catch { }
        }
        if (relayEndpoints.Count == 0)
        {
            int port = isTb ? ProfileRuntime.TunnelBearTcpPort : live.Remotes[0].Port;
            relayEndpoints.Add($"{live.Remotes[0].Host}:{port}");
        }

        var cmd = new PipeConnectCommand(
            ProfileId: live.Id,
            ProfileName: live.Name,
            EffectiveConfig: effectiveCfg,
            Username: user,
            Password: pass,
            AccountId: accountId,
            BypassRegion: settings.BypassRegion,
            ConnectionMode: settings.ConnectionMode,
            ProxyPort: settings.ProxyPort,
            AutoSystemProxy: settings.AutoSystemProxy,
            LanBypass: settings.LanBypass,
            AutoReconnect: settings.AutoReconnect,
            DpiBypassEnabled: settings.DpiBypassEnabled,
            AdBlockEnabled: settings.AdBlockEnabled,
            SplitMode: split.Mode,
            SplitRules: split.EffectiveRules.ToArray(),
            DnsServers: dns.ToArray(),
            SupportsTcpRelay: ProfileRuntime.SupportsTcpRelay(live),
            RelayEndpoints: relayEndpoints.Distinct().ToArray(),
            RelayTargetPort: isTb ? ProfileRuntime.TunnelBearTcpPort : live.Remotes[0].Port,
            ForceTcpForTunnelBear: isTb);

        Dispatch(() => Connection = new OpenVpnConnection(
            Phase: ConnectionPhase.Connecting,
            ProfileId: live.Id,
            AccountId: accountId,
            BypassRegion: settings.BypassRegion,
            ConnectionMode: settings.ConnectionMode,
            ProxyPort: settings.ProxyPort));

        bool sent = await _pipeClient.SendConnectAsync(cmd).ConfigureAwait(false);
        if (!sent)
        {
            Dispatch(() => Connection = new OpenVpnConnection(
                Phase: ConnectionPhase.Error,
                ProfileId: live.Id,
                AccountId: accountId,
                BypassRegion: settings.BypassRegion,
                Error: "ELEVATION_REQUIRED"));
        }
    }

    public void ConnectAutoBest(bool switchToConnectTab = false)
    {
        if (switchToConnectTab) ActiveTab = NavTab.Connect;
        if (_autoPickCts != null)
        {
            CancelProbes();
            return;
        }

        var data = Catalog;
        var candidatePool = data.Profiles.Where(p =>
        {
            bool hasT;
            lock (_transientCustomCreds) hasT = _transientCustomCreds.ContainsKey(p.Id);
            return ResolveAccountId(p, data.ActiveAccountId, data.ActiveProtonAccountId, hasT) != null;
        }).ToList();

        if (candidatePool.Count == 0)
        {
            ShowBanner(data.Profiles.Count == 0 ? "NO_PROFILES" : "ACCOUNT_REQUIRED");
            if (data.Profiles.Count > 0) ActiveTab = NavTab.Settings;
            return;
        }

        _settingsStore.Update(s => s with { AutoFastestSelected = true });
        _batchProbeCts?.Cancel();

        var diverseProton = candidatePool
            .Where(ProfileRuntime.IsProton)
            .GroupBy(p => CountryGeoMapper.Resolve(p).IsoCode ?? p.Name)
            .SelectMany(g => g.Take(2))
            .ToList();
        var tbList = candidatePool.Where(ProfileRuntime.IsTunnelBear).ToList();
        var interleaved = new List<Profile>();
        int maxLen = Math.Max(tbList.Count, diverseProton.Count);
        for (int i = 0; i < maxLen; i++)
        {
            if (i < tbList.Count) interleaved.Add(tbList[i]);
            if (i < diverseProton.Count) interleaved.Add(diverseProton[i]);
        }

        var allCandidates = candidatePool.Where(p => p.Favorite)
            .Concat(candidatePool.Where(p => p.IsCustom))
            .Concat(interleaved)
            .Concat(candidatePool)
            .DistinctBy(p => p.Id)
            .ToArray();

        var region = Settings.BypassRegion;
        var dpi = Settings.DpiBypassEnabled;
        var ownIds = allCandidates.Select(p => p.Id).ToHashSet();
        long token = Interlocked.Increment(ref _activeProbeToken);
        var cts = new CancellationTokenSource();
        _autoPickCts = cts;

        Dispatch(() =>
        {
            ProbingIds = ownIds;
            ProbeTotal = allCandidates.Length;
        });

        _ = Task.Run(async () =>
        {
            try
            {
                var firstFive = await ServerPolicy.CollectFirstReachableAsync(
                    allCandidates,
                    AutoBestTargetCount,
                    16,
                    async (p, tok) =>
                    {
                        using var pCts = CancellationTokenSource.CreateLinkedTokenSource(tok);
                        pCts.CancelAfter(8_500);
                        try
                        {
                            return await OpenVpnLatency.MeasureAsync(p, region, dpi, pCts.Token).ConfigureAwait(false);
                        }
                        catch
                        {
                            return new ProbeResult(null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "TIMEOUT", "NO_RESPONSE");
                        }
                    },
                    onEachResult: (p, res) =>
                    {
                        _repo.UpdateProfileProbeInMemory(p.Id, res);
                        if (Interlocked.Read(ref _activeProbeToken) == token)
                        {
                            Dispatch(() =>
                            {
                                var next = _probingIds.ToHashSet();
                                next.Remove(p.Id);
                                ProbingIds = next;
                            });
                        }
                    },
                    cts.Token).ConfigureAwait(false);

                var chosen = firstFive.OrderBy(x => x.Result.Millis ?? long.MaxValue).FirstOrDefault().Item;
                if (chosen != null)
                {
                    SelectProfile(chosen.Id, clearAutoFastest: false);
                    await ConnectProfileAsync(chosen, preserveAutoFastest: true).ConfigureAwait(false);
                }
                else
                {
                    ShowBanner("AUTO_PROBE_FAILED");
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                try { _repo.PersistCatalog(); } catch { }
                _autoPickCts = null;
                cts.Dispose();
                if (Interlocked.Read(ref _activeProbeToken) == token)
                {
                    Dispatch(() =>
                    {
                        var next = _probingIds.ToHashSet();
                        next.ExceptWith(ownIds);
                        ProbingIds = next;
                        if (ProbingIds.Count == 0) ProbeTotal = 0;
                    });
                }
            }
        });
    }

    public async Task DisconnectAsync()
    {
        await _pipeClient.SendDisconnectAsync().ConfigureAwait(false);
    }

    public void ClearError()
    {
        Dispatch(() =>
        {
            if (!Connection.Active)
                Connection = new OpenVpnConnection(BypassRegion: Settings.BypassRegion, UsingService: ServiceRunning);
        });
    }

    public void HandleDialClick()
    {
        if (Connection.Active)
        {
            _ = DisconnectAsync();
        }
        else if (Settings.AutoFastestSelected)
        {
            ConnectAutoBest();
        }
        else
        {
            var selected = Catalog.Profiles.FirstOrNull(p => p.Id == Catalog.SelectedProfileId)
                           ?? Catalog.Profiles.FirstOrNull();
            if (selected == null) ShowBanner("NO_PROFILES");
            else LaunchProfileConnection(selected);
        }
    }

    public void ImportFiles(IReadOnlyList<string> filePaths)
    {
        if (filePaths.Count == 0) return;
        Task.Run(() =>
        {
            try
            {
                if (filePaths.Count > ConfigArchiveExtractor.MaxSelectedItems)
                    throw new InvalidOperationException("Too many files selected");
                long totalRaw = 0;
                var inputs = new List<(string, byte[])>(filePaths.Count);
                foreach (var path in filePaths)
                {
                    var fi = new FileInfo(path);
                    if (!fi.Exists) continue;
                    totalRaw += fi.Length;
                    if (totalRaw > ConfigArchiveExtractor.MaxTotalBytes)
                        throw new InvalidOperationException("Import size limit exceeded");
                    inputs.Add((fi.Name, File.ReadAllBytes(path)));
                }
                var collected = ConfigArchiveExtractor.CollectFromInputs(inputs);
                var summary = _repo.ImportFiles(collected);
                if (summary.Errors.Count > 0) ShowBanner($"IMPORT_ERROR:{summary.Errors[0]}");
                else if (summary.Imported > 0) ShowBanner($"IMPORTED:{summary.Imported}");
                else if (summary.Duplicates > 0) ShowBanner($"IMPORT_DUPLICATE:{summary.Duplicates}");
                else ShowBanner("IMPORT_ERROR:No valid .ovpn profile found");
            }
            catch (Exception ex)
            {
                ShowBanner($"IMPORT_ERROR:{ex.Message}");
            }
        });
    }

    public async Task ApplySplitTunnelConfigAsync(SplitTunnelMode mode, IReadOnlySet<string> rules)
    {
        _splitStore.Save(mode, rules);
        if (Connection.Active && Connection.ProfileId != null)
        {
            var prof = Catalog.Profiles.FirstOrNull(p => p.Id == Connection.ProfileId);
            if (prof != null)
            {
                await ConnectProfileAsync(prof, preserveAutoFastest: Settings.AutoFastestSelected).ConfigureAwait(false);
                ShowBanner("SPLIT_SAVED_RECONNECTED");
                return;
            }
        }
        ShowBanner("SPLIT_SAVED");
    }

    public async Task InstallBackgroundServiceAsync()
    {
        bool ok = await ServiceInstaller.InstallAndStartServiceElevatedAsync().ConfigureAwait(false);
        RefreshServiceStatus();
        if (ok)
        {
            await _pipeClient.EnsureConnectedAsync(allowElevatedHelperPrompt: false).ConfigureAwait(false);
            ShowBanner("SERVICE_INSTALLED");
        }
        else
        {
            ShowBanner("SERVICE_INSTALL_FAILED");
        }
    }

    public async Task ResetWindowsNetworkAsync()
    {
        await _pipeClient.SendResetNetworkAsync().ConfigureAwait(false);
        ShowBanner("NETWORK_RESET_OK");
    }

    public async Task ShutdownAsync()
    {
        CancelProbes();
        await _pipeClient.ShutdownHelperIfActiveAsync().ConfigureAwait(false);
    }

    private static void Dispatch(Action action)
    {
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp == null || disp.CheckAccess()) action();
        else disp.BeginInvoke(action);
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        CancelProbes();
        _bannerCts?.Dispose();
        _pipeClient.Dispose();
    }
}

internal static class EnumerableExtensions
{
    public static T? FirstOrNull<T>(this IEnumerable<T> source, Func<T, bool> predicate) where T : class
    {
        foreach (var item in source)
        {
            if (predicate(item)) return item;
        }
        return null;
    }

    public static T? FirstOrNull<T>(this IEnumerable<T> source) where T : class
    {
        foreach (var item in source) return item;
        return null;
    }
}
