package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.model.RelayProfile
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.security.SecureRandom
import java.util.concurrent.Semaphore
import kotlin.concurrent.thread

/**
 * Local loopback TCP relay that disrupts DPI record-boundary matching on OpenVPN-over-TCP.
 */
class SplitBypassRelay(
    private val endpoints: List<Pair<String, Int>>,
    private val profile: RelayProfile,
    private val physIfIndexProvider: () -> Int = { 0 },
) {
    init {
        require(endpoints.isNotEmpty())
    }

    private val indexLock = Any()
    private var nextIndex = 0
    private val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1"))
    val localPort: Int get() = server.localPort

    @Volatile
    private var closed = false
    private val openSockets = mutableSetOf<Socket>()
    private val openTunnelSockets = mutableSetOf<WindowsTunnelSocket>()
    private val clientPermits = Semaphore(MAX_CONCURRENT_CLIENTS)

    private sealed interface UpstreamConn {
        val inputStream: InputStream
        val outputStream: OutputStream
        fun shutdownOutput()
        fun close()

        class Standard(val s: Socket) : UpstreamConn {
            override val inputStream: InputStream get() = s.getInputStream()
            override val outputStream: OutputStream get() = s.getOutputStream()
            override fun shutdownOutput() {
                runCatching { s.shutdownOutput() }
            }
            override fun close() {
                runCatching { s.close() }
            }
        }

        class NativePhys(val s: WindowsTunnelSocket) : UpstreamConn {
            override val inputStream: InputStream get() = s.inputStream
            override val outputStream: OutputStream get() = s.outputStream
            override fun shutdownOutput() = s.shutdownOutput()
            override fun close() = s.close()
        }
    }

    fun start() {
        thread(name = "qobear-relay-accept", isDaemon = true) {
            while (!closed) {
                val client = try {
                    server.accept()
                } catch (e: Exception) {
                    if (!closed) {
                        ConnectionLogStore.append(TAG, "Relay accept halted: ${e.message}", isError = true)
                    }
                    break
                }
                if (!clientPermits.tryAcquire()) {
                    runCatching { client.close() }
                    continue
                }
                thread(name = "qobear-relay-conn", isDaemon = true) {
                    try {
                        serve(client)
                    } finally {
                        clientPermits.release()
                    }
                }
            }
        }
    }

    private fun registerSocket(socket: Socket): Boolean = synchronized(openSockets) {
        if (closed) {
            runCatching { socket.close() }
            false
        } else {
            openSockets += socket
            true
        }
    }

    private fun releaseSocket(socket: Socket?) {
        if (socket == null) return
        synchronized(openSockets) { openSockets.remove(socket) }
        runCatching { socket.close() }
    }

    private fun registerUpstream(conn: UpstreamConn): Boolean = when (conn) {
        is UpstreamConn.Standard -> registerSocket(conn.s)
        is UpstreamConn.NativePhys -> synchronized(openTunnelSockets) {
            if (closed) {
                runCatching { conn.close() }
                false
            } else {
                openTunnelSockets += conn.s
                true
            }
        }
    }

    private fun releaseUpstream(conn: UpstreamConn?) {
        when (conn) {
            is UpstreamConn.Standard -> releaseSocket(conn.s)
            is UpstreamConn.NativePhys -> {
                synchronized(openTunnelSockets) { openTunnelSockets.remove(conn.s) }
                runCatching { conn.close() }
            }
            null -> Unit
        }
    }

    private fun serve(client: Socket) {
        if (!registerSocket(client)) return
        var upstream: UpstreamConn? = null
        try {
            client.tcpNoDelay = true
            val (host, upPort, up) = connectUpstream()
            upstream = up
            ConnectionLogStore.append(TAG, "Relay connected -> $host:$upPort")

            val trace = Trace()
            val downThread = thread(name = "qobear-relay-down", isDaemon = true) {
                try {
                    pump(up.inputStream, client.getOutputStream(), trace)
                    if (trace.downBytes < HANDSHAKE_BYTES) skipHost(host)
                } catch (e: Exception) {
                    if (!closed) ConnectionLogStore.append(TAG, "Relay down error: ${e.message}")
                    runCatching { client.close() }
                    runCatching { up.close() }
                } finally {
                    runCatching { client.shutdownOutput() }
                }
            }

            forwardSplit(client.getInputStream(), up.outputStream, trace)
            if (trace.downBytes < HANDSHAKE_BYTES) skipHost(host)
            up.shutdownOutput()
            runCatching { downThread.join(1_000) }
        } catch (e: Exception) {
            if (!closed) {
                ConnectionLogStore.append(TAG, "Relay error: ${e.message ?: "connect failed"}", isError = true)
            }
        } finally {
            releaseUpstream(upstream)
            releaseSocket(client)
        }
    }

    private fun connectUpstream(): Triple<String, Int, UpstreamConn> {
        var lastError: Exception? = null
        val start = synchronized(indexLock) { nextIndex }
        val physIf = physIfIndexProvider()
        for (i in endpoints.indices) {
            if (closed) break
            val idx = (start + i) % endpoints.size
            val (host, epPort) = endpoints[idx]
            val timeout = if (endpoints.size > 1) FAILOVER_CONNECT_MS else CONNECT_MS
            try {
                val resolved = InetAddress.getByName(host) as? Inet4Address
                val conn: UpstreamConn = if (physIf > 0 && resolved != null && OpenVpnNative.available()) {
                    UpstreamConn.NativePhys(
                        WindowsTunnelSocket.connect(resolved, epPort, physIf, null, timeout)
                    )
                } else {
                    val socket = Socket()
                    socket.tcpNoDelay = true
                    runCatching { socket.receiveBufferSize = profile.clampWindow.coerceAtLeast(512) }
                    socket.connect(InetSocketAddress(InetAddress.getByName(host), epPort), timeout)
                    UpstreamConn.Standard(socket)
                }
                if (!registerUpstream(conn)) throw IOException("Relay closed")
                synchronized(indexLock) { nextIndex = idx }
                return Triple(host, epPort, conn)
            } catch (e: IOException) {
                lastError = e
            }
        }
        throw lastError ?: IOException("Relay upstream unavailable")
    }

    private fun skipHost(host: String) {
        synchronized(indexLock) {
            if (endpoints.size > 1 && endpoints[nextIndex].first == host) {
                nextIndex = (nextIndex + 1) % endpoints.size
                val nextEp = endpoints[nextIndex]
                ConnectionLogStore.append(TAG, "No handshake reply from $host, rotating to ${nextEp.first}:${nextEp.second}")
            }
        }
    }

    private fun forwardSplit(input: InputStream, output: OutputStream, trace: Trace) {
        val rng = SecureRandom()
        val buf = ByteArray(16 * 1024)
        var budget = profile.splitBytes
        var first = true
        var resetRemaining = -1
        var firstLenByte: Int? = null

        while (true) {
            val n = input.read(buf)
            if (n < 0) return
            trace.upBytes += n
            var offset = 0

            if (resetRemaining != 0) {
                if (resetRemaining < 0) {
                    if (firstLenByte == null) {
                        if (n == 1) {
                            firstLenByte = buf[0].toInt() and 0xFF
                            output.write(buf, 0, 1)
                            output.flush()
                            continue
                        }
                        val len = ((buf[0].toInt() and 0xFF) shl 8) or (buf[1].toInt() and 0xFF)
                        resetRemaining = 2 + len
                    } else {
                        val len = (firstLenByte shl 8) or (buf[0].toInt() and 0xFF)
                        firstLenByte = null
                        resetRemaining = 1 + len
                    }
                }
                val whole = minOf(resetRemaining, n)
                output.write(buf, 0, whole)
                output.flush()
                resetRemaining -= whole
                offset = whole
                if (offset >= n) continue
            }

            if (budget <= 0) {
                output.write(buf, offset, n - offset)
                output.flush()
                continue
            }

            val spread = (profile.maxPiece - profile.minPiece + 1).coerceAtLeast(1)
            while (offset < n) {
                val pieceSize = if (first) 1 else profile.minPiece + rng.nextInt(spread)
                first = false
                val end = minOf(n, offset + pieceSize)
                output.write(buf, offset, end - offset)
                output.flush()
                budget -= (end - offset)
                offset = end
                if (budget <= 0) {
                    if (offset < n) {
                        output.write(buf, offset, n - offset)
                        output.flush()
                    }
                    break
                }
                if (offset < n) {
                    val delay = profile.pauseMinMs + rng.nextInt(profile.pauseSpreadMs.coerceAtLeast(1))
                    if (delay > 0) Thread.sleep(delay.toLong())
                }
            }
        }
    }

    private fun pump(input: InputStream, output: OutputStream, trace: Trace) {
        val buf = ByteArray(32 * 1024)
        while (true) {
            val n = input.read(buf)
            if (n < 0) return
            trace.downBytes += n
            output.write(buf, 0, n)
            output.flush()
        }
    }

    private class Trace {
        @Volatile var upBytes = 0L
        @Volatile var downBytes = 0L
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
    }

    companion object {
        private const val TAG = "SplitRelay"
        private const val MAX_CONCURRENT_CLIENTS = 4
        private const val CONNECT_MS = 8_000
        private const val FAILOVER_CONNECT_MS = 4_000
        private const val HANDSHAKE_BYTES = 2048L
    }
}
