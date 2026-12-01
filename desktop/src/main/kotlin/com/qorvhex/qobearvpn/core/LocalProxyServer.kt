package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.model.SplitTunnelMode
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.Inet6Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URI
import java.util.Locale
import java.util.concurrent.Semaphore
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread

/**
 * Local mixed SOCKS5 (RFC 1928) + HTTP/HTTPS CONNECT proxy bound to 127.0.0.1:<port>.
 * Routes upstream TCP/UDP/DNS traffic strictly through the active Wintun tunnel via
 * WindowsTunnelRouter (or direct physical interface for Geo-Bypass / Split-Tunnel exclusions).
 */
class LocalProxyServer(
    val port: Int,
    private val routerProvider: () -> WindowsTunnelRouter?,
    private val adBlockEnabledProvider: () -> Boolean,
    private val bypassMatcherProvider: () -> ((String, Inet4Address?) -> Boolean)? = { null },
    private val splitModeProvider: () -> SplitTunnelMode = { SplitTunnelMode.ALL },
) {
    private val server = ServerSocket().apply {
        reuseAddress = true
        bind(InetSocketAddress(InetAddress.getByName("127.0.0.1"), port), 64)
    }

    val boundPort: Int get() = server.localPort

    @Volatile
    private var closed = false
    private val openSockets = mutableSetOf<Socket>()
    private val openTunnelSockets = mutableSetOf<WindowsTunnelSocket>()
    private val openUdpSockets = mutableSetOf<DatagramSocket>()
    private val openNativeUdpHandles = mutableSetOf<Long>()
    private val permits = Semaphore(MAX_CONCURRENT_CONNS)

    private sealed interface UpstreamSocket {
        val inputStream: InputStream
        val outputStream: OutputStream
        fun shutdownOutput()
        fun close()

        class Tunnel(val s: WindowsTunnelSocket) : UpstreamSocket {
            override val inputStream: InputStream get() = s.inputStream
            override val outputStream: OutputStream get() = s.outputStream
            override fun shutdownOutput() = s.shutdownOutput()
            override fun close() = s.close()
        }

        class Direct(val s: Socket) : UpstreamSocket {
            override val inputStream: InputStream get() = s.getInputStream()
            override val outputStream: OutputStream get() = s.getOutputStream()
            override fun shutdownOutput() {
                runCatching { s.shutdownOutput() }
            }
            override fun close() {
                runCatching { s.close() }
            }
        }
    }

    fun start() {
        thread(name = "qobear-proxy-accept", isDaemon = true) {
            ConnectionLogStore.append(TAG, "SOCKS5/HTTP proxy listening on 127.0.0.1:$boundPort")
            while (!closed) {
                val client = try {
                    server.accept()
                } catch (e: Exception) {
                    if (!closed) {
                        ConnectionLogStore.append(TAG, "Proxy accept stopped: ${e.message}", isError = true)
                    }
                    break
                }
                if (!permits.tryAcquire()) {
                    ConnectionLogStore.append(TAG, "Proxy connection limit reached; rejecting client", isError = true)
                    runCatching { client.close() }
                    continue
                }
                thread(name = "qobear-proxy-conn", isDaemon = true) {
                    try {
                        handleClient(client)
                    } finally {
                        permits.release()
                    }
                }
            }
        }
    }

    private fun register(socket: Socket): Boolean = synchronized(openSockets) {
        if (closed) {
            runCatching { socket.close() }
            false
        } else {
            openSockets += socket
            true
        }
    }

    private fun release(socket: Socket?) {
        if (socket == null) return
        synchronized(openSockets) { openSockets.remove(socket) }
        runCatching { socket.close() }
    }

    private fun registerUpstream(up: UpstreamSocket): Boolean = when (up) {
        is UpstreamSocket.Tunnel -> synchronized(openTunnelSockets) {
            if (closed) {
                runCatching { up.close() }
                false
            } else {
                openTunnelSockets += up.s
                true
            }
        }
        is UpstreamSocket.Direct -> register(up.s)
    }

    private fun releaseUpstream(up: UpstreamSocket?) {
        when (up) {
            is UpstreamSocket.Tunnel -> {
                synchronized(openTunnelSockets) { openTunnelSockets.remove(up.s) }
                runCatching { up.close() }
            }
            is UpstreamSocket.Direct -> release(up.s)
            null -> Unit
        }
    }

    private fun handleClient(client: Socket) {
        if (!register(client)) return
        try {
            client.tcpNoDelay = true
            client.soTimeout = HANDSHAKE_TIMEOUT_MS
            val input = BufferedInputStream(client.getInputStream(), 8192)
            val output = client.getOutputStream()
            input.mark(1)
            val first = input.read()
            if (first < 0) return
            input.reset()

            if (first == 0x05) {
                handleSocks5(client, input, output)
            } else {
                handleHttp(client, input, output)
            }
        } catch (e: Exception) {
            if (!closed) {
                ConnectionLogStore.append(TAG, "Proxy client error: ${e.message ?: "io"}")
            }
        } finally {
            release(client)
        }
    }

    private fun handleSocks5(client: Socket, rawIn: BufferedInputStream, out: OutputStream) {
        val din = DataInputStream(rawIn)
        val ver = din.readUnsignedByte()
        if (ver != 0x05) return
        val nMethods = din.readUnsignedByte()
        val methods = ByteArray(nMethods)
        din.readFully(methods)
        if (!methods.any { it == 0x00.toByte() }) {
            out.write(byteArrayOf(0x05, 0xFF.toByte()))
            out.flush()
            return
        }
        out.write(byteArrayOf(0x05, 0x00))
        out.flush()

        val reqVer = din.readUnsignedByte()
        val cmd = din.readUnsignedByte()
        din.readUnsignedByte() // RSV
        val atyp = din.readUnsignedByte()
        if (reqVer != 0x05) return

        val host = when (atyp) {
            0x01 -> {
                val addr = ByteArray(4)
                din.readFully(addr)
                InetAddress.getByAddress(addr).hostAddress ?: return
            }
            0x03 -> {
                val len = din.readUnsignedByte()
                val domain = ByteArray(len)
                din.readFully(domain)
                String(domain, Charsets.UTF_8)
            }
            0x04 -> {
                val addr = ByteArray(16)
                din.readFully(addr)
                out.write(socks5Reply(0x08))
                out.flush()
                return
            }
            else -> {
                out.write(socks5Reply(0x08))
                out.flush()
                return
            }
        }
        val dstPort = din.readUnsignedShort()

        if (cmd == 0x03) {
            handleSocks5UdpAssociate(client, out)
            return
        }

        if (cmd != 0x01) {
            out.write(socks5Reply(0x07))
            out.flush()
            return
        }

        if (dstPort !in 1..65535 || (adBlockEnabledProvider() && AdBlockFilter.isBlocked(host))) {
            out.write(socks5Reply(0x02))
            out.flush()
            return
        }

        val upstream = try {
            connectUpstream(host, dstPort)
        } catch (e: SecurityException) {
            ConnectionLogStore.append(TAG, "SOCKS5 blocked target $host:$dstPort: ${e.message}", isError = true)
            out.write(socks5Reply(0x02))
            out.flush()
            return
        } catch (e: Exception) {
            ConnectionLogStore.append(TAG, "SOCKS5 upstream $host:$dstPort failed: ${e.message}")
            out.write(socks5Reply(0x05))
            out.flush()
            return
        }
        if (!registerUpstream(upstream)) return

        try {
            client.soTimeout = 0
            out.write(socks5Reply(0x00))
            out.flush()
            relayStreams(rawIn, out, upstream.inputStream, upstream.outputStream, client, upstream)
        } finally {
            releaseUpstream(upstream)
        }
    }

    private fun handleSocks5UdpAssociate(controlSocket: Socket, out: OutputStream) {
        val router = routerProvider() ?: run {
            out.write(socks5Reply(0x05))
            out.flush()
            return
        }
        val localUdp = DatagramSocket(0, InetAddress.getByName("127.0.0.1"))
        synchronized(openUdpSockets) {
            if (closed) {
                runCatching { localUdp.close() }
                return
            }
            openUdpSockets += localUdp
        }

        val nativeUdp = OpenVpnNative.nativeUdpOpen(router.tunIfIndex, router.tunLocalIp?.address)
        if (nativeUdp <= 0L) {
            synchronized(openUdpSockets) { openUdpSockets.remove(localUdp) }
            runCatching { localUdp.close() }
            out.write(socks5Reply(0x05))
            out.flush()
            return
        }
        synchronized(openNativeUdpHandles) { openNativeUdpHandles += nativeUdp }

        val clientEndpoint = AtomicReference<InetSocketAddress?>(null)
        val allowedPeers = hashSetOf<Pair<String, Int>>()
        var forwardPump: Thread? = null
        var replyPump: Thread? = null

        try {
            controlSocket.soTimeout = 0
            val p = localUdp.localPort
            out.write(
                byteArrayOf(
                    0x05, 0x00, 0x00, 0x01,
                    127, 0, 0, 1,
                    (p ushr 8).toByte(), (p and 0xFF).toByte(),
                )
            )
            out.flush()

            replyPump = thread(name = "qobear-socks-udp-down", isDaemon = true) {
                while (!closed && !controlSocket.isClosed && !localUdp.isClosed) {
                    val pkt = OpenVpnNative.nativeUdpRecv(nativeUdp, 2_000) ?: continue
                    if (pkt.size < 6) continue
                    val ep = clientEndpoint.get() ?: continue
                    val srcIp = runCatching { InetAddress.getByAddress(pkt.copyOfRange(0, 4)) }.getOrNull() ?: continue
                    val srcPort = ((pkt[4].toInt() and 0xFF) shl 8) or (pkt[5].toInt() and 0xFF)
                    val peerHost = srcIp.hostAddress ?: continue
                    val allowed = synchronized(allowedPeers) { (peerHost to srcPort) in allowedPeers }
                    if (!allowed) continue
                    val wrapped = wrapSocks5UdpPacket(srcIp, srcPort, pkt, 6, pkt.size - 6)
                    runCatching { localUdp.send(DatagramPacket(wrapped, wrapped.size, ep)) }
                }
            }

            forwardPump = thread(name = "qobear-socks-udp-up", isDaemon = true) {
                val buf = ByteArray(65535)
                while (!closed && !controlSocket.isClosed && !localUdp.isClosed) {
                    try {
                        val pkt = DatagramPacket(buf, buf.size)
                        localUdp.receive(pkt)
                        if (pkt.address?.isLoopbackAddress != true) continue
                        val senderEp = InetSocketAddress(pkt.address, pkt.port)
                        val locked = clientEndpoint.compareAndSet(null, senderEp)
                        if (!locked && clientEndpoint.get() != senderEp) continue

                        val parsed = unwrapSocks5UdpPacket(pkt.data, pkt.length) ?: continue
                        val (dstHost, dstPort, payload) = parsed
                        if (dstPort !in 1..65535) continue
                        if (adBlockEnabledProvider() && AdBlockFilter.isBlocked(dstHost)) continue
                        val activeRouter = routerProvider() ?: break
                        val resolved = resolveSafeIpv4(dstHost, activeRouter) ?: continue
                        val resolvedIp = resolved.hostAddress ?: continue
                        synchronized(allowedPeers) { allowedPeers += (resolvedIp to dstPort) }
                        OpenVpnNative.nativeUdpSend(nativeUdp, resolved.address, dstPort, payload, payload.size)
                    } catch (e: Exception) {
                        if (!closed && !localUdp.isClosed) {
                            ConnectionLogStore.append(TAG, "UDP associate up error: ${e.message}")
                        }
                        break
                    }
                }
            }

            val drain = ByteArray(64)
            while (controlSocket.getInputStream().read(drain) >= 0) {
                if (closed) break
            }
        } finally {
            synchronized(openNativeUdpHandles) { openNativeUdpHandles.remove(nativeUdp) }
            runCatching { OpenVpnNative.nativeUdpClose(nativeUdp) }
            synchronized(openUdpSockets) { openUdpSockets.remove(localUdp) }
            runCatching { localUdp.close() }
            runCatching { forwardPump?.join(1_000) }
            runCatching { replyPump?.join(1_000) }
        }
    }

    private fun handleHttp(client: Socket, rawIn: BufferedInputStream, out: OutputStream) {
        val headerText = readHttpHeaders(rawIn) ?: return
        val lines = headerText.split("\r\n")
        if (lines.any { '\r' in it || '\n' in it }) {
            out.write("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n".toByteArray())
            out.flush()
            return
        }
        val requestLine = lines.firstOrNull()?.trim().orEmpty()
        val parts = requestLine.split(' ')
        if (parts.size != 3) {
            out.write("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n".toByteArray())
            out.flush()
            return
        }
        val method = parts[0].uppercase(Locale.ROOT)
        val target = parts[1]
        val version = parts[2]
        if (!version.startsWith("HTTP/1.", ignoreCase = true)) {
            out.write("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n".toByteArray())
            out.flush()
            return
        }

        val headers = lines.drop(1).filter { it.isNotBlank() }
        val hostHeader = headers.firstOrNull { it.startsWith("Host:", ignoreCase = true) }
            ?.substringAfter(':')?.trim()

        if (method == "CONNECT") {
            val authority = parseConnectAuthority(target) ?: run {
                out.write("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n".toByteArray())
                out.flush()
                return
            }
            if (adBlockEnabledProvider() && AdBlockFilter.isBlocked(authority.first)) {
                out.write("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n".toByteArray())
                out.flush()
                return
            }
            val upstream = try {
                connectUpstream(authority.first, authority.second)
            } catch (e: SecurityException) {
                ConnectionLogStore.append(TAG, "HTTP CONNECT blocked ${authority.first}:${authority.second}", isError = true)
                out.write("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n".toByteArray())
                out.flush()
                return
            } catch (e: Exception) {
                ConnectionLogStore.append(TAG, "HTTP CONNECT ${authority.first}:${authority.second} failed: ${e.message}")
                out.write("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n".toByteArray())
                out.flush()
                return
            }
            if (!registerUpstream(upstream)) return
            try {
                client.soTimeout = 0
                out.write("HTTP/1.1 200 Connection Established\r\n\r\n".toByteArray())
                out.flush()
                relayStreams(rawIn, out, upstream.inputStream, upstream.outputStream, client, upstream)
            } finally {
                releaseUpstream(upstream)
            }
        } else {
            val parsed = parseHttpProxyTarget(target, hostHeader) ?: run {
                out.write("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n".toByteArray())
                out.flush()
                return
            }
            if (adBlockEnabledProvider() && AdBlockFilter.isBlocked(parsed.host)) {
                out.write("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n".toByteArray())
                out.flush()
                return
            }
            val isChunked = headers.any {
                it.startsWith("Transfer-Encoding:", ignoreCase = true) &&
                    it.contains("chunked", ignoreCase = true)
            }
            if (isChunked) {
                out.write("HTTP/1.1 501 Not Implemented\r\nConnection: close\r\n\r\n".toByteArray())
                out.flush()
                return
            }
            val contentLength = headers
                .firstOrNull { it.startsWith("Content-Length:", ignoreCase = true) }
                ?.substringAfter(':')
                ?.trim()
                ?.toLongOrNull()
                ?.coerceAtLeast(0L)
                ?: 0L

            val upstream = try {
                connectUpstream(parsed.host, parsed.port)
            } catch (e: SecurityException) {
                ConnectionLogStore.append(TAG, "HTTP blocked ${parsed.host}:${parsed.port}", isError = true)
                out.write("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n".toByteArray())
                out.flush()
                return
            } catch (e: Exception) {
                ConnectionLogStore.append(TAG, "HTTP upstream ${parsed.host}:${parsed.port} failed: ${e.message}")
                out.write("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n".toByteArray())
                out.flush()
                return
            }
            if (!registerUpstream(upstream)) return
            try {
                client.soTimeout = 0
                val upOut = upstream.outputStream
                val rebuilt = buildString {
                    append(method).append(' ').append(parsed.pathAndQuery).append(' ').append(version).append("\r\n")
                    for (h in headers) {
                        val lower = h.lowercase(Locale.ROOT)
                        if (lower.startsWith("proxy-connection:") ||
                            lower.startsWith("proxy-authorization:") ||
                            lower.startsWith("connection:")
                        ) {
                            continue
                        }
                        append(h).append("\r\n")
                    }
                    append("Connection: close\r\n\r\n")
                }
                upOut.write(rebuilt.toByteArray(Charsets.ISO_8859_1))
                if (contentLength > 0L) {
                    pumpBounded(rawIn, upOut, contentLength)
                }
                upOut.flush()
                upstream.shutdownOutput()
                pump(upstream.inputStream, out)
            } finally {
                releaseUpstream(upstream)
            }
        }
    }

    private fun readHttpHeaders(input: InputStream): String? {
        val buf = ByteArrayOutputStream()
        var state = 0
        while (buf.size() < MAX_HTTP_HEADER_BYTES) {
            val b = input.read()
            if (b < 0) return null
            buf.write(b)
            state = when {
                state == 0 && b == '\r'.code -> 1
                state == 1 && b == '\n'.code -> 2
                state == 2 && b == '\r'.code -> 3
                state == 3 && b == '\n'.code -> return buf.toString(Charsets.ISO_8859_1.name())
                b == '\r'.code -> 1
                else -> 0
            }
        }
        return null
    }

    private fun connectUpstream(host: String, dstPort: Int): UpstreamSocket {
        if (dstPort !in 1..65535) throw IOException("Invalid port $dstPort")
        val router = routerProvider() ?: throw IOException("Proxy tunnel not established")
        val clean = host.trim().trim('[', ']')
        val matcher = bypassMatcherProvider()
        val splitMode = splitModeProvider()

        // Check domain-level bypass before tunnel DNS resolution when bypassing
        if (splitMode == SplitTunnelMode.EXCLUDE && matcher != null && matcher(clean, null)) {
            val directAddr = InetAddress.getAllByName(clean).filterIsInstance<Inet4Address>().firstOrNull()
                ?: throw IOException("Direct DNS resolution failed for $clean")
            if (isBlockedTargetAddress(directAddr)) throw SecurityException("Blocked local/reserved destination: $clean")
            val direct = Socket().apply {
                tcpNoDelay = true
                connect(InetSocketAddress(directAddr, dstPort), UPSTREAM_CONNECT_MS)
            }
            return UpstreamSocket.Direct(direct)
        }

        if (splitMode == SplitTunnelMode.INCLUDE && matcher != null && !matcher(clean, null)) {
            // Try direct if not in allow-list (after verifying resolved IP too if needed)
            val directAddr = runCatching {
                InetAddress.getAllByName(clean).filterIsInstance<Inet4Address>().firstOrNull()
            }.getOrNull()
            if (directAddr != null && !matcher(clean, directAddr)) {
                if (isBlockedTargetAddress(directAddr)) throw SecurityException("Blocked local/reserved destination: $clean")
                val direct = Socket().apply {
                    tcpNoDelay = true
                    connect(InetSocketAddress(directAddr, dstPort), UPSTREAM_CONNECT_MS)
                }
                return UpstreamSocket.Direct(direct)
            }
        }

        val address = resolveSafeIpv4(clean, router) ?: throw IOException("DNS resolution failed for $clean")
        if (matcher != null) {
            val matched = matcher(clean, address)
            val shouldBypass = (splitMode == SplitTunnelMode.EXCLUDE && matched) ||
                (splitMode == SplitTunnelMode.INCLUDE && !matched)
            if (shouldBypass) {
                val direct = Socket().apply {
                    tcpNoDelay = true
                    connect(InetSocketAddress(address, dstPort), UPSTREAM_CONNECT_MS)
                }
                return UpstreamSocket.Direct(direct)
            }
        }

        return UpstreamSocket.Tunnel(router.openTcp(address, dstPort, UPSTREAM_CONNECT_MS))
    }

    private fun resolveSafeIpv4(host: String, router: WindowsTunnelRouter): Inet4Address? {
        val clean = host.trim().trim('[', ']')
        if (clean.isEmpty()) return null
        val resolved = router.resolveIpv4(clean) ?: return null
        if (isBlockedTargetAddress(resolved)) {
            throw SecurityException("Blocked local/reserved destination: $clean")
        }
        return resolved
    }

    private fun relayStreams(
        clientIn: InputStream,
        clientOut: OutputStream,
        upIn: InputStream,
        upOut: OutputStream,
        clientSock: Socket,
        upSock: UpstreamSocket,
    ) {
        val downThread = thread(name = "qobear-proxy-down", isDaemon = true) {
            try {
                pump(upIn, clientOut)
            } catch (e: Exception) {
                if (!closed) ConnectionLogStore.append(TAG, "Proxy down pump ended: ${e.message}")
            } finally {
                runCatching { clientSock.shutdownOutput() }
            }
        }
        try {
            pump(clientIn, upOut)
        } catch (e: Exception) {
            if (!closed) ConnectionLogStore.append(TAG, "Proxy up pump ended: ${e.message}")
        } finally {
            upSock.shutdownOutput()
        }
        runCatching { downThread.join() }
    }

    private fun pump(input: InputStream, output: OutputStream) {
        val buf = ByteArray(16 * 1024)
        while (!closed) {
            val n = input.read(buf)
            if (n < 0) return
            output.write(buf, 0, n)
            output.flush()
        }
    }

    private fun pumpBounded(input: InputStream, output: OutputStream, remainingBytes: Long) {
        var left = remainingBytes
        val buf = ByteArray(16 * 1024)
        while (!closed && left > 0L) {
            val toRead = minOf(buf.size.toLong(), left).toInt()
            val n = input.read(buf, 0, toRead)
            if (n < 0) return
            output.write(buf, 0, n)
            left -= n
        }
    }

    private fun socks5Reply(rep: Int): ByteArray =
        byteArrayOf(0x05, rep.toByte(), 0x00, 0x01, 0, 0, 0, 0, 0, 0)

    private fun unwrapSocks5UdpPacket(data: ByteArray, length: Int): Triple<String, Int, ByteArray>? {
        if (length < 10) return null
        if (data[2] != 0.toByte()) return null
        val atyp = data[3].toInt() and 0xFF
        var offset = 4
        val host = when (atyp) {
            0x01 -> {
                if (length < offset + 4 + 2) return null
                val addr = data.copyOfRange(offset, offset + 4)
                offset += 4
                InetAddress.getByAddress(addr).hostAddress ?: return null
            }
            0x03 -> {
                if (length < offset + 1) return null
                val dlen = data[offset].toInt() and 0xFF
                offset += 1
                if (length < offset + dlen + 2) return null
                val s = String(data, offset, dlen, Charsets.UTF_8)
                offset += dlen
                s
            }
            0x04 -> {
                if (length < offset + 16 + 2) return null
                val addr = data.copyOfRange(offset, offset + 16)
                offset += 16
                InetAddress.getByAddress(addr).hostAddress ?: return null
            }
            else -> return null
        }
        val dstPort = ((data[offset].toInt() and 0xFF) shl 8) or (data[offset + 1].toInt() and 0xFF)
        offset += 2
        if (dstPort !in 1..65535) return null
        return Triple(host, dstPort, data.copyOfRange(offset, length))
    }

    private fun wrapSocks5UdpPacket(addr: InetAddress, port: Int, data: ByteArray, offset: Int, length: Int): ByteArray {
        val rawAddr = addr.address
        val atyp = if (addr is Inet6Address) 0x04.toByte() else 0x01.toByte()
        val header = ByteArray(4 + rawAddr.size + 2)
        header[3] = atyp
        System.arraycopy(rawAddr, 0, header, 4, rawAddr.size)
        header[4 + rawAddr.size] = (port ushr 8).toByte()
        header[5 + rawAddr.size] = (port and 0xFF).toByte()
        return header + data.copyOfRange(offset, offset + length)
    }

    fun close() {
        closed = true
        runCatching { server.close() }
        synchronized(openSockets) {
            openSockets.forEach { runCatching { it.close() } }
            openSockets.clear()
        }
        synchronized(openTunnelSockets) {
            openTunnelSockets.forEach { runCatching { it.close() } }
            openTunnelSockets.clear()
        }
        synchronized(openUdpSockets) {
            openUdpSockets.forEach { runCatching { it.close() } }
            openUdpSockets.clear()
        }
        synchronized(openNativeUdpHandles) {
            openNativeUdpHandles.forEach { h -> runCatching { OpenVpnNative.nativeUdpClose(h) } }
            openNativeUdpHandles.clear()
        }
    }

    data class HttpProxyTarget(val host: String, val port: Int, val pathAndQuery: String)

    companion object {
        private const val TAG = "LocalProxy"
        private const val MAX_CONCURRENT_CONNS = 64
        private const val HANDSHAKE_TIMEOUT_MS = 10_000
        private const val UPSTREAM_CONNECT_MS = 10_000
        private const val MAX_HTTP_HEADER_BYTES = 32 * 1024

        internal fun isBlockedTargetAddress(addr: InetAddress): Boolean =
            addr.isLoopbackAddress ||
                addr.isAnyLocalAddress ||
                addr.isLinkLocalAddress ||
                addr.isMulticastAddress

        fun parseConnectAuthority(authority: String): Pair<String, Int>? {
            val trimmed = authority.trim()
            if (trimmed.isEmpty() || '\r' in trimmed || '\n' in trimmed) return null
            if (trimmed.startsWith('[')) {
                val closeBracket = trimmed.indexOf(']')
                if (closeBracket <= 1) return null
                val host = trimmed.substring(1, closeBracket)
                val portPart = trimmed.substring(closeBracket + 1)
                val port = when {
                    portPart.isEmpty() -> 443
                    portPart.startsWith(':') -> portPart.drop(1).toIntOrNull()
                    else -> null
                }
                return if (port != null && port in 1..65535) host to port else null
            }
            val colon = trimmed.lastIndexOf(':')
            return if (colon > 0 && colon < trimmed.length - 1) {
                val host = trimmed.substring(0, colon)
                val port = trimmed.substring(colon + 1).toIntOrNull() ?: return null
                if (port in 1..65535) host to port else null
            } else if (colon < 0) {
                trimmed to 443
            } else {
                null
            }
        }

        fun parseHttpProxyTarget(target: String, hostHeader: String?): HttpProxyTarget? {
            val trimmed = target.trim()
            if (trimmed.isEmpty() || '\r' in trimmed || '\n' in trimmed) return null
            if (trimmed.startsWith("http://", ignoreCase = true) ||
                trimmed.startsWith("https://", ignoreCase = true)
            ) {
                val uri = runCatching { URI(trimmed) }.getOrNull() ?: return null
                val host = uri.host?.takeIf { it.isNotBlank() } ?: return null
                val port = when {
                    uri.port in 1..65535 -> uri.port
                    trimmed.startsWith("https://", ignoreCase = true) -> 443
                    else -> 80
                }
                val path = uri.rawPath.orEmpty().ifEmpty { "/" }
                val pq = if (!uri.rawQuery.isNullOrEmpty()) "$path?${uri.rawQuery}" else path
                return HttpProxyTarget(host, port, pq)
            }
            val hdr = hostHeader?.trim()?.takeIf { it.isNotEmpty() && '\r' !in it && '\n' !in it } ?: return null
            val auth = when {
                hdr.startsWith('[') -> parseConnectAuthority(hdr)?.let {
                    if (hdr.substringAfter(']').isEmpty()) it.first to 80 else it
                }
                hdr.count { it == ':' } == 1 -> parseConnectAuthority(hdr)
                hdr.count { it == ':' } > 1 -> hdr to 80
                else -> hdr to 80
            } ?: return null
            val path = if (trimmed.startsWith('/')) trimmed else "/$trimmed"
            return HttpProxyTarget(auth.first, auth.second, path)
        }
    }
}
