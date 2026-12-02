using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using QobearVPN.Core.Geo;
using QobearVPN.Core.Models;
using QobearVPN.Core.Storage;

namespace QobearVPN.Core.Proxy;

public sealed class WindowsTunnelRouter
{
    private const int IpUnicastIfOption = 31;

    private int _dnsTxSeq = 1 + RandomNumberGenerator.GetInt32(30000);
    private readonly ConcurrentDictionary<string, (IPAddress Ip, long ExpiresAt)> _dnsCache =
        new(StringComparer.OrdinalIgnoreCase);

    public uint TunIfIndex { get; }
    public IPAddress? TunLocalIp { get; }
    public IReadOnlyList<string> DnsServers { get; }

    public WindowsTunnelRouter(uint tunIfIndex, IPAddress? tunLocalIp, IReadOnlyList<string> dnsServers)
    {
        TunIfIndex = tunIfIndex;
        TunLocalIp = tunLocalIp;
        DnsServers = dnsServers.Count > 0 ? dnsServers : new[] { "1.1.1.1", "1.0.0.1" };
    }

    public async Task<Socket> OpenTcpAsync(IPAddress dst, int port, int timeoutMs, CancellationToken ct)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            BindToAdapter(s, TunIfIndex, TunLocalIp);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await s.ConnectAsync(new IPEndPoint(dst, port), cts.Token).ConfigureAwait(false);
            return s;
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    public Socket OpenUdpSocket()
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        BindToAdapter(s, TunIfIndex, TunLocalIp);
        return s;
    }

    public async Task<IPAddress?> ResolveIpv4Async(string host, CancellationToken ct)
    {
        var clean = host.Trim().Trim('[', ']');
        if (string.IsNullOrEmpty(clean)) return null;
        if (CidrPrefix.TryParseIpv4(clean, out var literal)) return literal;

        var now = Environment.TickCount64;
        if (_dnsCache.TryGetValue(clean, out var cached))
        {
            if (now < cached.ExpiresAt) return cached.Ip;
            _dnsCache.TryRemove(clean, out _);
        }

        var resolvers = DnsServers
            .Select(s => CidrPrefix.TryParseIpv4(s, out var ip) ? ip : null)
            .Where(ip => ip != null)
            .Cast<IPAddress>()
            .ToList();
        if (resolvers.Count == 0) resolvers.Add(IPAddress.Parse("1.1.1.1"));

        int txId = Interlocked.Increment(ref _dnsTxSeq) & 0xFFFF;
        var query = BuildDnsQuery(txId, clean);

        foreach (var resolver in resolvers)
        {
            try
            {
                using var udp = OpenUdpSocket();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(3_000);
                await udp.SendToAsync(query, SocketFlags.None, new IPEndPoint(resolver, 53), cts.Token).ConfigureAwait(false);

                var respBuf = new byte[4096];
                var res = await udp.ReceiveFromAsync(respBuf, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), cts.Token)
                    .ConfigureAwait(false);
                var parsed = ParseDnsIpv4Response(respBuf.AsSpan(0, res.ReceivedBytes), txId);
                if (parsed != null)
                {
                    _dnsCache[clean] = (parsed, Environment.TickCount64 + 60_000L);
                    return parsed;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
            }
        }

        ConnectionLogStore.Append("TunnelDNS", $"DNS resolution failed for {clean} via VPN resolvers");
        return null;
    }

    public static void BindToAdapter(Socket socket, uint ifIndex, IPAddress? localIp)
    {
        if (ifIndex > 0)
        {
            var opt = BitConverter.GetBytes(IPAddress.HostToNetworkOrder((int)ifIndex));
            socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IpUnicastIfOption, opt);
        }
        if (localIp != null && localIp.AddressFamily == AddressFamily.InterNetwork)
        {
            socket.Bind(new IPEndPoint(localIp, 0));
        }
    }

    private static byte[] BuildDnsQuery(int txId, string domain)
    {
        var labels = domain.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        using var ms = new MemoryStream(64);
        ms.WriteByte((byte)(txId >> 8));
        ms.WriteByte((byte)txId);
        ms.WriteByte(0x01); // RD
        ms.WriteByte(0x00);
        ms.WriteByte(0x00); ms.WriteByte(0x01); // QDCOUNT
        ms.WriteByte(0x00); ms.WriteByte(0x00); // ANCOUNT
        ms.WriteByte(0x00); ms.WriteByte(0x00); // NSCOUNT
        ms.WriteByte(0x00); ms.WriteByte(0x00); // ARCOUNT
        foreach (var label in labels)
        {
            var b = Encoding.UTF8.GetBytes(label);
            int len = Math.Min(63, b.Length);
            ms.WriteByte((byte)len);
            ms.Write(b, 0, len);
        }
        ms.WriteByte(0x00);
        ms.WriteByte(0x00); ms.WriteByte(0x01); // QTYPE A
        ms.WriteByte(0x00); ms.WriteByte(0x01); // QCLASS IN
        return ms.ToArray();
    }

    private static IPAddress? ParseDnsIpv4Response(ReadOnlySpan<byte> resp, int expectedTxId)
    {
        if (resp.Length < 12) return null;
        int tx = (resp[0] << 8) | resp[1];
        if (tx != expectedTxId) return null;
        int rcode = resp[3] & 0x0F;
        if (rcode != 0) return null;
        int qdCount = (resp[4] << 8) | resp[5];
        int anCount = (resp[6] << 8) | resp[7];
        if (anCount <= 0) return null;

        int offset = 12;
        for (int i = 0; i < qdCount; i++)
        {
            offset = SkipDnsName(resp, offset);
            if (offset < 0 || offset + 4 > resp.Length) return null;
            offset += 4;
        }
        for (int i = 0; i < anCount; i++)
        {
            offset = SkipDnsName(resp, offset);
            if (offset < 0 || offset + 10 > resp.Length) return null;
            int type = (resp[offset] << 8) | resp[offset + 1];
            int cls = (resp[offset + 2] << 8) | resp[offset + 3];
            int rdLen = (resp[offset + 8] << 8) | resp[offset + 9];
            offset += 10;
            if (offset + rdLen > resp.Length) return null;
            if (type == 1 && cls == 1 && rdLen == 4)
                return new IPAddress(resp.Slice(offset, 4));
            offset += rdLen;
        }
        return null;
    }

    private static int SkipDnsName(ReadOnlySpan<byte> pkt, int start)
    {
        int pos = start;
        int steps = 0;
        while (pos < pkt.Length && steps < 128)
        {
            int len = pkt[pos];
            if (len == 0) return pos + 1;
            if ((len & 0xC0) == 0xC0) return pos + 2 <= pkt.Length ? pos + 2 : -1;
            pos += 1 + len;
            steps++;
        }
        return -1;
    }
}

public sealed record HttpProxyTarget(string Host, int Port, string PathAndQuery);

/// <summary>
/// High-concurrency async local mixed SOCKS5 (RFC 1928 TCP + UDP Associate) and HTTP/HTTPS CONNECT proxy
/// bound strictly to 127.0.0.1:&lt;port&gt;. Supports chunked HTTP bodies, AdBlock, and Split Tunnel rules.
/// </summary>
public sealed class LocalProxyServer : IDisposable
{
    private const string Tag = "LocalProxy";
    private const int MaxConcurrentConns = 128;
    private const int HandshakeTimeoutMs = 10_000;
    private const int UpstreamConnectMs = 10_000;
    private const int MaxHttpHeaderBytes = 32 * 1024;

    private readonly TcpListener _listener;
    private readonly Func<WindowsTunnelRouter?> _routerProvider;
    private readonly Func<bool> _adBlockEnabledProvider;
    private readonly Func<Func<string, IPAddress?, bool>?> _bypassMatcherProvider;
    private readonly Func<SplitTunnelMode> _splitModeProvider;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _permits = new(MaxConcurrentConns, MaxConcurrentConns);
    private readonly HashSet<Socket> _openSockets = new();

    private int _disposed;

    public int Port { get; }
    public int BoundPort => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public LocalProxyServer(
        int port,
        Func<WindowsTunnelRouter?> routerProvider,
        Func<bool> adBlockEnabledProvider,
        Func<Func<string, IPAddress?, bool>?>? bypassMatcherProvider = null,
        Func<SplitTunnelMode>? splitModeProvider = null)
    {
        Port = port;
        _routerProvider = routerProvider;
        _adBlockEnabledProvider = adBlockEnabledProvider;
        _bypassMatcherProvider = bypassMatcherProvider ?? (() => null);
        _splitModeProvider = splitModeProvider ?? (() => SplitTunnelMode.All);

        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener.Start(128);
    }

    public void Start()
    {
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        ConnectionLogStore.Append(Tag, $"SOCKS5/HTTP proxy listening on 127.0.0.1:{BoundPort}");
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
                    ConnectionLogStore.Append(Tag, $"Proxy accept stopped: {ex.Message}", isError: true);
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
                    await HandleClientAsync(client).ConfigureAwait(false);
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

    private async Task HandleClientAsync(Socket client)
    {
        if (!RegisterSocket(client)) return;
        try
        {
            client.NoDelay = true;
            using var stream = new BufferedStream(new NetworkStream(client, ownsSocket: false), 8192);
            var peekBuf = new byte[1];
            using var hsCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            hsCts.CancelAfter(HandshakeTimeoutMs);
            int firstRead = await stream.ReadAsync(peekBuf.AsMemory(0, 1), hsCts.Token).ConfigureAwait(false);
            if (firstRead <= 0) return;

            if (peekBuf[0] == 0x05)
                await HandleSocks5Async(client, stream, hsCts.Token).ConfigureAwait(false);
            else
                await HandleHttpAsync(client, stream, peekBuf[0], hsCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_cts.IsCancellationRequested)
                ConnectionLogStore.Append(Tag, $"Proxy client error: {ex.Message}");
        }
        finally
        {
            ReleaseSocket(client);
        }
    }

    private async Task HandleSocks5Async(Socket client, Stream stream, CancellationToken hsToken)
    {
        var header = new byte[1];
        await ReadExactAsync(stream, header, hsToken).ConfigureAwait(false);
        int nMethods = header[0];
        var methods = new byte[nMethods];
        if (nMethods > 0) await ReadExactAsync(stream, methods, hsToken).ConfigureAwait(false);
        if (!methods.Contains((byte)0x00))
        {
            await stream.WriteAsync(new byte[] { 0x05, 0xFF }, hsToken).ConfigureAwait(false);
            await stream.FlushAsync(hsToken).ConfigureAwait(false);
            return;
        }

        await stream.WriteAsync(new byte[] { 0x05, 0x00 }, hsToken).ConfigureAwait(false);
        await stream.FlushAsync(hsToken).ConfigureAwait(false);

        var req = new byte[4];
        await ReadExactAsync(stream, req, hsToken).ConfigureAwait(false);
        if (req[0] != 0x05) return;
        byte cmd = req[1];
        byte atyp = req[3];

        string host;
        switch (atyp)
        {
            case 0x01:
                var ip4 = new byte[4];
                await ReadExactAsync(stream, ip4, hsToken).ConfigureAwait(false);
                host = new IPAddress(ip4).ToString();
                break;
            case 0x03:
                var lenB = new byte[1];
                await ReadExactAsync(stream, lenB, hsToken).ConfigureAwait(false);
                var dom = new byte[lenB[0]];
                await ReadExactAsync(stream, dom, hsToken).ConfigureAwait(false);
                host = Encoding.UTF8.GetString(dom);
                break;
            case 0x04:
                var ip6 = new byte[16];
                await ReadExactAsync(stream, ip6, hsToken).ConfigureAwait(false);
                await stream.WriteAsync(Socks5Reply(0x08), hsToken).ConfigureAwait(false);
                await stream.FlushAsync(hsToken).ConfigureAwait(false);
                return;
            default:
                await stream.WriteAsync(Socks5Reply(0x08), hsToken).ConfigureAwait(false);
                await stream.FlushAsync(hsToken).ConfigureAwait(false);
                return;
        }

        var portBuf = new byte[2];
        await ReadExactAsync(stream, portBuf, hsToken).ConfigureAwait(false);
        int dstPort = (portBuf[0] << 8) | portBuf[1];

        if (cmd == 0x03)
        {
            await HandleSocks5UdpAssociateAsync(client, stream).ConfigureAwait(false);
            return;
        }
        if (cmd != 0x01)
        {
            await stream.WriteAsync(Socks5Reply(0x07), hsToken).ConfigureAwait(false);
            await stream.FlushAsync(hsToken).ConfigureAwait(false);
            return;
        }
        if (dstPort is < 1 or > 65535 || (_adBlockEnabledProvider() && AdBlockFilter.IsBlocked(host)))
        {
            await stream.WriteAsync(Socks5Reply(0x02), hsToken).ConfigureAwait(false);
            await stream.FlushAsync(hsToken).ConfigureAwait(false);
            return;
        }

        Socket upstream;
        try
        {
            upstream = await ConnectUpstreamAsync(host, dstPort, hsToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            await stream.WriteAsync(Socks5Reply(0x02), hsToken).ConfigureAwait(false);
            await stream.FlushAsync(hsToken).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append(Tag, $"SOCKS5 upstream {host}:{dstPort} failed: {ex.Message}");
            await stream.WriteAsync(Socks5Reply(0x05), hsToken).ConfigureAwait(false);
            await stream.FlushAsync(hsToken).ConfigureAwait(false);
            return;
        }

        if (!RegisterSocket(upstream)) return;
        try
        {
            await stream.WriteAsync(Socks5Reply(0x00), _cts.Token).ConfigureAwait(false);
            await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
            await RelayBidirectionalAsync(stream, client, upstream).ConfigureAwait(false);
        }
        finally
        {
            ReleaseSocket(upstream);
        }
    }

    private async Task HandleSocks5UdpAssociateAsync(Socket controlSocket, Stream controlStream)
    {
        var router = _routerProvider();
        if (router == null)
        {
            await controlStream.WriteAsync(Socks5Reply(0x05), _cts.Token).ConfigureAwait(false);
            return;
        }

        using var localUdp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        localUdp.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var tunnelUdp = router.OpenUdpSocket();

        if (!RegisterSocket(localUdp) || !RegisterSocket(tunnelUdp)) return;

        try
        {
            int p = ((IPEndPoint)localUdp.LocalEndPoint!).Port;
            var rep = new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, (byte)(p >> 8), (byte)p };
            await controlStream.WriteAsync(rep, _cts.Token).ConfigureAwait(false);
            await controlStream.FlushAsync(_cts.Token).ConfigureAwait(false);

            IPEndPoint? clientEp = null;
            var allowedPeers = new HashSet<(string Ip, int Port)>();
            var gate = new object();
            using var assocCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);

            var upTask = Task.Run(async () =>
            {
                var buf = ArrayPool<byte>.Shared.Rent(65535);
                try
                {
                    EndPoint any = new IPEndPoint(IPAddress.Any, 0);
                    while (!assocCts.IsCancellationRequested)
                    {
                        var r = await localUdp.ReceiveFromAsync(buf, SocketFlags.None, any, assocCts.Token).ConfigureAwait(false);
                        if (r.RemoteEndPoint is not IPEndPoint sender || !IPAddress.IsLoopback(sender.Address))
                            continue;
                        lock (gate)
                        {
                            clientEp ??= sender;
                            if (!clientEp.Equals(sender)) continue;
                        }

                        var parsed = UnwrapSocks5UdpPacket(buf.AsSpan(0, r.ReceivedBytes));
                        if (parsed == null) continue;
                        var (dstHost, dstPort, payload) = parsed.Value;
                        if (dstPort is < 1 or > 65535) continue;
                        if (_adBlockEnabledProvider() && AdBlockFilter.IsBlocked(dstHost)) continue;

                        var activeRouter = _routerProvider();
                        if (activeRouter == null) break;
                        var resolved = await ResolveSafeIpv4Async(dstHost, activeRouter, assocCts.Token).ConfigureAwait(false);
                        if (resolved == null) continue;

                        lock (gate) allowedPeers.Add((resolved.ToString(), dstPort));
                        await tunnelUdp.SendToAsync(payload, SocketFlags.None, new IPEndPoint(resolved, dstPort), assocCts.Token)
                            .ConfigureAwait(false);
                    }
                }
                catch { }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buf);
                }
            });

            var downTask = Task.Run(async () =>
            {
                var buf = ArrayPool<byte>.Shared.Rent(65535);
                try
                {
                    EndPoint any = new IPEndPoint(IPAddress.Any, 0);
                    while (!assocCts.IsCancellationRequested)
                    {
                        var r = await tunnelUdp.ReceiveFromAsync(buf, SocketFlags.None, any, assocCts.Token).ConfigureAwait(false);
                        if (r.RemoteEndPoint is not IPEndPoint src) continue;

                        IPEndPoint? targetEp;
                        bool allowed;
                        lock (gate)
                        {
                            targetEp = clientEp;
                            allowed = allowedPeers.Contains((src.Address.ToString(), src.Port));
                        }
                        if (targetEp == null || !allowed) continue;
                        var wrapped = WrapSocks5UdpPacket(src.Address, src.Port, buf.AsSpan(0, r.ReceivedBytes));
                        await localUdp.SendToAsync(wrapped, SocketFlags.None, targetEp, assocCts.Token).ConfigureAwait(false);
                    }
                }
                catch { }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buf);
                }
            });

            var drain = new byte[64];
            while (!assocCts.IsCancellationRequested)
            {
                int n = await controlStream.ReadAsync(drain, assocCts.Token).ConfigureAwait(false);
                if (n <= 0) break;
            }
            assocCts.Cancel();
            await Task.WhenAll(upTask, downTask).ConfigureAwait(false);
        }
        finally
        {
            ReleaseSocket(tunnelUdp);
            ReleaseSocket(localUdp);
        }
    }

    private async Task HandleHttpAsync(Socket client, Stream stream, byte firstByte, CancellationToken hsToken)
    {
        var headerText = await ReadHttpHeadersAsync(stream, firstByte, hsToken).ConfigureAwait(false);
        if (headerText == null) return;

        var lines = headerText.Split("\r\n");
        if (lines.Any(l => l.Contains('\r') || l.Contains('\n')))
        {
            await SendHttpErrorAsync(stream, "400 Bad Request", hsToken).ConfigureAwait(false);
            return;
        }
        var reqParts = (lines.FirstOrDefault()?.Trim() ?? string.Empty).Split(' ');
        if (reqParts.Length != 3 || !reqParts[2].StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase))
        {
            await SendHttpErrorAsync(stream, "400 Bad Request", hsToken).ConfigureAwait(false);
            return;
        }

        var method = reqParts[0].ToUpperInvariant();
        var target = reqParts[1];
        var version = reqParts[2];
        var headers = lines.Skip(1).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        var hostHeader = headers.FirstOrDefault(h => h.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))?
            .Split(':', 2).ElementAtOrDefault(1)?.Trim();

        if (method == "CONNECT")
        {
            var auth = ParseConnectAuthority(target);
            if (auth == null)
            {
                await SendHttpErrorAsync(stream, "400 Bad Request", hsToken).ConfigureAwait(false);
                return;
            }
            if (_adBlockEnabledProvider() && AdBlockFilter.IsBlocked(auth.Value.Host))
            {
                await SendHttpErrorAsync(stream, "403 Forbidden", hsToken).ConfigureAwait(false);
                return;
            }

            Socket upstream;
            try
            {
                upstream = await ConnectUpstreamAsync(auth.Value.Host, auth.Value.Port, hsToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                await SendHttpErrorAsync(stream, "403 Forbidden", hsToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                ConnectionLogStore.Append(Tag, $"HTTP CONNECT {auth.Value.Host}:{auth.Value.Port} failed: {ex.Message}");
                await SendHttpErrorAsync(stream, "502 Bad Gateway", hsToken).ConfigureAwait(false);
                return;
            }

            if (!RegisterSocket(upstream)) return;
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), _cts.Token)
                    .ConfigureAwait(false);
                await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
                await RelayBidirectionalAsync(stream, client, upstream).ConfigureAwait(false);
            }
            finally
            {
                ReleaseSocket(upstream);
            }
            return;
        }

        var parsed = ParseHttpProxyTarget(target, hostHeader);
        if (parsed == null)
        {
            await SendHttpErrorAsync(stream, "400 Bad Request", hsToken).ConfigureAwait(false);
            return;
        }
        if (_adBlockEnabledProvider() && AdBlockFilter.IsBlocked(parsed.Host))
        {
            await SendHttpErrorAsync(stream, "403 Forbidden", hsToken).ConfigureAwait(false);
            return;
        }

        bool isChunked = headers.Any(h =>
            h.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) &&
            h.Contains("chunked", StringComparison.OrdinalIgnoreCase));

        long contentLength = 0;
        var clHeader = headers.FirstOrDefault(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
        if (clHeader != null)
        {
            var valStr = clHeader.Split(':', 2).ElementAtOrDefault(1)?.Trim();
            if (long.TryParse(valStr, out long cl) && cl > 0) contentLength = cl;
        }

        Socket upHttp;
        try
        {
            upHttp = await ConnectUpstreamAsync(parsed.Host, parsed.Port, hsToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            await SendHttpErrorAsync(stream, "403 Forbidden", hsToken).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append(Tag, $"HTTP upstream {parsed.Host}:{parsed.Port} failed: {ex.Message}");
            await SendHttpErrorAsync(stream, "502 Bad Gateway", hsToken).ConfigureAwait(false);
            return;
        }

        if (!RegisterSocket(upHttp)) return;
        try
        {
            using var upStream = new NetworkStream(upHttp, ownsSocket: false);
            var sb = new StringBuilder();
            sb.Append(method).Append(' ').Append(parsed.PathAndQuery).Append(' ').Append(version).Append("\r\n");
            foreach (var h in headers)
            {
                if (h.StartsWith("Proxy-Connection:", StringComparison.OrdinalIgnoreCase) ||
                    h.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase) ||
                    h.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                sb.Append(h).Append("\r\n");
            }
            sb.Append("Connection: close\r\n\r\n");

            await upStream.WriteAsync(Encoding.Latin1.GetBytes(sb.ToString()), _cts.Token).ConfigureAwait(false);
            if (isChunked)
                await PumpChunkedAsync(stream, upStream, _cts.Token).ConfigureAwait(false);
            else if (contentLength > 0)
                await PumpBoundedAsync(stream, upStream, contentLength, _cts.Token).ConfigureAwait(false);

            await upStream.FlushAsync(_cts.Token).ConfigureAwait(false);
            try { upHttp.Shutdown(SocketShutdown.Send); } catch { }
            await PumpStreamAsync(upStream, stream, _cts.Token).ConfigureAwait(false);
        }
        finally
        {
            ReleaseSocket(upHttp);
        }
    }

    private async Task<Socket> ConnectUpstreamAsync(string host, int dstPort, CancellationToken ct)
    {
        if (dstPort is < 1 or > 65535) throw new IOException($"Invalid port {dstPort}");
        var router = _routerProvider() ?? throw new IOException("Proxy tunnel not established");
        var clean = host.Trim().Trim('[', ']');
        var matcher = _bypassMatcherProvider();
        var splitMode = _splitModeProvider();

        if (splitMode == SplitTunnelMode.Exclude && matcher != null && matcher(clean, null))
            return await ConnectDirectAsync(clean, dstPort, null, ct).ConfigureAwait(false);

        if (splitMode == SplitTunnelMode.Include && matcher != null && !matcher(clean, null))
        {
            try
            {
                var addrs = await Dns.GetHostAddressesAsync(clean, ct).ConfigureAwait(false);
                var directIp = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (directIp != null && !matcher(clean, directIp))
                    return await ConnectDirectAsync(clean, dstPort, directIp, ct).ConfigureAwait(false);
            }
            catch { }
        }

        var address = await ResolveSafeIpv4Async(clean, router, ct).ConfigureAwait(false)
                      ?? throw new IOException($"DNS resolution failed for {clean}");

        if (matcher != null)
        {
            bool matched = matcher(clean, address);
            bool shouldBypass = (splitMode == SplitTunnelMode.Exclude && matched) ||
                                (splitMode == SplitTunnelMode.Include && !matched);
            if (shouldBypass)
                return await ConnectDirectAsync(clean, dstPort, address, ct).ConfigureAwait(false);
        }

        return await router.OpenTcpAsync(address, dstPort, UpstreamConnectMs, ct).ConfigureAwait(false);
    }

    private static async Task<Socket> ConnectDirectAsync(string host, int dstPort, IPAddress? preResolved, CancellationToken ct)
    {
        var ip = preResolved;
        if (ip == null)
        {
            var addrs = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            ip = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                 ?? throw new IOException($"Direct DNS resolution failed for {host}");
        }
        if (IsBlockedTargetAddress(ip))
            throw new UnauthorizedAccessException($"Blocked local/reserved destination: {host}");

        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connCts.CancelAfter(UpstreamConnectMs);
            await s.ConnectAsync(new IPEndPoint(ip, dstPort), connCts.Token).ConfigureAwait(false);
            return s;
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    private static async Task<IPAddress?> ResolveSafeIpv4Async(string host, WindowsTunnelRouter router, CancellationToken ct)
    {
        var clean = host.Trim().Trim('[', ']');
        if (string.IsNullOrEmpty(clean)) return null;
        var resolved = await router.ResolveIpv4Async(clean, ct).ConfigureAwait(false);
        if (resolved == null) return null;
        if (IsBlockedTargetAddress(resolved))
            throw new UnauthorizedAccessException($"Blocked local/reserved destination: {clean}");
        return resolved;
    }

    private async Task RelayBidirectionalAsync(Stream clientStream, Socket clientSock, Socket upstreamSock)
    {
        using var upStream = new NetworkStream(upstreamSock, ownsSocket: false);
        var downTask = Task.Run(async () =>
        {
            try
            {
                await PumpStreamAsync(upStream, clientStream, _cts.Token).ConfigureAwait(false);
            }
            catch { }
            finally
            {
                try { clientSock.Shutdown(SocketShutdown.Send); } catch { }
            }
        });

        try
        {
            await PumpStreamAsync(clientStream, upStream, _cts.Token).ConfigureAwait(false);
        }
        catch { }
        finally
        {
            try { upstreamSock.Shutdown(SocketShutdown.Send); } catch { }
        }

        await downTask.ConfigureAwait(false);
    }

    private static async Task PumpStreamAsync(Stream input, Stream output, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await input.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false);
                if (n <= 0) break;
                await output.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    private static async Task PumpBoundedAsync(Stream input, Stream output, long remaining, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            while (!ct.IsCancellationRequested && remaining > 0)
            {
                int toRead = (int)Math.Min(buf.Length, remaining);
                int n = await input.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                if (n <= 0) break;
                await output.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                remaining -= n;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    private static async Task PumpChunkedAsync(Stream input, Stream output, CancellationToken ct)
    {
        var lineBuf = new MemoryStream();
        while (!ct.IsCancellationRequested)
        {
            lineBuf.SetLength(0);
            int prev = -1;
            while (lineBuf.Length < 1024)
            {
                var one = new byte[1];
                int r = await input.ReadAsync(one, ct).ConfigureAwait(false);
                if (r <= 0) return;
                lineBuf.WriteByte(one[0]);
                if (prev == '\r' && one[0] == '\n') break;
                prev = one[0];
            }
            var sizeLineBytes = lineBuf.ToArray();
            await output.WriteAsync(sizeLineBytes, ct).ConfigureAwait(false);
            var sizeLine = Encoding.ASCII.GetString(sizeLineBytes).Trim().Split(';')[0];
            if (!int.TryParse(sizeLine, System.Globalization.NumberStyles.HexNumber, null, out int chunkSize) || chunkSize < 0)
                return;
            if (chunkSize == 0)
            {
                var crlf = new byte[2];
                await ReadExactAsync(input, crlf, ct).ConfigureAwait(false);
                await output.WriteAsync(crlf, ct).ConfigureAwait(false);
                return;
            }
            await PumpBoundedAsync(input, output, chunkSize + 2, ct).ConfigureAwait(false);
        }
    }

    private static async Task<string?> ReadHttpHeadersAsync(Stream input, byte firstByte, CancellationToken ct)
    {
        using var ms = new MemoryStream(1024);
        ms.WriteByte(firstByte);
        int state = firstByte == '\r' ? 1 : 0;
        var one = new byte[1];
        while (ms.Length < MaxHttpHeaderBytes)
        {
            int n = await input.ReadAsync(one, ct).ConfigureAwait(false);
            if (n <= 0) return null;
            byte b = one[0];
            ms.WriteByte(b);
            state = (state, b) switch
            {
                (0, (byte)'\r') => 1,
                (1, (byte)'\n') => 2,
                (2, (byte)'\r') => 3,
                (3, (byte)'\n') => 4,
                (_, (byte)'\r') => 1,
                _ => 0,
            };
            if (state == 4)
                return Encoding.Latin1.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
        return null;
    }

    private static async Task ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(read), ct).ConfigureAwait(false);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
    }

    private static Task SendHttpErrorAsync(Stream s, string status, CancellationToken ct)
    {
        var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\n\r\n");
        return s.WriteAsync(bytes, ct).AsTask();
    }

    private static byte[] Socks5Reply(byte rep) =>
        new byte[] { 0x05, rep, 0x00, 0x01, 0, 0, 0, 0, 0, 0 };

    private static (string Host, int Port, byte[] Payload)? UnwrapSocks5UdpPacket(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10 || data[2] != 0) return null;
        byte atyp = data[3];
        int offset = 4;
        string host;
        switch (atyp)
        {
            case 0x01:
                if (data.Length < offset + 6) return null;
                host = new IPAddress(data.Slice(offset, 4)).ToString();
                offset += 4;
                break;
            case 0x03:
                if (data.Length < offset + 1) return null;
                int dlen = data[offset++];
                if (data.Length < offset + dlen + 2) return null;
                host = Encoding.UTF8.GetString(data.Slice(offset, dlen));
                offset += dlen;
                break;
            case 0x04:
                if (data.Length < offset + 18) return null;
                host = new IPAddress(data.Slice(offset, 16)).ToString();
                offset += 16;
                break;
            default:
                return null;
        }
        int port = (data[offset] << 8) | data[offset + 1];
        offset += 2;
        if (port is < 1 or > 65535) return null;
        return (host, port, data[offset..].ToArray());
    }

    private static byte[] WrapSocks5UdpPacket(IPAddress addr, int port, ReadOnlySpan<byte> payload)
    {
        var rawAddr = addr.GetAddressBytes();
        byte atyp = addr.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)0x04 : (byte)0x01;
        var pkt = new byte[4 + rawAddr.Length + 2 + payload.Length];
        pkt[3] = atyp;
        Buffer.BlockCopy(rawAddr, 0, pkt, 4, rawAddr.Length);
        pkt[4 + rawAddr.Length] = (byte)(port >> 8);
        pkt[5 + rawAddr.Length] = (byte)port;
        payload.CopyTo(pkt.AsSpan(4 + rawAddr.Length + 2));
        return pkt;
    }

    public static bool IsBlockedTargetAddress(IPAddress addr)
    {
        if (IPAddress.IsLoopback(addr)) return true;
        if (addr.Equals(IPAddress.Any) || addr.Equals(IPAddress.IPv6Any) || addr.Equals(IPAddress.Broadcast)) return true;
        if (addr.IsIPv6LinkLocal || addr.IsIPv6Multicast || addr.IsIPv6SiteLocal) return true;
        if (addr.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            if (addr.TryWriteBytes(b, out _))
            {
                if (b[0] == 169 && b[1] == 254) return true; // link-local
                if (b[0] >= 224) return true; // multicast / reserved
            }
        }
        return false;
    }

    public static (string Host, int Port)? ParseConnectAuthority(string authority)
    {
        var trimmed = authority.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Contains('\r') || trimmed.Contains('\n')) return null;
        if (trimmed.StartsWith('['))
        {
            int close = trimmed.IndexOf(']');
            if (close <= 1) return null;
            var host = trimmed[1..close];
            var portPart = trimmed[(close + 1)..];
            int? port = string.IsNullOrEmpty(portPart) ? 443 :
                portPart.StartsWith(':') && int.TryParse(portPart[1..], out int p) ? p : null;
            return port is >= 1 and <= 65535 ? (host, port.Value) : null;
        }
        int colon = trimmed.LastIndexOf(':');
        if (colon > 0 && colon < trimmed.Length - 1)
        {
            var host = trimmed[..colon];
            if (!int.TryParse(trimmed[(colon + 1)..], out int port) || port is < 1 or > 65535) return null;
            return (host, port);
        }
        return colon < 0 ? (trimmed, 443) : null;
    }

    public static HttpProxyTarget? ParseHttpProxyTarget(string target, string? hostHeader)
    {
        var trimmed = target.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Contains('\r') || trimmed.Contains('\n')) return null;
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
                return null;
            int port = uri.Port is >= 1 and <= 65535 ? uri.Port :
                (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 443 : 80);
            var pq = string.IsNullOrEmpty(uri.PathAndQuery) ? "/" : uri.PathAndQuery;
            return new HttpProxyTarget(uri.Host, port, pq);
        }
        if (string.IsNullOrWhiteSpace(hostHeader) || hostHeader.Contains('\r') || hostHeader.Contains('\n'))
            return null;
        var hdr = hostHeader.Trim();
        (string Host, int Port)? auth;
        if (hdr.StartsWith('['))
        {
            var parsed = ParseConnectAuthority(hdr);
            auth = parsed == null ? null : (hdr.EndsWith(']') ? (parsed.Value.Host, 80) : parsed);
        }
        else if (hdr.Count(c => c == ':') == 1)
        {
            auth = ParseConnectAuthority(hdr);
        }
        else
        {
            auth = (hdr, 80);
        }
        if (auth == null) return null;
        var path = trimmed.StartsWith('/') ? trimmed : "/" + trimmed;
        return new HttpProxyTarget(auth.Value.Host, auth.Value.Port, path);
    }

    private static void SafeClose(Socket? s)
    {
        if (s == null) return;
        try { s.Dispose(); } catch { }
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
