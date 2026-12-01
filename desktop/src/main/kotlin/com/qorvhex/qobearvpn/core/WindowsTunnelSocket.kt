package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.Inet4Address
import java.net.InetAddress
import java.nio.ByteBuffer
import java.security.SecureRandom
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

/**
 * WinSock2 native TCP & UDP socket wrapper bound via IP_UNICAST_IF to the active Wintun adapter
 * (for Proxy mode) or physical adapter (for SplitBypass/Bypass traffic).
 */
class WindowsTunnelSocket private constructor(
    private val handle: Long,
) {
    private val closed = AtomicBoolean(false)

    val inputStream: InputStream = object : InputStream() {
        private val single = ByteArray(1)

        override fun read(): Int {
            val n = read(single, 0, 1)
            return if (n < 0) -1 else (single[0].toInt() and 0xFF)
        }

        override fun read(b: ByteArray, off: Int, len: Int): Int {
            if (off < 0 || len < 0 || off + len > b.size) throw IndexOutOfBoundsException()
            if (len == 0) return 0
            if (closed.get()) return -1
            val n = OpenVpnNative.nativeTcpRead(handle, b, off, len)
            return when {
                n > 0 -> n
                n == -1 -> -1
                closed.get() -> -1
                else -> throw IOException("Tunnel socket read failed")
            }
        }

        override fun close() {
            this@WindowsTunnelSocket.close()
        }
    }

    val outputStream: OutputStream = object : OutputStream() {
        private val single = ByteArray(1)

        override fun write(b: Int) {
            single[0] = b.toByte()
            write(single, 0, 1)
        }

        override fun write(b: ByteArray, off: Int, len: Int) {
            if (off < 0 || len < 0 || off + len > b.size) throw IndexOutOfBoundsException()
            if (len == 0) return
            if (closed.get()) throw IOException("Socket closed")
            val n = OpenVpnNative.nativeTcpWrite(handle, b, off, len)
            if (n < 0) throw IOException("Tunnel socket write failed")
        }

        override fun close() {
            this@WindowsTunnelSocket.close()
        }
    }

    fun shutdownOutput() {
        if (!closed.get()) {
            OpenVpnNative.nativeTcpShutdownOutput(handle)
        }
    }

    fun close() {
        if (closed.compareAndSet(false, true)) {
            OpenVpnNative.nativeTcpClose(handle)
        }
    }

    companion object {
        fun connect(
            dst: Inet4Address,
            port: Int,
            ifIndex: Int,
            localIp: Inet4Address?,
            timeoutMs: Int,
        ): WindowsTunnelSocket {
            val h = OpenVpnNative.nativeTcpConnect(
                dstIp = dst.address,
                port = port,
                ifIndex = ifIndex,
                localIp = localIp?.address,
                timeoutMs = timeoutMs,
            )
            if (h <= 0L) throw IOException("Tunnel TCP connect failed to ${dst.hostAddress}:$port")
            return WindowsTunnelSocket(h)
        }
    }
}

class WindowsTunnelRouter(
    val tunIfIndex: Int,
    val tunLocalIp: Inet4Address?,
    val dnsServers: List<String>,
) {
    private val dnsTxSeq = AtomicInteger(1 + SecureRandom().nextInt(30000))
    private val dnsCache = ConcurrentHashMap<String, Pair<Inet4Address, Long>>()

    fun openTcp(dst: Inet4Address, port: Int, timeoutMs: Int): WindowsTunnelSocket =
        WindowsTunnelSocket.connect(dst, port, tunIfIndex, tunLocalIp, timeoutMs)

    fun resolveIpv4(host: String): Inet4Address? {
        val clean = host.trim().trim('[', ']')
        if (clean.isEmpty()) return null
        if (isIpv4Literal(clean)) {
            return InetAddress.getByName(clean) as? Inet4Address
        }
        val key = clean.lowercase()
        val now = System.currentTimeMillis()
        dnsCache[key]?.let { (ip, exp) ->
            if (now < exp) return ip
            dnsCache.remove(key)
        }

        val resolvers = dnsServers.mapNotNull {
            runCatching { InetAddress.getByName(it) as? Inet4Address }.getOrNull()
        }.ifEmpty {
            listOf(InetAddress.getByName("1.1.1.1") as Inet4Address)
        }

        val txId = dnsTxSeq.getAndIncrement() and 0xFFFF
        val query = buildDnsQuery(txId, clean)
        for (resolver in resolvers) {
            val resp = OpenVpnNative.nativeUdpExchange(
                dstIp = resolver.address,
                port = 53,
                query = query,
                ifIndex = tunIfIndex,
                localIp = tunLocalIp?.address,
                timeoutMs = 3_000,
            ) ?: continue
            val parsed = parseDnsIpv4Response(resp, txId)
            if (parsed != null) {
                dnsCache[key] = parsed to (System.currentTimeMillis() + 60_000L)
                return parsed
            }
        }
        ConnectionLogStore.append("TunnelDNS", "DNS resolution failed for $clean via VPN resolvers")
        return null
    }

    private fun isIpv4Literal(s: String): Boolean {
        val parts = s.split('.')
        if (parts.size != 4) return false
        return parts.all { p -> p.toIntOrNull()?.let { it in 0..255 } == true }
    }

    private fun buildDnsQuery(txId: Int, domain: String): ByteArray {
        val labels = domain.trimEnd('.').split('.').filter { it.isNotEmpty() }
        val qnameLen = labels.sumOf { 1 + it.toByteArray(Charsets.UTF_8).size } + 1
        val buf = ByteBuffer.allocate(12 + qnameLen + 4)
        buf.putShort(txId.toShort())
        buf.putShort(0x0100.toShort()) // standard recursive query
        buf.putShort(1) // QDCOUNT
        buf.putShort(0) // ANCOUNT
        buf.putShort(0) // NSCOUNT
        buf.putShort(0) // ARCOUNT
        for (label in labels) {
            val bytes = label.toByteArray(Charsets.UTF_8)
            buf.put(bytes.size.coerceAtMost(63).toByte())
            buf.put(bytes, 0, bytes.size.coerceAtMost(63))
        }
        buf.put(0)
        buf.putShort(1) // QTYPE = A
        buf.putShort(1) // QCLASS = IN
        return buf.array()
    }

    private fun parseDnsIpv4Response(resp: ByteArray, expectedTxId: Int): Inet4Address? {
        if (resp.size < 12) return null
        val tx = ((resp[0].toInt() and 0xFF) shl 8) or (resp[1].toInt() and 0xFF)
        if (tx != expectedTxId) return null
        val rcode = resp[3].toInt() and 0x0F
        if (rcode != 0) return null
        val qdCount = ((resp[4].toInt() and 0xFF) shl 8) or (resp[5].toInt() and 0xFF)
        val anCount = ((resp[6].toInt() and 0xFF) shl 8) or (resp[7].toInt() and 0xFF)
        if (anCount <= 0) return null

        var offset = 12
        repeat(qdCount) {
            offset = skipDnsName(resp, offset) ?: return null
            offset += 4
            if (offset > resp.size) return null
        }
        repeat(anCount) {
            offset = skipDnsName(resp, offset) ?: return null
            if (offset + 10 > resp.size) return null
            val type = ((resp[offset].toInt() and 0xFF) shl 8) or (resp[offset + 1].toInt() and 0xFF)
            val cls = ((resp[offset + 2].toInt() and 0xFF) shl 8) or (resp[offset + 3].toInt() and 0xFF)
            val rdLength = ((resp[offset + 8].toInt() and 0xFF) shl 8) or (resp[offset + 9].toInt() and 0xFF)
            offset += 10
            if (offset + rdLength > resp.size) return null
            if (type == 1 && cls == 1 && rdLength == 4) {
                val ipBytes = resp.copyOfRange(offset, offset + 4)
                return InetAddress.getByAddress(ipBytes) as? Inet4Address
            }
            offset += rdLength
        }
        return null
    }

    private fun skipDnsName(pkt: ByteArray, start: Int): Int? {
        var pos = start
        var steps = 0
        while (pos < pkt.size && steps < 128) {
            val len = pkt[pos].toInt() and 0xFF
            if (len == 0) return pos + 1
            if ((len and 0xC0) == 0xC0) {
                return if (pos + 2 <= pkt.size) pos + 2 else null
            }
            pos += 1 + len
            steps++
        }
        return null
    }
}
