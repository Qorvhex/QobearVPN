package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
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
 * Routes all upstream TCP/UDP/DNS traffic strictly through TunPacketStack without turning on Android VPN.
 */
class LocalProxyServer(
    val port: Int,
    private val stackProvider: () -> TunPacketStack?,
    private val adBlockEnabledProvider: () -> Boolean,
) {
    private val server = ServerSocket().apply {
        reuseAddress = true
        bind(InetSocketAddress(InetAddress.getByName("127.0.0.1"), port), 64)
    }

    val boundPort: Int get() = server.localPort

    @Volatile
    private var closed = false
    private val openSockets = mutableSetOf<Socket>()
    private val openVirtualSockets = mutableSetOf<TunPacketStack.TcpVirtualSocket>()
    private val openUdpSockets = mutableSetOf<DatagramSocket>()
    private val permits = Semaphore(MAX_CONCURRENT_CONNS)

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

    private fun registerVirtual(socket: TunPacketStack.TcpVirtualSocket): Boolean = synchronized(openVirtualSockets) {
        if (closed) {
            runCatching { socket.forceClose() }
            false
        } else {
            openVirtualSockets += socket
            true
        }
    }

    private fun releaseVirtual(socket: TunPacketStack.TcpVirtualSocket?) {
        if (socket == null) return
        synchronized(openVirtualSockets) { openVirtualSockets.remove(socket) }
        runCatching { socket.close() }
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
            connectVirtualUpstream(host, dstPort)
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
        if (!registerVirtual(upstream)) return

        try {
            client.soTimeout = 0
            out.write(socks5Reply(0x00))
            out.flush()
            relayVirtualStreams(rawIn, out, upstream.inputStream, upstream.outputStream, client, upstream)
        } finally {
            releaseVirtual(upstream)
        }
    }

    private fun handleSocks5UdpAssociate(controlSocket: Socket, out: OutputStream) {
        val stack = stackProvider() ?: run {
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

        val clientEndpoint = AtomicReference<InetSocketAddress?>(null)
        val allowedPeers = hashSetOf<Pair<String, Int>>()
        val virtualUdp = stack.openUdpChannel { srcIp, srcPort, payload ->
            val ep = clientEndpoint.get() ?: return@openUdpChannel
            val peerHost = srcIp.hostAddress ?: return@openUdpChannel
            val allowed = synchronized(allowedPeers) { (peerHost to srcPort) in allowedPeers }
            if (!allowed) return@openUdpChannel
            val wrapped = wrapSocks5UdpPacket(srcIp, srcPort, payload, payload.size)
            runCatching { localUdp.send(DatagramPacket(wrapped, wrapped.size, ep)) }
                .onFailure { err ->
                    if (!closed && !localUdp.isClosed) {
                        ConnectionLogStore.append(TAG, "SOCKS5 UDP reply send failed: ${err.message}")
                    }
                }
        }
        var forwardPump: Thread? = null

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
                        val activeStack = stackProvider() ?: break
                        val resolved = resolveSafeIpv4(dstHost, activeStack) ?: continue
                        val resolvedIp = resolved.hostAddress ?: continue
                        synchronized(allowedPeers) { allowedPeers += (resolvedIp to dstPort) }
                        virtualUdp.send(resolved, dstPort, payload)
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
            virtualUdp.close()
            synchronized(openUdpSockets) { openUdpSockets.remove(localUdp) }
            runCatching { localUdp.close() }
            runCatching { forwardPump?.join(1_000) }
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
                connectVirtualUpstream(authority.first, authority.second)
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
            if (!registerVirtual(upstream)) return
            try {
                client.soTimeout = 0
                out.write("HTTP/1.1 200 Connection Established\r\n\r\n".toByteArray())
                out.flush()
                relayVirtualStreams(rawIn, out, upstream.inputStream, upstream.outputStream, client, upstream)
            } finally {
                releaseVirtual(upstream)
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
                connectVirtualUpstream(parsed.host, parsed.port)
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
            if (!registerVirtual(upstream)) return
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
                releaseVirtual(upstream)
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

    private fun connectVirtualUpstream(host: String, dstPort: Int): TunPacketStack.TcpVirtualSocket {
        if (dstPort !in 1..65535) throw IOException("Invalid port $dstPort")
        val stack = stackProvider() ?: throw IOException("Proxy tunnel not established")
        val address = resolveSafeIpv4(host, stack)
            ?: throw IOException("DNS resolution failed for $host")
        return stack.openTcp(address, dstPort, UPSTREAM_CONNECT_MS)
    }

    private fun resolveSafeIpv4(host: String, stack: TunPacketStack): Inet4Address? {
        val clean = host.trim().trim('[', ']')
        if (clean.isEmpty()) return null
        val resolved = stack.resolveIpv4(clean) ?: return null
        if (isBlockedTargetAddress(resolved)) {
            throw SecurityException("Blocked local/reserved destination: $clean")
        }
        return resolved
    }

    private fun relayVirtualStreams(
        clientIn: InputStream,
        clientOut: OutputStream,
        upIn: InputStream,
        upOut: OutputStream,
        clientSock: Socket,
        upSock: TunPacketStack.TcpVirtualSocket,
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
            runCatching { upSock.shutdownOutput() }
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

    private fun wrapSocks5UdpPacket(addr: InetAddress, port: Int, data: ByteArray, length: Int): ByteArray {
        val rawAddr = addr.address
        val atyp = if (addr is Inet6Address) 0x04.toByte() else 0x01.toByte()
        val header = ByteArray(4 + rawAddr.size + 2)
        header[3] = atyp
        System.arraycopy(rawAddr, 0, header, 4, rawAddr.size)
        header[4 + rawAddr.size] = (port ushr 8).toByte()
        header[5 + rawAddr.size] = (port and 0xFF).toByte()
        return header + data.copyOf(length)
    }

    fun close() {
        closed = true
        runCatching { server.close() }
        synchronized(openSockets) {
            openSockets.forEach { runCatching { it.close() } }
            openSockets.clear()
        }
        synchronized(openVirtualSockets) {
            openVirtualSockets.forEach { runCatching { it.forceClose() } }
            openVirtualSockets.clear()
        }
        synchronized(openUdpSockets) {
            openUdpSockets.forEach { runCatching { it.close() } }
            openUdpSockets.clear()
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
