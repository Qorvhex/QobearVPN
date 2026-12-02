using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using QobearVPN.Core.Models;
using QobearVPN.Core.Storage;

namespace QobearVPN.Core.Relay;

/// <summary>
/// Async loopback TCP relay that fragments initial OpenVPN-over-TCP TLS handshake frames
/// to evade DPI record-boundary inspection, binding upstream sockets directly to the physical NIC.
/// </summary>
public sealed class SplitBypassRelay : IDisposable
{
    private const string Tag = "SplitRelay";
    private const int MaxConcurrentClients = 6;
    private const int ConnectMs = 8_000;
    private const int FailoverConnectMs = 4_000;
    private const long HandshakeBytes = 2048L;
    private const int IpUnicastIfOption = 31;

    private readonly IReadOnlyList<(string Host, int Port)> _endpoints;
    private readonly RelayProfile _profile;
    private readonly Func<uint> _physIfIndexProvider;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _permits = new(MaxConcurrentClients, MaxConcurrentClients);
    private readonly object _indexGate = new();
    private readonly HashSet<Socket> _openSockets = new();

    private int _nextIndex;
    private int _disposed;

    public int LocalPort { get; }

    public SplitBypassRelay(
        IReadOnlyList<(string Host, int Port)> endpoints,
        RelayProfile profile,
        Func<uint>? physIfIndexProvider = null)
    {
        if (endpoints.Count == 0)
            throw new ArgumentException("At least one endpoint is required", nameof(endpoints));
        _endpoints = endpoints;
        _profile = profile;
        _physIfIndexProvider = physIfIndexProvider ?? (() => 0u);
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start(8);
        LocalPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public void Start()
    {
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptSocketAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!_cts.IsCancellationRequested)
                    ConnectionLogStore.Append(Tag, $"Relay accept halted: {ex.Message}", isError: true);
                break;
            }

            if (!_permits.Wait(0))
            {
                SafeClose(client);
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await ServeAsync(client).ConfigureAwait(false);
                }
                finally
                {
                    _permits.Release();
                }
            });
        }
    }

    private bool RegisterSocket(Socket s)
    {
        lock (_openSockets)
        {
            if (_cts.IsCancellationRequested)
            {
                SafeClose(s);
                return false;
            }
            _openSockets.Add(s);
            return true;
        }
    }

    private void ReleaseSocket(Socket? s)
    {
        if (s == null) return;
        lock (_openSockets) _openSockets.Remove(s);
        SafeClose(s);
    }

    private async Task ServeAsync(Socket client)
    {
        if (!RegisterSocket(client)) return;
        Socket? upstream = null;
        try
        {
            client.NoDelay = true;
            var (host, port, up) = await ConnectUpstreamAsync().ConfigureAwait(false);
            upstream = up;
            ConnectionLogStore.Append(Tag, $"Relay connected -> {host}:{port}");

            var trace = new TraceState();
            var downTask = PumpDownAsync(up, client, host, trace);
            await ForwardSplitAsync(client, up, trace).ConfigureAwait(false);

            if (Interlocked.Read(ref trace.DownBytes) < HandshakeBytes)
                SkipHost(host);

            try { up.Shutdown(SocketShutdown.Send); } catch { }
            await downTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!_cts.IsCancellationRequested)
                ConnectionLogStore.Append(Tag, $"Relay error: {ex.Message}", isError: true);
        }
        finally
        {
            ReleaseSocket(upstream);
            ReleaseSocket(client);
        }
    }

    private async Task<(string Host, int Port, Socket Upstream)> ConnectUpstreamAsync()
    {
        Exception? lastErr = null;
        int start;
        lock (_indexGate) start = _nextIndex;
        uint physIf = _physIfIndexProvider();
        int timeoutMs = _endpoints.Count > 1 ? FailoverConnectMs : ConnectMs;

        for (int i = 0; i < _endpoints.Count; i++)
        {
            if (_cts.IsCancellationRequested) break;
            int idx = (start + i) % _endpoints.Count;
            var (host, port) = _endpoints[idx];
            Socket? s = null;
            try
            {
                var addrs = await Dns.GetHostAddressesAsync(host, _cts.Token).ConfigureAwait(false);
                var targetIp = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                               ?? addrs.FirstOrDefault()
                               ?? throw new IOException($"No address resolved for {host}");

                s = new Socket(targetIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true,
                    ReceiveBufferSize = Math.Max(512, _profile.ClampWindow),
                };

                if (physIf > 0 && targetIp.AddressFamily == AddressFamily.InterNetwork)
                {
                    var opt = BitConverter.GetBytes(IPAddress.HostToNetworkOrder((int)physIf));
                    s.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IpUnicastIfOption, opt);
                }

                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                connectCts.CancelAfter(timeoutMs);
                await s.ConnectAsync(new IPEndPoint(targetIp, port), connectCts.Token).ConfigureAwait(false);

                if (!RegisterSocket(s))
                {
                    s.Dispose();
                    throw new IOException("Relay closed");
                }

                lock (_indexGate) _nextIndex = idx;
                return (host, port, s);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !_cts.IsCancellationRequested)
            {
                lastErr = ex;
                SafeClose(s);
            }
        }

        throw lastErr ?? new IOException("Relay upstream unavailable");
    }

    private void SkipHost(string host)
    {
        lock (_indexGate)
        {
            if (_endpoints.Count > 1 && _endpoints[_nextIndex].Host == host)
            {
                _nextIndex = (_nextIndex + 1) % _endpoints.Count;
                var next = _endpoints[_nextIndex];
                ConnectionLogStore.Append(Tag, $"No handshake reply from {host}, rotating to {next.Host}:{next.Port}");
            }
        }
    }

    private async Task ForwardSplitAsync(Socket client, Socket upstream, TraceState trace)
    {
        var buf = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            int budget = _profile.SplitBytes;
            bool first = true;
            int resetRemaining = -1;
            int? firstLenByte = null;
            int spread = Math.Max(1, _profile.MaxPiece - _profile.MinPiece + 1);

            while (!_cts.IsCancellationRequested)
            {
                int n = await client.ReceiveAsync(buf.AsMemory(), SocketFlags.None, _cts.Token).ConfigureAwait(false);
                if (n <= 0) return;
                Interlocked.Add(ref trace.UpBytes, n);
                int offset = 0;

                if (resetRemaining != 0)
                {
                    if (resetRemaining < 0)
                    {
                        if (!firstLenByte.HasValue)
                        {
                            if (n == 1)
                            {
                                firstLenByte = buf[0];
                                await SendAllAsync(upstream, buf.AsMemory(0, 1)).ConfigureAwait(false);
                                continue;
                            }
                            int len = (buf[0] << 8) | buf[1];
                            resetRemaining = 2 + len;
                        }
                        else
                        {
                            int len = (firstLenByte.Value << 8) | buf[0];
                            firstLenByte = null;
                            resetRemaining = 1 + len;
                        }
                    }
                    int whole = Math.Min(resetRemaining, n);
                    await SendAllAsync(upstream, buf.AsMemory(0, whole)).ConfigureAwait(false);
                    resetRemaining -= whole;
                    offset = whole;
                    if (offset >= n) continue;
                }

                if (budget <= 0)
                {
                    await SendAllAsync(upstream, buf.AsMemory(offset, n - offset)).ConfigureAwait(false);
                    continue;
                }

                while (offset < n)
                {
                    int pieceSize = first ? 1 : _profile.MinPiece + RandomNumberGenerator.GetInt32(spread);
                    first = false;
                    int end = Math.Min(n, offset + pieceSize);
                    await SendAllAsync(upstream, buf.AsMemory(offset, end - offset)).ConfigureAwait(false);
                    budget -= (end - offset);
                    offset = end;

                    if (budget <= 0)
                    {
                        if (offset < n)
                            await SendAllAsync(upstream, buf.AsMemory(offset, n - offset)).ConfigureAwait(false);
                        break;
                    }

                    if (offset < n)
                    {
                        int pause = _profile.PauseMinMs + RandomNumberGenerator.GetInt32(Math.Max(1, _profile.PauseSpreadMs));
                        if (pause > 0)
                            await Task.Delay(pause, _cts.Token).ConfigureAwait(false);
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    private async Task PumpDownAsync(Socket upstream, Socket client, string host, TraceState trace)
    {
        var buf = ArrayPool<byte>.Shared.Rent(32 * 1024);
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = await upstream.ReceiveAsync(buf.AsMemory(), SocketFlags.None, _cts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                Interlocked.Add(ref trace.DownBytes, n);
                await SendAllAsync(client, buf.AsMemory(0, n)).ConfigureAwait(false);
            }
            if (Interlocked.Read(ref trace.DownBytes) < HandshakeBytes) SkipHost(host);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_cts.IsCancellationRequested)
                ConnectionLogStore.Append(Tag, $"Relay down error: {ex.Message}");
            SafeClose(client);
            SafeClose(upstream);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
            try { client.Shutdown(SocketShutdown.Send); } catch { }
        }
    }

    private async Task SendAllAsync(Socket socket, ReadOnlyMemory<byte> data)
    {
        int sent = 0;
        while (sent < data.Length)
        {
            int n = await socket.SendAsync(data[sent..], SocketFlags.None, _cts.Token).ConfigureAwait(false);
            if (n <= 0) throw new IOException("Socket closed during send");
            sent += n;
        }
    }

    private static void SafeClose(Socket? s)
    {
        if (s == null) return;
        try { s.Dispose(); } catch { }
    }

    private sealed class TraceState
    {
        public long UpBytes;
        public long DownBytes;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        lock (_openSockets)
        {
            foreach (var s in _openSockets) SafeClose(s);
            _openSockets.Clear();
        }
        _cts.Dispose();
        _permits.Dispose();
    }
}
