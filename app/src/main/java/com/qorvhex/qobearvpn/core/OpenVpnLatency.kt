package com.qorvhex.qobearvpn.core

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.os.Build
import android.os.ParcelFileDescriptor
import android.system.Os
import androidx.annotation.Keep
import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.model.BypassRegion
import com.qorvhex.qobearvpn.model.ProbeResult
import com.qorvhex.qobearvpn.model.Profile
import com.qorvhex.qobearvpn.model.RelayProfile
import com.qorvhex.qobearvpn.service.OpenVpnRuntime
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.io.DataInputStream
import java.io.OutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.Inet6Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.nio.ByteBuffer
import java.security.SecureRandom
import javax.net.ssl.SSLContext
import kotlin.concurrent.thread
import kotlin.coroutines.resume

object OpenVpnLatency {
    private const val MAX_CANDIDATES = 6
    private const val REPLY_MS = 2_800
    private const val TLS_MS = 4_000
    private const val DNS_TIMEOUT_MS = 2_500L
    private const val PROBE_HARD_TIMEOUT_MS = 6_500L
    private const val FLIGHT_BYTES = 2048

    private fun singleShotProbeConfig(config: String): String {
        var keptRemote = false
        val out = mutableListOf<String>()
        for (line in config.lineSequence()) {
            val t = line.trim()
            val key = t.substringBefore(' ').lowercase()
            when (key) {
                "remote-random", "resolv-retry", "connect-retry", "connect-retry-max", "server-poll-timeout" -> Unit
                "remote" -> {
                    if (!keptRemote) {
                        keptRemote = true
                        out += line
                    }
                }
                else -> out += line
            }
        }
        out += "resolv-retry 0"
        out += "connect-retry-max 1"
        out += "server-poll-timeout 3"
        return out.joinToString("\n")
    }

    private data class Handshake(val rttMs: Long?, val tls: Boolean, val tcpConnected: Boolean = false)

    private val tlsContext by lazy {
        SSLContext.getInstance("TLS").apply { init(null, null, null) }
    }

    internal fun isTlsAlert(payload: ByteArray): Boolean =
        payload.isNotEmpty() && (payload[0].toInt() and 0xFF) == 0x15

    internal fun isTlsHandshakeStart(payload: ByteArray): Boolean =
        payload.size >= 2 &&
            (payload[0].toInt() and 0xFF) == 0x16 &&
            (payload[1].toInt() and 0xFF) == 0x03

    suspend fun measure(
        context: Context,
        profile: Profile,
        bypassRegion: BypassRegion,
        dpiBypass: Boolean = false,
    ): ProbeResult = withContext(Dispatchers.IO) {
        val relay = bypassRegion.effectiveDpiRelay(dpiBypass)
        val physicalNetwork = activePhysicalNetwork(context)

        if (ProfileRuntime.isTunnelBear(profile)) {
            return@withContext measureTunnelBear(profile, relay, physicalNetwork)
        }
        val remote = profile.remotes.first()
        val tcp = remote.protocol.startsWith("tcp")
        val method = if (tcp) "OPENVPN_TCP_TLS" else "OPENVPN_UDP_TLS"
        if (profile.authenticatedControl) {
            return@withContext probeWithNativeCore(profile, relay, physicalNetwork)
        }
        try {
            currentCoroutineContext().ensureActive()
            val resolved = withTimeoutOrNull(DNS_TIMEOUT_MS) {
                physicalNetwork?.getAllByName(remote.host) ?: InetAddress.getAllByName(remote.host)
            }
            val address = resolved?.firstOrNull {
                when {
                    remote.protocol.contains('4') -> it is Inet4Address
                    remote.protocol.contains('6') -> it is Inet6Address
                    else -> true
                }
            } ?: error("No address resolved")

            val r = withTimeoutOrNull(PROBE_HARD_TIMEOUT_MS) {
                if (tcp) {
                    handshakeTcp(address, remote.port, relay, physicalNetwork)
                } else {
                    handshakeUdp(address, remote.port, physicalNetwork)
                }
            } ?: Handshake(null, false)
            when {
                r.tls && r.rttMs != null ->
                    ProbeResult(r.rttMs, System.currentTimeMillis(), method, healthy = listOfNotNull(address.hostAddress))
                r.tcpConnected || r.rttMs != null ->
                    ProbeResult(null, System.currentTimeMillis(), method, "FAKE_PING")
                else ->
                    ProbeResult(null, System.currentTimeMillis(), method, "NO_RESPONSE")
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            ConnectionLogStore.append("Probe", "${profile.name}: ${e.message}")
            ProbeResult(null, System.currentTimeMillis(), method, "NO_RESPONSE")
        }
    }

    @Keep
    private class ProbeNativeCallback {
        @Keep
        fun configureTun(operation: String, value: Int): Boolean {
            if (operation == "protect") {
                return OpenVpnRuntime.protectFd(value)
            }
            return true
        }
    }

    private suspend fun probeWithNativeCore(
        profile: Profile,
        relay: RelayProfile?,
        physicalNetwork: Network?,
    ): ProbeResult {
        val tcp = profile.remotes.any { it.protocol.startsWith("tcp", ignoreCase = true) }
        val method = when {
            relay != null && tcp -> "OPENVPN_DPI_TLS"
            tcp -> "OPENVPN_NATIVE_TCP"
            else -> "OPENVPN_NATIVE_UDP"
        }
        if (!OpenVpnNative.available()) {
            ConnectionLogStore.append("Probe", "Native OpenVPN core unavailable for ${profile.name}", isError = true)
            return ProbeResult(null, System.currentTimeMillis(), method, "CORE_UNAVAILABLE")
        }

        currentCoroutineContext().ensureActive()
        var tempRelay: SplitBypassRelay? = null
        val handle = OpenVpnNative.create()
        if (handle == 0L) {
            return ProbeResult(null, System.currentTimeMillis(), method, "NO_RESPONSE")
        }

        return try {
            val rawConfig = if (relay != null && tcp) {
                val endpoints = profile.remotes.flatMap { rem ->
                    val ips = withTimeoutOrNull(DNS_TIMEOUT_MS) {
                        runCatching {
                            (physicalNetwork?.getAllByName(rem.host) ?: InetAddress.getAllByName(rem.host))
                                .filterIsInstance<Inet4Address>()
                                .mapNotNull { it.hostAddress }
                        }.getOrDefault(emptyList())
                    }.orEmpty().ifEmpty { listOf(rem.host) }
                    ips.map { ip -> ip to rem.port }
                }.distinct()
                val splitRelay = SplitBypassRelay(
                    endpoints = endpoints,
                    profile = relay,
                    protectSocket = { s ->
                        runCatching { physicalNetwork?.bindSocket(s) }.onFailure { err ->
                            ConnectionLogStore.append("Probe", "Relay bindSocket failed: ${err.message}")
                        }
                        OpenVpnRuntime.protect(s)
                    },
                )
                tempRelay = splitRelay
                splitRelay.start()
                ProfileRuntime.effective(profile, forceTcp = false, relayPort = splitRelay.localPort)
            } else {
                ProfileRuntime.effective(profile, forceTcp = false, relayPort = null)
            }
            val effectiveConfig = singleShotProbeConfig(rawConfig)

            val outcome = withTimeoutOrNull(PROBE_HARD_TIMEOUT_MS) {
                suspendCancellableCoroutine<String> { cont ->
                    cont.invokeOnCancellation {
                        runCatching { OpenVpnNative.stop(handle) }
                        runCatching { tempRelay?.close() }
                    }
                    thread(name = "qobear-probe-native", isDaemon = true) {
                        val res = runCatching {
                            OpenVpnNative.probeHandshake(
                                handle,
                                effectiveConfig,
                                3,
                                ProbeNativeCallback(),
                            )
                        }.getOrElse { err ->
                            ConnectionLogStore.append("Probe", "Native probe error (${profile.name}): ${err.message}", isError = true)
                            "NO_RESPONSE"
                        }
                        if (cont.isActive) cont.resume(res)
                    }
                }
            } ?: run {
                runCatching { OpenVpnNative.stop(handle) }
                "NO_RESPONSE"
            }

            val now = System.currentTimeMillis()
            when {
                outcome.startsWith("OK:") -> {
                    val ms = outcome.removePrefix("OK:").toLongOrNull()?.coerceAtLeast(1L)
                    if (ms != null) {
                        val healthy = profile.remotes.map { it.host }.distinct()
                        ProbeResult(ms, now, method, healthy = healthy)
                    } else {
                        ProbeResult(null, now, method, "FAKE_PING")
                    }
                }
                outcome == "TLS_BLOCKED" || outcome == "CERT_VERIFY_FAIL" || outcome == "TLS_VERSION_MIN" ->
                    ProbeResult(null, now, method, "FAKE_PING")
                else ->
                    ProbeResult(null, now, method, "NO_RESPONSE")
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            ConnectionLogStore.append("Probe", "Probe exception (${profile.name}): ${e.message}", isError = true)
            ProbeResult(null, System.currentTimeMillis(), method, "NO_RESPONSE")
        } finally {
            runCatching { tempRelay?.close() }
            runCatching { OpenVpnNative.release(handle) }
        }
    }

    private suspend fun measureTunnelBear(
        profile: Profile,
        relay: RelayProfile?,
        physicalNetwork: Network?,
    ): ProbeResult = coroutineScope {
        val method = if (relay != null) "OPENVPN_DPI_TLS" else "OPENVPN_DIRECT_TLS"
        val candidates = candidates(profile, physicalNetwork)
        if (candidates.isEmpty()) {
            return@coroutineScope ProbeResult(null, System.currentTimeMillis(), method, "NO_RESPONSE")
        }
        val results = candidates.map { ip ->
            async {
                val res = withTimeoutOrNull(PROBE_HARD_TIMEOUT_MS) {
                    try {
                        handshakeTcp(InetAddress.getByName(ip), ProfileRuntime.TUNNELBEAR_TCP_PORT, relay, physicalNetwork)
                    } catch (e: CancellationException) {
                        throw e
                    } catch (_: Exception) {
                        Handshake(null, false)
                    }
                } ?: Handshake(null, false)
                ip to res
            }
        }.awaitAll()

        val passed = results.filter { it.second.tls && it.second.rttMs != null }
            .sortedBy { it.second.rttMs }

        when {
            passed.isNotEmpty() -> ProbeResult(
                millis = passed.first().second.rttMs,
                checkedAt = System.currentTimeMillis(),
                method = method,
                healthy = passed.map { it.first },
            )
            results.any { it.second.tcpConnected || it.second.rttMs != null } ->
                ProbeResult(null, System.currentTimeMillis(), method, "FAKE_PING")
            else ->
                ProbeResult(null, System.currentTimeMillis(), method, "NO_RESPONSE")
        }
    }

    suspend fun candidates(profile: Profile, physicalNetwork: Network? = null): List<String> {
        val host = profile.remotes.first().host
        val fresh = withTimeoutOrNull(DNS_TIMEOUT_MS) {
            runCatching {
                val all = physicalNetwork?.getAllByName(host) ?: InetAddress.getAllByName(host)
                all.filterIsInstance<Inet4Address>().mapNotNull { it.hostAddress }
            }.getOrDefault(emptyList())
        }.orEmpty()
        currentCoroutineContext().ensureActive()
        return (fresh + profile.probe?.healthy.orEmpty()).distinct().take(MAX_CANDIDATES)
    }

    private suspend fun handshakeTcp(
        address: InetAddress,
        port: Int,
        relay: RelayProfile?,
        physicalNetwork: Network?,
    ): Handshake = suspendCancellableCoroutine { cont ->
        val socket = runCatching {
            physicalNetwork?.socketFactory?.createSocket() ?: Socket()
        }.getOrElse {
            cont.resume(Handshake(null, false))
            return@suspendCancellableCoroutine
        }
        cont.invokeOnCancellation { runCatching { socket.close() } }

        thread(name = "qobear-probe-tcp", isDaemon = true) {
            var tcpConnected = false
            try {
                socket.use { s ->
                    OpenVpnRuntime.protect(s)
                    s.tcpNoDelay = true
                    val connectStart = System.nanoTime()
                    s.connect(InetSocketAddress(address, port), REPLY_MS)
                    val connectRtt = ((System.nanoTime() - connectStart) / 1_000_000).coerceAtLeast(1)
                    tcpConnected = true
                    if (relay != null) clampWindow(s, relay.clampWindow)
                    s.soTimeout = REPLY_MS
                    val out = s.getOutputStream()
                    val input = DataInputStream(s.getInputStream())
                    val session = ByteArray(8).also { SecureRandom().nextBytes(it) }
                    val resetStart = System.nanoTime()
                    out.write(frame(OpenVpnProbePacket.request(session)))
                    out.flush()

                    val reply = readFrame(input)
                    if (!OpenVpnProbePacket.accepts(reply, session)) {
                        if (cont.isActive) cont.resume(Handshake(null, false, tcpConnected = true))
                        return@thread
                    }
                    val resetRtt = ((System.nanoTime() - resetStart) / 1_000_000).coerceAtLeast(1)
                    val singleRtt = minOf(connectRtt, resetRtt).coerceAtLeast(1)

                    val hello = OpenVpnProbePacket.control(
                        session = session,
                        ackId = OpenVpnProbePacket.packetId(reply),
                        remoteSession = OpenVpnProbePacket.serverSession(reply),
                        packetId = 1L,
                        payload = clientHello(),
                    )
                    val framed = frame(hello)
                    if (relay != null) {
                        writeSplitBlocking(out, framed, relay) { !cont.isActive }
                    } else {
                        out.write(framed)
                        out.flush()
                    }

                    val deadline = System.currentTimeMillis() + TLS_MS
                    var got = 0
                    var sawTlsHandshake = false
                    while (cont.isActive && System.currentTimeMillis() < deadline) {
                        s.soTimeout = (deadline - System.currentTimeMillis()).toInt().coerceIn(1, TLS_MS)
                        val pkt = try {
                            readFrame(input)
                        } catch (_: Exception) {
                            break
                        }
                        val tls = OpenVpnProbePacket.controlPayload(pkt) ?: continue
                        if (isTlsAlert(tls)) {
                            if (cont.isActive) cont.resume(Handshake(singleRtt, tls = false, tcpConnected = true))
                            return@thread
                        }
                        if (!sawTlsHandshake && isTlsHandshakeStart(tls)) {
                            sawTlsHandshake = true
                        }
                        got += tls.size
                        if (sawTlsHandshake && got >= FLIGHT_BYTES) {
                            if (cont.isActive) cont.resume(Handshake(singleRtt, tls = true, tcpConnected = true))
                            return@thread
                        }
                    }
                    if (cont.isActive) cont.resume(Handshake(singleRtt, tls = false, tcpConnected = true))
                }
            } catch (_: Exception) {
                if (cont.isActive) cont.resume(Handshake(null, false, tcpConnected = tcpConnected))
            }
        }
    }

    private suspend fun handshakeUdp(
        address: InetAddress,
        port: Int,
        physicalNetwork: Network?,
    ): Handshake = suspendCancellableCoroutine { cont ->
        val socket = DatagramSocket()
        OpenVpnRuntime.protect(socket)
        runCatching { physicalNetwork?.bindSocket(socket) }.onFailure { err ->
            ConnectionLogStore.append("Probe", "UDP bindSocket failed: ${err.message}")
        }
        cont.invokeOnCancellation { runCatching { socket.close() } }

        thread(name = "qobear-probe-udp", isDaemon = true) {
            try {
                socket.use { s ->
                    s.connect(address, port)
                    val session = ByteArray(8).also { SecureRandom().nextBytes(it) }
                    val start = System.nanoTime()
                    val request = OpenVpnProbePacket.request(session)
                    s.send(DatagramPacket(request, request.size))

                    val deadline = System.nanoTime() + REPLY_MS * 1_000_000L
                    var reply: ByteArray? = null
                    while (cont.isActive && reply == null && System.nanoTime() < deadline) {
                        s.soTimeout = ((deadline - System.nanoTime()) / 1_000_000).toInt().coerceIn(1, REPLY_MS)
                        val packet = DatagramPacket(ByteArray(2048), 2048)
                        try {
                            s.receive(packet)
                        } catch (_: Exception) {
                            break
                        }
                        val data = packet.data.copyOf(packet.length)
                        if (OpenVpnProbePacket.accepts(data, session)) reply = data
                    }
                    val r = reply ?: run {
                        if (cont.isActive) cont.resume(Handshake(null, false))
                        return@thread
                    }
                    val rtt = ((System.nanoTime() - start) / 1_000_000).coerceAtLeast(1)

                    val hello = OpenVpnProbePacket.control(
                        session = session,
                        ackId = OpenVpnProbePacket.packetId(r),
                        remoteSession = OpenVpnProbePacket.serverSession(r),
                        packetId = 1L,
                        payload = clientHello(),
                    )
                    s.send(DatagramPacket(hello, hello.size))

                    val until = System.currentTimeMillis() + TLS_MS
                    var got = 0
                    var sawTlsHandshake = false
                    while (cont.isActive && System.currentTimeMillis() < until) {
                        s.soTimeout = (until - System.currentTimeMillis()).toInt().coerceIn(1, TLS_MS)
                        val packet = DatagramPacket(ByteArray(4096), 4096)
                        try {
                            s.receive(packet)
                        } catch (_: Exception) {
                            break
                        }
                        val tls = OpenVpnProbePacket.controlPayload(packet.data.copyOf(packet.length)) ?: continue
                        if (isTlsAlert(tls)) {
                            if (cont.isActive) cont.resume(Handshake(rtt, false))
                            return@thread
                        }
                        if (!sawTlsHandshake && isTlsHandshakeStart(tls)) {
                            sawTlsHandshake = true
                        }
                        got += tls.size
                        if (sawTlsHandshake && got >= FLIGHT_BYTES) {
                            if (cont.isActive) cont.resume(Handshake(rtt, true))
                            return@thread
                        }
                    }
                    if (cont.isActive) cont.resume(Handshake(rtt, false))
                }
            } catch (_: Exception) {
                if (cont.isActive) cont.resume(Handshake(null, false))
            }
        }
    }

    @Suppress("DEPRECATION")
    private fun activePhysicalNetwork(context: Context): Network? {
        val cm = context.getSystemService(ConnectivityManager::class.java) ?: return null
        return cm.allNetworks.firstOrNull { net ->
            val caps = cm.getNetworkCapabilities(net)
            caps != null &&
                caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
                caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
        }
    }

    private fun frame(packet: ByteArray): ByteArray =
        byteArrayOf((packet.size ushr 8).toByte(), packet.size.toByte()) + packet

    private fun readFrame(input: DataInputStream): ByteArray {
        val length = input.readUnsignedShort()
        check(length in 1..4096)
        return ByteArray(length).also { input.readFully(it) }
    }

    private fun writeSplitBlocking(
        out: OutputStream,
        bytes: ByteArray,
        relay: RelayProfile,
        isCancelled: () -> Boolean,
    ) {
        val rng = SecureRandom()
        val spread = (relay.maxPiece - relay.minPiece + 1).coerceAtLeast(1)
        var at = 0
        var first = true
        while (at < bytes.size && !isCancelled()) {
            val size = if (first) 1 else relay.minPiece + rng.nextInt(spread)
            first = false
            val end = minOf(bytes.size, at + size)
            out.write(bytes, at, end - at)
            out.flush()
            at = end
            if (at < bytes.size && !isCancelled()) {
                val delayMs = relay.pauseMinMs + rng.nextInt(relay.pauseSpreadMs.coerceAtLeast(1))
                if (delayMs > 0) Thread.sleep(delayMs.toLong())
            }
        }
    }

    private fun clampWindow(socket: Socket, bytes: Int) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        runCatching {
            ParcelFileDescriptor.fromSocket(socket).use { pfd ->
                Os.setsockoptInt(pfd.fileDescriptor, 6, 10, bytes)
            }
        }.onFailure { err ->
            ConnectionLogStore.append("Probe", "clampWindow failed: ${err.message}")
        }
    }

    private fun clientHello(): ByteArray {
        val engine = tlsContext.createSSLEngine().apply { useClientMode = true }
        val out = ByteBuffer.allocate(engine.session.packetBufferSize)
        engine.beginHandshake()
        engine.wrap(ByteBuffer.allocate(0), out)
        out.flip()
        return ByteArray(out.remaining()).also { out.get(it) }
    }
}
