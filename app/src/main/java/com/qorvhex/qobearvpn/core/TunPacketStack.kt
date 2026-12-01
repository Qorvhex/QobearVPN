package com.qorvhex.qobearvpn.core

import android.os.ParcelFileDescriptor
import android.system.ErrnoException
import android.system.Os
import android.system.OsConstants
import com.qorvhex.qobearvpn.data.ConnectionLogStore
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.Inet4Address
import java.net.InetAddress
import java.security.SecureRandom
import java.util.Collections
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.thread
import kotlin.concurrent.withLock

/**
 * Self-contained user-space IPv4 + UDP + TCP stack backed by a Unix socketpair fd.
 * Allows Proxy-Only mode to tunnel SOCKS5/HTTP traffic through OpenVPN 3 without
 * creating an Android VpnService TUN interface or turning on system VPN.
 */
class TunPacketStack(
    private val tunFd: ParcelFileDescriptor,
    localIpStr: String,
    mtu: Int,
    private val dnsServers: List<String>,
) {
    private val input = FileInputStream(tunFd.fileDescriptor)
    private val output = FileOutputStream(tunFd.fileDescriptor)
    private val writeLock = Any()

    val localIpInt: Int = ipv4BytesToInt(InetAddress.getByName(localIpStr).address)
    private val mss: Int = (mtu - 40).coerceIn(536, 1380)
    private val ipIdSeq = AtomicInteger(1)
    private val nextEphemeralPort = AtomicInteger(32768 + SecureRandom().nextInt(16000))
    private val dnsTxSeq = AtomicInteger(1 + SecureRandom().nextInt(30000))

    @Volatile
    private var closed = false

    internal data class TcpKey(val localPort: Int, val remoteIp: Int, val remotePort: Int)

    private val tcpSockets = ConcurrentHashMap<TcpKey, TcpVirtualSocket>()
    private val udpListeners = ConcurrentHashMap<Int, (Int, Int, ByteArray) -> Unit>()
    private val reservedPorts: MutableSet<Int> = Collections.newSetFromMap(ConcurrentHashMap())
    private val pendingDns = ConcurrentHashMap<Int, CompletableFuture<Inet4Address?>>()
    private val dnsCache = ConcurrentHashMap<String, Pair<Inet4Address, Long>>()

    fun start() {
        thread(name = "qobear-stack-rx", isDaemon = true) {
            val buf = ByteArray(maxOf(4096, mss + 128))
            while (!closed) {
                val n = try {
                    input.read(buf)
                } catch (e: Exception) {
                    if (!closed) ConnectionLogStore.append(TAG, "Stack RX stopped: ${e.message}")
                    break
                }
                if (n <= 0) {
                    if (n < 0) break
                    continue
                }
                handleIncomingPacket(buf, n)
            }
            close()
        }

        thread(name = "qobear-stack-timer", isDaemon = true) {
            while (!closed) {
                try {
                    Thread.sleep(TIMER_TICK_MS)
                } catch (_: InterruptedException) {
                    break
                }
                val now = System.currentTimeMillis()
                val iterator = tcpSockets.entries.iterator()
                while (iterator.hasNext()) {
                    val entry = iterator.next()
                    val sock = entry.value
                    sock.onTimerTick(now)
                    if (sock.isRemovable(now)) {
                        iterator.remove()
                        reservedPorts.remove(entry.key.localPort)
                    }
                }
            }
        }
    }

    private fun handleIncomingPacket(pkt: ByteArray, len: Int) {
        if (len < 20) return
        val version = (pkt[0].toInt() ushr 4) and 0x0F
        if (version != 4) return
        val ihl = (pkt[0].toInt() and 0x0F) * 4
        if (ihl < 20 || len < ihl) return
        val totalLen = u16(pkt, 2).coerceAtMost(len)
        if (totalLen < ihl) return

        val proto = pkt[9].toInt() and 0xFF
        val srcIp = ipv4BytesToInt(pkt, 12)
        val dstIp = ipv4BytesToInt(pkt, 16)
        if (dstIp != localIpInt) return

        when (proto) {
            PROTO_UDP -> handleUdpPacket(pkt, ihl, totalLen, srcIp)
            PROTO_TCP -> handleTcpPacket(pkt, ihl, totalLen, srcIp)
        }
    }

    private fun handleUdpPacket(pkt: ByteArray, offset: Int, totalLen: Int, srcIp: Int) {
        if (totalLen - offset < 8) return
        val srcPort = u16(pkt, offset)
        val dstPort = u16(pkt, offset + 2)
        val udpLen = u16(pkt, offset + 4)
        val payloadStart = offset + 8
        val payloadEnd = minOf(totalLen, offset + udpLen)
        if (payloadEnd < payloadStart) return
        val payload = pkt.copyOfRange(payloadStart, payloadEnd)

        if (srcPort == 53 && payload.size >= 12) {
            val txId = u16(payload, 0)
            pendingDns.remove(txId)?.let { fut ->
                fut.complete(parseDnsAResponse(payload, txId))
                return
            }
        }
        udpListeners[dstPort]?.invoke(srcIp, srcPort, payload)
    }

    private fun handleTcpPacket(pkt: ByteArray, offset: Int, totalLen: Int, srcIp: Int) {
        if (totalLen - offset < 20) return
        val srcPort = u16(pkt, offset)
        val dstPort = u16(pkt, offset + 2)
        val seq = u32(pkt, offset + 4)
        val ack = u32(pkt, offset + 8)
        val dataOff = ((pkt[offset + 12].toInt() ushr 4) and 0x0F) * 4
        if (dataOff < 20 || offset + dataOff > totalLen) return
        val flags = pkt[offset + 13].toInt() and 0xFF
        val window = u16(pkt, offset + 14)
        val payload = pkt.copyOfRange(offset + dataOff, totalLen)

        val key = TcpKey(dstPort, srcIp, srcPort)
        val sock = tcpSockets[key]
        if (sock != null) {
            sock.onIncomingSegment(seq, ack, flags, window, payload)
        } else if ((flags and FLAG_RST) == 0) {
            val rstSeq = if ((flags and FLAG_ACK) != 0) ack else 0L
            val rstAck = if ((flags and FLAG_SYN) != 0) (seq + 1) and 0xFFFFFFFFL else (seq + payload.size) and 0xFFFFFFFFL
            val rstFlags = if ((flags and FLAG_ACK) != 0) FLAG_RST else (FLAG_RST or FLAG_ACK)
            sendTcpRaw(dstPort, srcIp, srcPort, rstSeq, rstAck, rstFlags, 0, ByteArray(0), mssOpt = null)
        }
    }

    fun resolveIpv4(host: String): Inet4Address? {
        val clean = host.trim().trim('[', ']')
        if (clean.isEmpty()) return null
        if (IPV4_LITERAL.matches(clean)) {
            return runCatching { InetAddress.getByName(clean) as? Inet4Address }.getOrNull()
        }
        val now = System.currentTimeMillis()
        dnsCache[clean.lowercase()]?.let { (cachedIp, expiresAt) ->
            if (now < expiresAt) return cachedIp
        }
        val servers = dnsServers.filter { IPV4_LITERAL.matches(it) }.ifEmpty { listOf("1.1.1.1", "1.0.0.1") }
        val localPort = allocEphemeralPort()

        try {
            for (dnsStr in servers) {
                if (closed) return null
                val dnsAddr = runCatching { InetAddress.getByName(dnsStr) as? Inet4Address }.getOrNull() ?: continue
                val dnsIpInt = ipv4BytesToInt(dnsAddr.address)
                repeat(2) {
                    val txId = dnsTxSeq.getAndIncrement() and 0xFFFF
                    val query = buildDnsAQuery(txId, clean)
                    val fut = CompletableFuture<Inet4Address?>()
                    pendingDns[txId] = fut
                    try {
                        sendUdp(localPort, dnsIpInt, 53, query)
                        val resolved = runCatching { fut.get(1_800, TimeUnit.MILLISECONDS) }.getOrNull()
                        if (resolved != null) {
                            dnsCache[clean.lowercase()] = resolved to (System.currentTimeMillis() + 60_000L)
                            return resolved
                        }
                    } finally {
                        pendingDns.remove(txId)
                    }
                }
            }
            return null
        } finally {
            reservedPorts.remove(localPort)
        }
    }

    fun openTcp(remoteIp: Inet4Address, remotePort: Int, connectTimeoutMs: Int = 10_000): TcpVirtualSocket {
        if (closed) throw IOException("Proxy stack closed")
        val remoteIpInt = ipv4BytesToInt(remoteIp.address)
        val localPort = allocEphemeralPort()
        val key = TcpKey(localPort, remoteIpInt, remotePort)
        val sock = TcpVirtualSocket(key)
        tcpSockets[key] = sock
        return try {
            sock.connect(connectTimeoutMs)
            sock
        } catch (e: Exception) {
            tcpSockets.remove(key)
            reservedPorts.remove(localPort)
            sock.forceClose()
            throw e
        }
    }

    fun openUdpChannel(onDatagram: (srcIp: Inet4Address, srcPort: Int, data: ByteArray) -> Unit): UdpVirtualChannel {
        val localPort = allocEphemeralPort()
        udpListeners[localPort] = { srcIpInt, srcPort, data ->
            val addr = intToInet4(srcIpInt)
            onDatagram(addr, srcPort, data)
        }
        return UdpVirtualChannel(localPort)
    }

    inner class UdpVirtualChannel(private val localPort: Int) {
        fun send(dstIp: Inet4Address, dstPort: Int, data: ByteArray) {
            if (closed) throw IOException("Proxy stack closed")
            sendUdp(localPort, ipv4BytesToInt(dstIp.address), dstPort, data)
        }

        fun close() {
            udpListeners.remove(localPort)
            reservedPorts.remove(localPort)
        }
    }

    private fun allocEphemeralPort(): Int {
        repeat(256) {
            val p = 32768 + (nextEphemeralPort.getAndIncrement() and 0x3FFF)
            if (!udpListeners.containsKey(p) &&
                tcpSockets.keys.none { it.localPort == p } &&
                reservedPorts.add(p)
            ) {
                return p
            }
        }
        val fallback = 32768 + (nextEphemeralPort.getAndIncrement() and 0x3FFF)
        reservedPorts.add(fallback)
        return fallback
    }

    private fun sendUdp(srcPort: Int, dstIp: Int, dstPort: Int, payload: ByteArray) {
        val udpLen = 8 + payload.size
        val totalLen = 20 + udpLen
        val pkt = ByteArray(totalLen)
        writeIpv4Header(pkt, totalLen, PROTO_UDP, localIpInt, dstIp)
        writeU16(pkt, 20, srcPort)
        writeU16(pkt, 22, dstPort)
        writeU16(pkt, 24, udpLen)
        System.arraycopy(payload, 0, pkt, 28, payload.size)
        val csum = transportChecksum(localIpInt, dstIp, PROTO_UDP, pkt, 20, udpLen)
        writeU16(pkt, 26, if (csum == 0) 0xFFFF else csum)
        writeRawPacket(pkt)
    }

    private fun sendTcpRaw(
        srcPort: Int,
        dstIp: Int,
        dstPort: Int,
        seq: Long,
        ack: Long,
        flags: Int,
        window: Int,
        payload: ByteArray,
        mssOpt: Int?,
    ) {
        val hdrLen = if (mssOpt != null) 24 else 20
        val totalLen = 20 + hdrLen + payload.size
        val pkt = ByteArray(totalLen)
        writeIpv4Header(pkt, totalLen, PROTO_TCP, localIpInt, dstIp)
        writeU16(pkt, 20, srcPort)
        writeU16(pkt, 22, dstPort)
        writeU32(pkt, 24, seq)
        writeU32(pkt, 28, ack)
        pkt[32] = ((hdrLen / 4) shl 4).toByte()
        pkt[33] = flags.toByte()
        writeU16(pkt, 34, window.coerceIn(0, 65535))
        if (mssOpt != null) {
            pkt[40] = 2
            pkt[41] = 4
            writeU16(pkt, 42, mssOpt)
        }
        if (payload.isNotEmpty()) {
            System.arraycopy(payload, 0, pkt, 20 + hdrLen, payload.size)
        }
        val csum = transportChecksum(localIpInt, dstIp, PROTO_TCP, pkt, 20, hdrLen + payload.size)
        writeU16(pkt, 36, csum)
        writeRawPacket(pkt)
    }

    private fun writeIpv4Header(pkt: ByteArray, totalLen: Int, proto: Int, srcIp: Int, dstIp: Int) {
        pkt[0] = 0x45
        pkt[1] = 0x00
        writeU16(pkt, 2, totalLen)
        writeU16(pkt, 4, ipIdSeq.getAndIncrement() and 0xFFFF)
        writeU16(pkt, 6, 0x4000) // DF
        pkt[8] = 64
        pkt[9] = proto.toByte()
        writeU32(pkt, 12, srcIp.toLong() and 0xFFFFFFFFL)
        writeU32(pkt, 16, dstIp.toLong() and 0xFFFFFFFFL)
        val csum = ipChecksum(pkt, 0, 20)
        writeU16(pkt, 10, csum)
    }

    private fun writeRawPacket(pkt: ByteArray) {
        if (closed) return
        synchronized(writeLock) {
            if (closed) return
            runCatching { output.write(pkt) }.onFailure { err ->
                if (!closed) ConnectionLogStore.append(TAG, "TUN write error: ${err.message}")
            }
        }
    }

    fun close() {
        closed = true
        pendingDns.values.forEach { it.complete(null) }
        pendingDns.clear()
        tcpSockets.values.forEach { it.forceClose() }
        tcpSockets.clear()
        udpListeners.clear()
        reservedPorts.clear()
        runCatching { Os.shutdown(tunFd.fileDescriptor, OsConstants.SHUT_RDWR) }.onFailure { err ->
            val benign = err is ErrnoException && (err.errno == OsConstants.EBADF || err.errno == OsConstants.ENOTCONN)
            if (!benign) ConnectionLogStore.append(TAG, "Stack shutdown: ${err.message}")
        }
        runCatching { tunFd.close() }.onFailure { err ->
            ConnectionLogStore.append(TAG, "Stack close error: ${err.message}")
        }
    }

    private enum class TcpState { SYN_SENT, ESTABLISHED, FIN_WAIT_1, FIN_WAIT_2, CLOSE_WAIT, LAST_ACK, CLOSED }

    private class UnackedSegment(
        val seqStart: Long,
        val payload: ByteArray,
        val isSyn: Boolean = false,
        val isFin: Boolean = false,
        var sentAtMs: Long,
        var rtoMs: Long = 450L,
        var retries: Int = 0,
    ) {
        val seqLen: Int get() = payload.size + (if (isSyn) 1 else 0) + (if (isFin) 1 else 0)
        val seqEnd: Long get() = (seqStart + seqLen) and 0xFFFFFFFFL
    }

    inner class TcpVirtualSocket internal constructor(private val key: TcpKey) {
        private val lock = ReentrantLock()
        private val rxReady = lock.newCondition()
        private val txReady = lock.newCondition()

        private var state = TcpState.SYN_SENT
        private val isn = (SecureRandom().nextInt() and 0x7FFFFFFF).toLong()
        private var sndUna = isn
        private var sndNxt = (isn + 1) and 0xFFFFFFFFL
        private var sndWnd = 65535
        private var peerMss = mss
        private var dupAckCount = 0
        private var lastAcked = isn

        private val unacked = ArrayDeque<UnackedSegment>()
        private val rxAssembler = TcpRxAssembler(initialRcvNxt = 0L, maxBuffer = RX_BUF_CAP)

        private var finReceived = false
        private var finSeq: Long = -1L
        private var localFinQueued = false
        private var closedAtMs: Long = 0L
        private var connectError: String? = null
        private val connectLatch = CompletableFuture<Boolean>()

        fun connect(timeoutMs: Int) {
            val now = System.currentTimeMillis()
            lock.withLock {
                unacked += UnackedSegment(seqStart = isn, payload = ByteArray(0), isSyn = true, sentAtMs = now, rtoMs = 700L)
            }
            sendTcpRaw(key.localPort, key.remoteIp, key.remotePort, isn, 0L, FLAG_SYN, RX_BUF_CAP, ByteArray(0), mssOpt = mss)
            val ok = runCatching { connectLatch.get(timeoutMs.toLong(), TimeUnit.MILLISECONDS) }.getOrDefault(false)
            if (!ok) {
                throw IOException(connectError ?: "TCP connect timed out")
            }
        }

        val inputStream: InputStream = object : InputStream() {
            override fun read(): Int {
                val one = ByteArray(1)
                val n = read(one, 0, 1)
                return if (n <= 0) -1 else (one[0].toInt() and 0xFF)
            }

            override fun read(b: ByteArray, off: Int, len: Int): Int {
                if (len == 0) return 0
                lock.withLock {
                    while (rxAssembler.size == 0 && !finReceived && state != TcpState.CLOSED) {
                        try {
                            rxReady.await(250, TimeUnit.MILLISECONDS)
                        } catch (_: InterruptedException) {
                            return -1
                        }
                    }
                    if (rxAssembler.size == 0) return -1
                    return rxAssembler.readInto(b, off, len)
                }
            }

            override fun close() {
                this@TcpVirtualSocket.close()
            }
        }

        val outputStream: OutputStream = object : OutputStream() {
            override fun write(b: Int) {
                write(byteArrayOf(b.toByte()), 0, 1)
            }

            override fun write(b: ByteArray, off: Int, len: Int) {
                if (len == 0) return
                var pos = off
                val end = off + len
                while (pos < end) {
                    val chunk: ByteArray
                    val seqToSend: Long
                    val ackToSend: Long
                    val wndToSend: Int
                    lock.withLock {
                        while (!closed && state == TcpState.ESTABLISHED && unackedBytesLocked() >= MAX_IN_FLIGHT) {
                            try {
                                txReady.await(150, TimeUnit.MILLISECONDS)
                            } catch (_: InterruptedException) {
                                throw IOException("Interrupted")
                            }
                        }
                        if (closed || (state != TcpState.ESTABLISHED && state != TcpState.CLOSE_WAIT)) {
                            throw IOException("Socket closed")
                        }
                        val step = minOf(end - pos, peerMss)
                        chunk = b.copyOfRange(pos, pos + step)
                        seqToSend = sndNxt
                        ackToSend = rxAssembler.rcvNxt
                        wndToSend = rxAssembler.availableWindow()
                        unacked += UnackedSegment(seqStart = seqToSend, payload = chunk, sentAtMs = System.currentTimeMillis())
                        sndNxt = (sndNxt + step) and 0xFFFFFFFFL
                        pos += step
                    }
                    sendTcpRaw(
                        key.localPort,
                        key.remoteIp,
                        key.remotePort,
                        seqToSend,
                        ackToSend,
                        FLAG_PSH or FLAG_ACK,
                        wndToSend,
                        chunk,
                        mssOpt = null,
                    )
                }
            }

            override fun close() {
                shutdownOutput()
            }
        }

        fun onIncomingSegment(seq: Long, ack: Long, flags: Int, window: Int, payload: ByteArray) {
            var sendAckNow = false
            var sendRstAndClose = false
            lock.withLock {
                if (state == TcpState.CLOSED) return
                if ((flags and FLAG_RST) != 0) {
                    connectError = "Connection reset by peer"
                    transitionClosedLocked()
                    return
                }

                if (state == TcpState.SYN_SENT) {
                    if ((flags and (FLAG_SYN or FLAG_ACK)) == (FLAG_SYN or FLAG_ACK) && ack == sndNxt) {
                        sndUna = ack
                        unacked.clear()
                        rxAssembler.reset((seq + 1) and 0xFFFFFFFFL)
                        sndWnd = window
                        state = TcpState.ESTABLISHED
                        sendAckNow = true
                        connectLatch.complete(true)
                        txReady.signalAll()
                    } else if ((flags and FLAG_ACK) != 0) {
                        sendRstAndClose = true
                        connectError = "Unexpected SYN reply"
                    }
                } else {
                    if ((flags and FLAG_ACK) != 0) {
                        sndWnd = window
                        handleAckLocked(ack)
                    }

                    if (payload.isNotEmpty()) {
                        if (rxAssembler.push(seq, payload) > 0) {
                            rxReady.signalAll()
                        }
                        sendAckNow = true
                    }

                    if ((flags and FLAG_FIN) != 0) {
                        finSeq = (seq + payload.size) and 0xFFFFFFFFL
                        if (handleFinIfReachedLocked()) {
                            sendAckNow = true
                        }
                    } else if (handleFinIfReachedLocked()) {
                        sendAckNow = true
                    }
                }
            }

            if (sendRstAndClose) {
                val (s, a) = lock.withLock { sndNxt to rxAssembler.rcvNxt }
                sendTcpRaw(key.localPort, key.remoteIp, key.remotePort, s, a, FLAG_RST or FLAG_ACK, 0, ByteArray(0), null)
                forceClose()
                return
            }

            if (sendAckNow) {
                val (s, a, w) = lock.withLock { Triple(sndNxt, rxAssembler.rcvNxt, rxAssembler.availableWindow()) }
                sendTcpRaw(key.localPort, key.remoteIp, key.remotePort, s, a, FLAG_ACK, w, ByteArray(0), null)
            }
        }

        private fun handleAckLocked(ack: Long) {
            if (seqGt(ack, sndUna) && seqLeq(ack, sndNxt)) {
                sndUna = ack
                dupAckCount = 0
                lastAcked = ack
                while (unacked.isNotEmpty()) {
                    val head = unacked.first()
                    if (seqLeq(head.seqEnd, ack)) {
                        unacked.removeFirst()
                    } else {
                        break
                    }
                }
                txReady.signalAll()
                if (state == TcpState.FIN_WAIT_1 && localFinQueued && unacked.isEmpty()) {
                    state = if (finReceived) TcpState.CLOSED else TcpState.FIN_WAIT_2
                    if (state == TcpState.CLOSED) closedAtMs = System.currentTimeMillis()
                } else if (state == TcpState.LAST_ACK && unacked.isEmpty()) {
                    transitionClosedLocked()
                }
            } else if (ack == lastAcked && unacked.isNotEmpty()) {
                dupAckCount++
                if (dupAckCount == 3) {
                    val seg = unacked.first()
                    seg.sentAtMs = System.currentTimeMillis()
                    retransmitSegment(seg)
                }
            }
        }

        private fun handleFinIfReachedLocked(): Boolean {
            if (!finReceived && finSeq >= 0L && finSeq == rxAssembler.rcvNxt) {
                finReceived = true
                rxAssembler.advanceRcvNxtByOne()
                rxReady.signalAll()
                when (state) {
                    TcpState.ESTABLISHED, TcpState.FIN_WAIT_1 -> state = TcpState.CLOSE_WAIT
                    TcpState.FIN_WAIT_2 -> transitionClosedLocked()
                    else -> Unit
                }
                return true
            }
            return false
        }

        private fun unackedBytesLocked(): Int = unacked.sumOf { it.payload.size }

        fun onTimerTick(nowMs: Long) {
            var toResend: UnackedSegment? = null
            var expired = false
            lock.withLock {
                if (state == TcpState.CLOSED || unacked.isEmpty()) return
                val head = unacked.first()
                if (nowMs - head.sentAtMs >= head.rtoMs) {
                    if (head.retries >= 6) {
                        expired = true
                        connectError = "TCP retransmit timeout"
                        transitionClosedLocked()
                    } else {
                        head.retries++
                        head.sentAtMs = nowMs
                        head.rtoMs = (head.rtoMs * 2).coerceAtMost(3_000L)
                        toResend = head
                    }
                }
            }
            if (expired) return
            toResend?.let { retransmitSegment(it) }
        }

        private fun retransmitSegment(seg: UnackedSegment) {
            val (ackNow, wndNow) = lock.withLock { rxAssembler.rcvNxt to rxAssembler.availableWindow() }
            val flags = when {
                seg.isSyn -> FLAG_SYN
                seg.isFin -> FLAG_FIN or FLAG_ACK
                else -> FLAG_PSH or FLAG_ACK
            }
            sendTcpRaw(
                key.localPort,
                key.remoteIp,
                key.remotePort,
                seg.seqStart,
                ackNow,
                flags,
                wndNow,
                seg.payload,
                mssOpt = if (seg.isSyn) mss else null,
            )
        }

        fun shutdownOutput() {
            var finSeqToSend: Long? = null
            var ackToSend = 0L
            lock.withLock {
                if (localFinQueued || state == TcpState.CLOSED) return
                localFinQueued = true
                finSeqToSend = sndNxt
                ackToSend = rxAssembler.rcvNxt
                unacked += UnackedSegment(seqStart = sndNxt, payload = ByteArray(0), isFin = true, sentAtMs = System.currentTimeMillis())
                sndNxt = (sndNxt + 1) and 0xFFFFFFFFL
                state = if (state == TcpState.CLOSE_WAIT) TcpState.LAST_ACK else TcpState.FIN_WAIT_1
            }
            finSeqToSend?.let { seq ->
                sendTcpRaw(key.localPort, key.remoteIp, key.remotePort, seq, ackToSend, FLAG_FIN or FLAG_ACK, RX_BUF_CAP, ByteArray(0), null)
            }
        }

        fun close() {
            shutdownOutput()
            lock.withLock {
                if (state == TcpState.FIN_WAIT_1 || state == TcpState.FIN_WAIT_2 || state == TcpState.CLOSE_WAIT) {
                    closedAtMs = System.currentTimeMillis()
                }
            }
        }

        fun forceClose() {
            lock.withLock { transitionClosedLocked() }
        }

        fun isRemovable(nowMs: Long): Boolean = lock.withLock {
            state == TcpState.CLOSED || (closedAtMs > 0L && nowMs - closedAtMs > 10_000L)
        }

        private fun transitionClosedLocked() {
            state = TcpState.CLOSED
            closedAtMs = System.currentTimeMillis()
            unacked.clear()
            rxAssembler.clear()
            connectLatch.complete(false)
            rxReady.signalAll()
            txReady.signalAll()
        }
    }

    internal class TcpRxAssembler(
        initialRcvNxt: Long = 0L,
        private val maxBuffer: Int = RX_BUF_CAP,
    ) {
        var rcvNxt: Long = initialRcvNxt and 0xFFFFFFFFL
            private set

        private val outOfOrder = HashMap<Long, ByteArray>()
        private val rxBuffer = ByteArray(maxBuffer)
        private var rxHead = 0
        private var rxTail = 0
        var size: Int = 0
            private set

        fun availableWindow(): Int = (maxBuffer - size).coerceAtLeast(0)

        fun reset(seq: Long) {
            rcvNxt = seq and 0xFFFFFFFFL
            outOfOrder.clear()
            rxHead = 0
            rxTail = 0
            size = 0
        }

        fun advanceRcvNxtByOne() {
            rcvNxt = (rcvNxt + 1) and 0xFFFFFFFFL
        }

        fun clear() {
            outOfOrder.clear()
        }

        fun readInto(dst: ByteArray, off: Int, len: Int): Int {
            val toCopy = minOf(len, size)
            for (i in 0 until toCopy) {
                dst[off + i] = rxBuffer[rxHead]
                rxHead = (rxHead + 1) % maxBuffer
            }
            size -= toCopy
            return toCopy
        }

        fun push(seq: Long, payload: ByteArray): Int {
            val before = rcvNxt
            val diff = seqDiff(seq, rcvNxt)
            when {
                diff == 0L -> {
                    val copied = appendRx(payload)
                    rcvNxt = (rcvNxt + copied) and 0xFFFFFFFFL
                    if (copied == payload.size) {
                        drainOutOfOrder()
                    }
                }
                diff < 0L -> {
                    val overlap = (-diff).toInt()
                    if (overlap < payload.size) {
                        val tail = payload.copyOfRange(overlap, payload.size)
                        val copied = appendRx(tail)
                        rcvNxt = (rcvNxt + copied) and 0xFFFFFFFFL
                        if (copied == tail.size) {
                            drainOutOfOrder()
                        }
                    }
                }
                diff in 1L..65535L && outOfOrder.size < 32 -> {
                    val absSeq = seq and 0xFFFFFFFFL
                    val existing = outOfOrder[absSeq]
                    if (existing == null || payload.size > existing.size) {
                        outOfOrder[absSeq] = payload
                    }
                }
            }
            return seqDiff(rcvNxt, before).toInt().coerceAtLeast(0)
        }

        private fun drainOutOfOrder() {
            while (outOfOrder.isNotEmpty()) {
                val firstEntry = outOfOrder.entries.minByOrNull { seqDiff(it.key, rcvNxt) } ?: break
                val segSeq = firstEntry.key
                val segData = firstEntry.value
                val rel = seqDiff(segSeq, rcvNxt)
                if (rel <= 0L) {
                    outOfOrder.remove(segSeq)
                    val skip = (-rel).toInt()
                    if (skip < segData.size) {
                        val slice = if (skip == 0) segData else segData.copyOfRange(skip, segData.size)
                        val copied = appendRx(slice)
                        rcvNxt = (rcvNxt + copied) and 0xFFFFFFFFL
                        if (copied < slice.size) {
                            outOfOrder[rcvNxt] = slice.copyOfRange(copied, slice.size)
                            break
                        }
                    }
                } else {
                    break
                }
            }
        }

        private fun appendRx(data: ByteArray): Int {
            val cap = maxBuffer - size
            val count = minOf(data.size, cap)
            for (i in 0 until count) {
                rxBuffer[rxTail] = data[i]
                rxTail = (rxTail + 1) % maxBuffer
            }
            size += count
            return count
        }
    }

    companion object {
        private const val TAG = "TunStack"
        private const val PROTO_TCP = 6
        private const val PROTO_UDP = 17
        private const val FLAG_FIN = 0x01
        private const val FLAG_SYN = 0x02
        private const val FLAG_RST = 0x04
        private const val FLAG_PSH = 0x08
        private const val FLAG_ACK = 0x10
        private const val TIMER_TICK_MS = 80L
        private const val RX_BUF_CAP = 65535
        private const val MAX_IN_FLIGHT = 32 * 1024

        private val IPV4_LITERAL = Regex(
            "^((25[0-5]|2[0-4]\\d|1\\d\\d|[1-9]?\\d)\\.){3}(25[0-5]|2[0-4]\\d|1\\d\\d|[1-9]?\\d)$"
        )

        private fun seqDiff(a: Long, b: Long): Long {
            val d = (a - b) and 0xFFFFFFFFL
            return if (d >= 0x80000000L) d - 0x100000000L else d
        }

        private fun seqGt(a: Long, b: Long): Boolean = seqDiff(a, b) > 0L
        private fun seqLeq(a: Long, b: Long): Boolean = seqDiff(a, b) <= 0L

        internal fun ipv4BytesToInt(b: ByteArray, off: Int = 0): Int =
            ((b[off].toInt() and 0xFF) shl 24) or
                ((b[off + 1].toInt() and 0xFF) shl 16) or
                ((b[off + 2].toInt() and 0xFF) shl 8) or
                (b[off + 3].toInt() and 0xFF)

        internal fun intToInet4(ip: Int): Inet4Address =
            InetAddress.getByAddress(
                byteArrayOf(
                    (ip ushr 24).toByte(),
                    (ip ushr 16).toByte(),
                    (ip ushr 8).toByte(),
                    ip.toByte(),
                )
            ) as Inet4Address

        private fun u16(b: ByteArray, off: Int): Int =
            ((b[off].toInt() and 0xFF) shl 8) or (b[off + 1].toInt() and 0xFF)

        private fun u32(b: ByteArray, off: Int): Long =
            ((b[off].toLong() and 0xFF) shl 24) or
                ((b[off + 1].toLong() and 0xFF) shl 16) or
                ((b[off + 2].toLong() and 0xFF) shl 8) or
                (b[off + 3].toLong() and 0xFF)

        private fun writeU16(b: ByteArray, off: Int, v: Int) {
            b[off] = (v ushr 8).toByte()
            b[off + 1] = v.toByte()
        }

        private fun writeU32(b: ByteArray, off: Int, v: Long) {
            b[off] = (v ushr 24).toByte()
            b[off + 1] = (v ushr 16).toByte()
            b[off + 2] = (v ushr 8).toByte()
            b[off + 3] = v.toByte()
        }

        internal fun ipChecksum(buf: ByteArray, off: Int, len: Int): Int {
            var sum = 0L
            var i = 0
            while (i + 1 < len) {
                sum += u16(buf, off + i)
                i += 2
            }
            if (i < len) sum += (buf[off + i].toInt() and 0xFF) shl 8
            while ((sum ushr 16) != 0L) {
                sum = (sum and 0xFFFF) + (sum ushr 16)
            }
            return (sum.inv() and 0xFFFF).toInt()
        }

        internal fun transportChecksum(srcIp: Int, dstIp: Int, proto: Int, buf: ByteArray, off: Int, len: Int): Int {
            var sum = 0L
            sum += (srcIp ushr 16) and 0xFFFF
            sum += srcIp and 0xFFFF
            sum += (dstIp ushr 16) and 0xFFFF
            sum += dstIp and 0xFFFF
            sum += proto and 0xFF
            sum += len and 0xFFFF
            var i = 0
            while (i + 1 < len) {
                sum += u16(buf, off + i)
                i += 2
            }
            if (i < len) sum += (buf[off + i].toInt() and 0xFF) shl 8
            while ((sum ushr 16) != 0L) {
                sum = (sum and 0xFFFF) + (sum ushr 16)
            }
            return (sum.inv() and 0xFFFF).toInt()
        }

        internal fun buildDnsAQuery(txId: Int, domain: String): ByteArray {
            val labels = domain.trim('.').split('.').filter { it.isNotEmpty() }
            val qLen = labels.sumOf { 1 + it.toByteArray(Charsets.UTF_8).size } + 1
            val out = ByteArray(12 + qLen + 4)
            writeU16(out, 0, txId)
            writeU16(out, 2, 0x0100) // Standard query, RD=1
            writeU16(out, 4, 1) // QDCOUNT=1
            var pos = 12
            for (lbl in labels) {
                val bytes = lbl.toByteArray(Charsets.UTF_8)
                out[pos++] = bytes.size.coerceAtMost(63).toByte()
                val copyLen = bytes.size.coerceAtMost(63)
                System.arraycopy(bytes, 0, out, pos, copyLen)
                pos += copyLen
            }
            out[pos++] = 0
            writeU16(out, pos, 1) // QTYPE = A
            writeU16(out, pos + 2, 1) // QCLASS = IN
            return out
        }

        internal fun parseDnsAResponse(pkt: ByteArray, expectedTxId: Int): Inet4Address? {
            if (pkt.size < 12) return null
            if (u16(pkt, 0) != (expectedTxId and 0xFFFF)) return null
            val qdCount = u16(pkt, 4)
            val anCount = u16(pkt, 6)
            var pos = 12
            repeat(qdCount) {
                pos = skipDnsName(pkt, pos) ?: return null
                pos += 4
                if (pos > pkt.size) return null
            }
            repeat(anCount) {
                pos = skipDnsName(pkt, pos) ?: return null
                if (pos + 10 > pkt.size) return null
                val type = u16(pkt, pos)
                val clazz = u16(pkt, pos + 2)
                val rdLen = u16(pkt, pos + 8)
                pos += 10
                if (pos + rdLen > pkt.size) return null
                if (type == 1 && clazz == 1 && rdLen == 4) {
                    return InetAddress.getByAddress(pkt.copyOfRange(pos, pos + 4)) as? Inet4Address
                }
                pos += rdLen
            }
            return null
        }

        private fun skipDnsName(pkt: ByteArray, start: Int): Int? {
            var pos = start
            var steps = 0
            while (pos < pkt.size && steps++ < 128) {
                val len = pkt[pos].toInt() and 0xFF
                when {
                    len == 0 -> return pos + 1
                    (len and 0xC0) == 0xC0 -> return if (pos + 2 <= pkt.size) pos + 2 else null
                    else -> pos += 1 + len
                }
            }
            return null
        }
    }
}
