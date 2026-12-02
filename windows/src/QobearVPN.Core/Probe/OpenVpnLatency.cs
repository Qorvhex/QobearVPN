using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using QobearVPN.Core.Models;
using QobearVPN.Core.Native;
using QobearVPN.Core.Profiles;
using QobearVPN.Core.Relay;
using QobearVPN.Core.Storage;

namespace QobearVPN.Core.Probe;

public static class OpenVpnLatency
{
    private const int MaxCandidates = 6;
    private const int ReplyMs = 2_800;
    private const int TlsMs = 4_000;
    private const int DnsTimeoutMs = 2_500;
    private const int ProbeHardTimeoutMs = 6_500;
    private const int FlightBytes = 2048;

    private sealed record Handshake(long? RttMs, bool Tls, bool TcpConnected = false);

    public static bool IsTlsAlert(byte[] payload) => payload.Length > 0 && payload[0] == 0x15;

    public static bool IsTlsHandshakeStart(byte[] payload) =>
        payload.Length >= 2 && payload[0] == 0x16 && payload[1] == 0x03;

    public static async Task<ProbeResult> MeasureAsync(
        Profile profile,
        BypassRegion bypassRegion,
        bool dpiBypass = false,
        CancellationToken ct = default)
    {
        var relay = bypassRegion.EffectiveDpiRelay(dpiBypass);

        if (ProfileRuntime.IsTunnelBear(profile))
            return await MeasureTunnelBearAsync(profile, relay, ct).ConfigureAwait(false);

        var remote = profile.Remotes[0];
        bool tcp = remote.Protocol.StartsWith("tcp", StringComparison.OrdinalIgnoreCase);
        var method = tcp ? "OPENVPN_TCP_TLS" : "OPENVPN_UDP_TLS";
        if (profile.AuthenticatedControl)
            return await ProbeWithNativeCoreAsync(profile, relay, ct).ConfigureAwait(false);

        try
        {
            ct.ThrowIfCancellationRequested();
            using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            dnsCts.CancelAfter(DnsTimeoutMs);
            var resolved = await Dns.GetHostAddressesAsync(remote.Host, dnsCts.Token).ConfigureAwait(false);
            var address = resolved.FirstOrDefault(ip =>
                remote.Protocol.Contains('4') ? ip.AddressFamily == AddressFamily.InterNetwork :
                remote.Protocol.Contains('6') ? ip.AddressFamily == AddressFamily.InterNetworkV6 :
                ip.AddressFamily == AddressFamily.InterNetwork) ?? resolved.FirstOrDefault();

            if (address == null) throw new InvalidOperationException("No address resolved");

            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(ProbeHardTimeoutMs);
            var r = tcp
                ? await HandshakeTcpAsync(address, remote.Port, relay, probeCts.Token).ConfigureAwait(false)
                : await HandshakeUdpAsync(address, remote.Port, probeCts.Token).ConfigureAwait(false);

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (r.Tls && r.RttMs.HasValue)
                return new ProbeResult(r.RttMs, now, method, null, new[] { address.ToString() });
            if (r.TcpConnected || r.RttMs.HasValue)
                return new ProbeResult(null, now, method, "FAKE_PING");
            return new ProbeResult(null, now, method, "NO_RESPONSE");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append("Probe", $"{profile.Name}: {ex.Message}");
            return new ProbeResult(null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), method, "NO_RESPONSE");
        }
    }

    private static async Task<ProbeResult> ProbeWithNativeCoreAsync(
        Profile profile,
        RelayProfile? relay,
        CancellationToken ct)
    {
        bool tcp = profile.Remotes.Any(r => r.Protocol.StartsWith("tcp", StringComparison.OrdinalIgnoreCase));
        var method = relay != null && tcp ? "OPENVPN_DPI_TLS" : (tcp ? "OPENVPN_NATIVE_TCP" : "OPENVPN_NATIVE_UDP");

        if (!QobearCoreInterop.IsAvailable())
        {
            ConnectionLogStore.Append("Probe", $"Native OpenVPN core unavailable for {profile.Name}", isError: true);
            return new ProbeResult(null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), method, "CORE_UNAVAILABLE");
        }

        ct.ThrowIfCancellationRequested();
        SplitBypassRelay? tempRelay = null;
        long handle = QobearCoreInterop.CreateClient();
        if (handle == 0)
            return new ProbeResult(null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), method, "NO_RESPONSE");

        try
        {
            string rawConfig;
            if (relay != null && tcp)
            {
                var endpoints = new List<(string Host, int Port)>();
                foreach (var rem in profile.Remotes)
                {
                    IPAddress[] ips = Array.Empty<IPAddress>();
                    try
                    {
                        using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        dnsCts.CancelAfter(DnsTimeoutMs);
                        ips = await Dns.GetHostAddressesAsync(rem.Host, dnsCts.Token).ConfigureAwait(false);
                    }
                    catch { }
                    var v4 = ips.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
                    if (v4.Count == 0) v4.Add(rem.Host);
                    foreach (var ip in v4) endpoints.Add((ip, rem.Port));
                }
                endpoints = endpoints.Distinct().ToList();
                tempRelay = new SplitBypassRelay(endpoints, relay);
                tempRelay.Start();
                rawConfig = ProfileRuntime.Effective(profile, forceTcp: false, relayPort: tempRelay.LocalPort);
            }
            else
            {
                rawConfig = ProfileRuntime.Effective(profile, forceTcp: false, relayPort: null);
            }

            var effectiveConfig = SingleShotProbeConfig(rawConfig);
            using var hardCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hardCts.CancelAfter(ProbeHardTimeoutMs);
            using var reg = hardCts.Token.Register(() =>
            {
                QobearCoreInterop.StopClient(handle);
                tempRelay?.Dispose();
            });

            string outcome = await Task.Run(() => QobearCoreInterop.ProbeHandshake(handle, effectiveConfig, 3), CancellationToken.None)
                .ConfigureAwait(false);

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (outcome.StartsWith("OK:", StringComparison.Ordinal))
            {
                if (long.TryParse(outcome.AsSpan(3), out long ms) && ms >= 1)
                {
                    var healthy = profile.Remotes.Select(r => r.Host).Distinct().ToArray();
                    return new ProbeResult(ms, now, method, null, healthy);
                }
                return new ProbeResult(null, now, method, "FAKE_PING");
            }
            if (outcome is "TLS_BLOCKED" or "CERT_VERIFY_FAIL" or "TLS_VERSION_MIN")
                return new ProbeResult(null, now, method, "FAKE_PING");
            return new ProbeResult(null, now, method, "NO_RESPONSE");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ConnectionLogStore.Append("Probe", $"Probe exception ({profile.Name}): {ex.Message}", isError: true);
            return new ProbeResult(null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), method, "NO_RESPONSE");
        }
        finally
        {
            tempRelay?.Dispose();
            QobearCoreInterop.ReleaseClient(handle);
        }
    }

    private static string SingleShotProbeConfig(string config)
    {
        bool keptRemote = false;
        var outLines = new List<string>();
        foreach (var line in config.Split('\n'))
        {
            var t = line.Trim();
            var sp = t.IndexOf(' ');
            var key = (sp < 0 ? t : t[..sp]).ToLowerInvariant();
            switch (key)
            {
                case "remote-random":
                case "resolv-retry":
                case "connect-retry":
                case "connect-retry-max":
                case "server-poll-timeout":
                    break;
                case "remote":
                    if (!keptRemote)
                    {
                        keptRemote = true;
                        outLines.Add(line);
                    }
                    break;
                default:
                    outLines.Add(line);
                    break;
            }
        }
        outLines.Add("resolv-retry 0");
        outLines.Add("connect-retry-max 1");
        outLines.Add("server-poll-timeout 3");
        return string.Join('\n', outLines);
    }

    private static async Task<ProbeResult> MeasureTunnelBearAsync(
        Profile profile,
        RelayProfile? relay,
        CancellationToken ct)
    {
        var method = relay != null ? "OPENVPN_DPI_TLS" : "OPENVPN_DIRECT_TLS";
        var candidates = await CandidatesAsync(profile, ct).ConfigureAwait(false);
        if (candidates.Count == 0)
            return new ProbeResult(null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), method, "NO_RESPONSE");

        var tasks = candidates.Select(async ipStr =>
        {
            using var hardCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hardCts.CancelAfter(ProbeHardTimeoutMs);
            try
            {
                var ip = IPAddress.Parse(ipStr);
                var hs = await HandshakeTcpAsync(ip, ProfileRuntime.TunnelBearTcpPort, relay, hardCts.Token).ConfigureAwait(false);
                return (ipStr, hs);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return (ipStr, hs: new Handshake(null, false));
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var passed = results
            .Where(x => x.hs.Tls && x.hs.RttMs.HasValue)
            .OrderBy(x => x.hs.RttMs!.Value)
            .ToArray();

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (passed.Length > 0)
        {
            return new ProbeResult(
                passed[0].hs.RttMs,
                now,
                method,
                null,
                passed.Select(p => p.ipStr).ToArray());
        }
        if (results.Any(x => x.hs.TcpConnected || x.hs.RttMs.HasValue))
            return new ProbeResult(null, now, method, "FAKE_PING");
        return new ProbeResult(null, now, method, "NO_RESPONSE");
    }

    public static async Task<IReadOnlyList<string>> CandidatesAsync(Profile profile, CancellationToken ct = default)
    {
        var host = profile.Remotes[0].Host;
        var fresh = new List<string>();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(DnsTimeoutMs);
            var addrs = await Dns.GetHostAddressesAsync(host, cts.Token).ConfigureAwait(false);
            foreach (var a in addrs)
            {
                if (a.AddressFamily == AddressFamily.InterNetwork)
                    fresh.Add(a.ToString());
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch { }

        return fresh
            .Concat(profile.Probe?.HealthyHosts ?? Array.Empty<string>())
            .Distinct(StringComparer.Ordinal)
            .Take(MaxCandidates)
            .ToArray();
    }

    private static async Task<Handshake> HandshakeTcpAsync(
        IPAddress address,
        int port,
        RelayProfile? relay,
        CancellationToken ct)
    {
        using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        if (relay != null)
            socket.ReceiveBufferSize = Math.Max(512, relay.ClampWindow);

        bool tcpConnected = false;
        try
        {
            var swConnect = Stopwatch.StartNew();
            using (var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connCts.CancelAfter(ReplyMs);
                await socket.ConnectAsync(new IPEndPoint(address, port), connCts.Token).ConfigureAwait(false);
            }
            long connectRtt = Math.Max(1L, swConnect.ElapsedMilliseconds);
            tcpConnected = true;

            var session = RandomNumberGenerator.GetBytes(8);
            var swReset = Stopwatch.StartNew();
            await SendFrameAsync(socket, OpenVpnProbePacket.Request(session), ct).ConfigureAwait(false);

            var reply = await ReadFrameAsync(socket, ReplyMs, ct).ConfigureAwait(false);
            if (!OpenVpnProbePacket.Accepts(reply, session))
                return new Handshake(null, false, tcpConnected);

            long resetRtt = Math.Max(1L, swReset.ElapsedMilliseconds);
            long singleRtt = Math.Max(1L, Math.Min(connectRtt, resetRtt));

            var helloBytes = await GenerateClientHelloAsync().ConfigureAwait(false);
            var hello = OpenVpnProbePacket.Control(
                session: session,
                ackId: OpenVpnProbePacket.PacketId(reply),
                remoteSession: OpenVpnProbePacket.ServerSession(reply),
                packetId: 1L,
                payload: helloBytes);
            var framed = Frame(hello);

            if (relay != null)
                await WriteSplitAsync(socket, framed, relay, ct).ConfigureAwait(false);
            else
                await SendAllAsync(socket, framed, ct).ConfigureAwait(false);

            var deadline = Environment.TickCount64 + TlsMs;
            int got = 0;
            bool sawTlsHandshake = false;
            while (!ct.IsCancellationRequested)
            {
                int remaining = (int)(deadline - Environment.TickCount64);
                if (remaining <= 0) break;
                byte[] pkt;
                try
                {
                    pkt = await ReadFrameAsync(socket, remaining, ct).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                var tls = OpenVpnProbePacket.ControlPayload(pkt);
                if (tls == null) continue;
                if (IsTlsAlert(tls))
                    return new Handshake(singleRtt, false, true);
                if (!sawTlsHandshake && IsTlsHandshakeStart(tls))
                    sawTlsHandshake = true;
                got += tls.Length;
                if (sawTlsHandshake && got >= FlightBytes)
                    return new Handshake(singleRtt, true, true);
            }
            return new Handshake(singleRtt, false, true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new Handshake(null, false, tcpConnected);
        }
        catch
        {
            return new Handshake(null, false, tcpConnected);
        }
    }

    private static async Task<Handshake> HandshakeUdpAsync(
        IPAddress address,
        int port,
        CancellationToken ct)
    {
        using var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), ct).ConfigureAwait(false);
            var session = RandomNumberGenerator.GetBytes(8);
            var sw = Stopwatch.StartNew();
            var req = OpenVpnProbePacket.Request(session);
            await socket.SendAsync(req, SocketFlags.None, ct).ConfigureAwait(false);

            var recvBuf = new byte[4096];
            byte[]? reply = null;
            var deadline = Environment.TickCount64 + ReplyMs;
            while (!ct.IsCancellationRequested && reply == null)
            {
                int rem = (int)(deadline - Environment.TickCount64);
                if (rem <= 0) break;
                using var rCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                rCts.CancelAfter(rem);
                try
                {
                    int n = await socket.ReceiveAsync(recvBuf, SocketFlags.None, rCts.Token).ConfigureAwait(false);
                    var data = recvBuf[..n];
                    if (OpenVpnProbePacket.Accepts(data, session)) reply = data;
                }
                catch
                {
                    break;
                }
            }
            if (reply == null) return new Handshake(null, false);
            long rtt = Math.Max(1L, sw.ElapsedMilliseconds);

            var helloBytes = await GenerateClientHelloAsync().ConfigureAwait(false);
            var hello = OpenVpnProbePacket.Control(
                session: session,
                ackId: OpenVpnProbePacket.PacketId(reply),
                remoteSession: OpenVpnProbePacket.ServerSession(reply),
                packetId: 1L,
                payload: helloBytes);
            await socket.SendAsync(hello, SocketFlags.None, ct).ConfigureAwait(false);

            var until = Environment.TickCount64 + TlsMs;
            int got = 0;
            bool sawTlsHandshake = false;
            while (!ct.IsCancellationRequested)
            {
                int rem = (int)(until - Environment.TickCount64);
                if (rem <= 0) break;
                using var rCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                rCts.CancelAfter(rem);
                int n;
                try
                {
                    n = await socket.ReceiveAsync(recvBuf, SocketFlags.None, rCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                var tls = OpenVpnProbePacket.ControlPayload(recvBuf[..n]);
                if (tls == null) continue;
                if (IsTlsAlert(tls)) return new Handshake(rtt, false);
                if (!sawTlsHandshake && IsTlsHandshakeStart(tls)) sawTlsHandshake = true;
                got += tls.Length;
                if (sawTlsHandshake && got >= FlightBytes) return new Handshake(rtt, true);
            }
            return new Handshake(rtt, false);
        }
        catch
        {
            return new Handshake(null, false);
        }
    }

    private static byte[] Frame(byte[] packet)
    {
        var outBytes = new byte[2 + packet.Length];
        outBytes[0] = (byte)(packet.Length >> 8);
        outBytes[1] = (byte)packet.Length;
        Buffer.BlockCopy(packet, 0, outBytes, 2, packet.Length);
        return outBytes;
    }

    private static Task SendFrameAsync(Socket s, byte[] packet, CancellationToken ct) =>
        SendAllAsync(s, Frame(packet), ct);

    private static async Task SendAllAsync(Socket s, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        int sent = 0;
        while (sent < data.Length)
        {
            int n = await s.SendAsync(data[sent..], SocketFlags.None, ct).ConfigureAwait(false);
            if (n <= 0) throw new IOException("Socket closed");
            sent += n;
        }
    }

    private static async Task<byte[]> ReadFrameAsync(Socket s, int timeoutMs, CancellationToken ct)
    {
        using var rCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        rCts.CancelAfter(Math.Max(1, timeoutMs));
        var lenBuf = new byte[2];
        await ReadExactAsync(s, lenBuf, rCts.Token).ConfigureAwait(false);
        int length = (lenBuf[0] << 8) | lenBuf[1];
        if (length is < 1 or > 4096) throw new IOException("Invalid OpenVPN frame length");
        var payload = new byte[length];
        await ReadExactAsync(s, payload, rCts.Token).ConfigureAwait(false);
        return payload;
    }

    private static async Task ReadExactAsync(Socket s, byte[] buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await s.ReceiveAsync(buf.AsMemory(read), SocketFlags.None, ct).ConfigureAwait(false);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
    }

    private static async Task WriteSplitAsync(Socket s, byte[] bytes, RelayProfile relay, CancellationToken ct)
    {
        int spread = Math.Max(1, relay.MaxPiece - relay.MinPiece + 1);
        int at = 0;
        bool first = true;
        while (at < bytes.Length && !ct.IsCancellationRequested)
        {
            int size = first ? 1 : relay.MinPiece + RandomNumberGenerator.GetInt32(spread);
            first = false;
            int end = Math.Min(bytes.Length, at + size);
            await SendAllAsync(s, bytes.AsMemory(at, end - at), ct).ConfigureAwait(false);
            at = end;
            if (at < bytes.Length && !ct.IsCancellationRequested)
            {
                int delayMs = relay.PauseMinMs + RandomNumberGenerator.GetInt32(Math.Max(1, relay.PauseSpreadMs));
                if (delayMs > 0) await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
        }
    }

    private static byte[]? _cachedClientHello;

    private static async Task<byte[]> GenerateClientHelloAsync()
    {
        if (_cachedClientHello != null) return _cachedClientHello;
        var cap = new CaptureHelloStream();
        using var ssl = new SslStream(cap, leaveInnerStreamOpen: false, (_, _, _, _) => true);
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "openvpn.qobear.local",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }).ConfigureAwait(false);
        }
        catch
        {
        }
        if (cap.Captured is { Length: > 0 } bytes)
        {
            _cachedClientHello = bytes;
            return bytes;
        }
        // Fallback minimal TLS 1.2 ClientHello header if Schannel refused
        return new byte[] { 0x16, 0x03, 0x01, 0x00, 0x05, 0x01, 0x00, 0x00, 0x01, 0x00 };
    }

    private sealed class CaptureHelloStream : Stream
    {
        public byte[]? Captured { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(0);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(0);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            Captured ??= buffer.AsSpan(offset, count).ToArray();
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Captured ??= buffer.ToArray();
            return ValueTask.CompletedTask;
        }
    }
}
