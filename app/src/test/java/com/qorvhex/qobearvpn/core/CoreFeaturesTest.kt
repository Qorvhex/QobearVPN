package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.model.ProbeResult
import com.qorvhex.qobearvpn.model.ServerPolicy
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.InetAddress

class CoreFeaturesTest {
    @Test
    fun adBlockFilterMatchesExactAndSubdomainsWithoutFalsePositives() {
        assertTrue(AdBlockFilter.isBlocked("doubleclick.net"))
        assertTrue(AdBlockFilter.isBlocked("ad.doubleclick.net"))
        assertTrue(AdBlockFilter.isBlocked("Yektanet.com."))
        assertFalse(AdBlockFilter.isBlocked("notdoubleclick.net"))
        assertFalse(AdBlockFilter.isBlocked("google.com"))
        assertFalse(AdBlockFilter.isBlocked(""))
    }

    @Test
    fun localProxyParserParsesConnectAndHttpTargets() {
        assertEquals("example.com" to 443, LocalProxyServer.parseConnectAuthority("example.com:443"))
        assertEquals("example.com" to 443, LocalProxyServer.parseConnectAuthority("example.com"))
        assertEquals("2001:db8::1" to 8443, LocalProxyServer.parseConnectAuthority("[2001:db8::1]:8443"))
        assertNull(LocalProxyServer.parseConnectAuthority("example.com:99999"))

        val httpFull = LocalProxyServer.parseHttpProxyTarget("http://example.org:8080/test?a=1", null)
        assertNotNull(httpFull)
        assertEquals("example.org", httpFull?.host)
        assertEquals(8080, httpFull?.port)
        assertEquals("/test?a=1", httpFull?.pathAndQuery)

        val httpRel = LocalProxyServer.parseHttpProxyTarget("/api/v1", "api.example.org")
        assertNotNull(httpRel)
        assertEquals("api.example.org", httpRel?.host)
        assertEquals(80, httpRel?.port)

        // Malformed bracketed IPv6, CRLF smuggling, and unbracketed IPv6 Host header
        assertNull(LocalProxyServer.parseConnectAuthority("[::1]junk"))
        assertNull(LocalProxyServer.parseConnectAuthority("example.com:443\r\nX: y"))
        val ipv6Host = LocalProxyServer.parseHttpProxyTarget("/test", "2001:db8::1")
        assertNotNull(ipv6Host)
        assertEquals("2001:db8::1", ipv6Host?.host)
        assertEquals(80, ipv6Host?.port)

        assertTrue(LocalProxyServer.isBlockedTargetAddress(InetAddress.getByName("127.0.0.1")))
        assertTrue(LocalProxyServer.isBlockedTargetAddress(InetAddress.getByName("::1")))
        assertTrue(LocalProxyServer.isBlockedTargetAddress(InetAddress.getByName("169.254.169.254")))
        assertFalse(LocalProxyServer.isBlockedTargetAddress(InetAddress.getByName("1.1.1.1")))
    }

    @Test
    fun latencyHelpersRejectTlsAlertsAndRequireHandshakeRecord() {
        assertTrue(OpenVpnLatency.isTlsAlert(byteArrayOf(0x15, 0x03, 0x03, 0x00, 0x02)))
        assertFalse(OpenVpnLatency.isTlsHandshakeStart(byteArrayOf(0x15, 0x03, 0x03)))
        assertTrue(OpenVpnLatency.isTlsHandshakeStart(byteArrayOf(0x16, 0x03, 0x03, 0x00, 0x40)))
    }

    @Test
    fun connectionLogStorePlacesNewestEntriesFirst() {
        ConnectionLogStore.clear()
        ConnectionLogStore.append("Test", "first")
        ConnectionLogStore.append("Test", "second")
        ConnectionLogStore.append("Test", "third")
        val list = ConnectionLogStore.logs.value
        assertEquals(3, list.size)
        assertEquals("third", list[0].message)
        assertEquals("second", list[1].message)
        assertEquals("first", list[2].message)
        ConnectionLogStore.clear()
        assertTrue(ConnectionLogStore.logs.value.isEmpty())
    }

    @Test
    fun tunPacketStackChecksumsAndDnsParserWorkProperly() {
        val hdr = byteArrayOf(
            0x45, 0x00, 0x00, 0x28,
            0x00, 0x01, 0x40, 0x00,
            0x40, 0x06, 0x00, 0x00,
            10, 8, 0, 2,
            1, 1, 1, 1,
        )
        val csum = TunPacketStack.ipChecksum(hdr, 0, 20)
        hdr[10] = (csum ushr 8).toByte()
        hdr[11] = csum.toByte()
        assertEquals(0, TunPacketStack.ipChecksum(hdr, 0, 20))

        val query = TunPacketStack.buildDnsAQuery(0x1234, "example.com")
        assertEquals(0x12, query[0].toInt() and 0xFF)
        assertEquals(0x34, query[1].toInt() and 0xFF)

        // Synthetic DNS response with 1 Answer pointing via 0xC00C to 93.184.216.34
        val questionOnly = query.copyOfRange(12, query.size)
        val resp = byteArrayOf(
            0x12, 0x34, 0x81.toByte(), 0x80.toByte(),
            0x00, 0x01, 0x00, 0x01,
            0x00, 0x00, 0x00, 0x00,
        ) + questionOnly + byteArrayOf(
            0xC0.toByte(), 0x0C,
            0x00, 0x01,
            0x00, 0x01,
            0x00, 0x00, 0x01, 0x2C,
            0x00, 0x04,
            93, 184.toByte(), 216.toByte(), 34,
        )
        val resolved = TunPacketStack.parseDnsAResponse(resp, 0x1234)
        assertNotNull(resolved)
        assertEquals("93.184.216.34", resolved?.hostAddress)
    }

    @Test
    fun tcpRxAssemblerHandlesOutOfOrderWrapAroundAndBufferCap() {
        val assembler = TunPacketStack.TcpRxAssembler(initialRcvNxt = 0xFFFFFFFCL, maxBuffer = 10)
        // Arrive out-of-order across 32-bit wraparound: [0xFFFFFFFE..] then [0x00000001..] then gap filler [0xFFFFFFFC..]
        assertEquals(0, assembler.push(0xFFFFFFFEL, byteArrayOf(3, 4, 5)))
        assertEquals(0, assembler.push(0x00000001L, byteArrayOf(6, 7, 8)))
        assertEquals(8, assembler.push(0xFFFFFFFCL, byteArrayOf(1, 2)))
        assertEquals(0x00000004L, assembler.rcvNxt)

        val out = ByteArray(8)
        assertEquals(8, assembler.readInto(out, 0, out.size))
        assertEquals(listOf<Byte>(1, 2, 3, 4, 5, 6, 7, 8), out.toList())

        // Overflow past remaining capacity (10): must not ACK dropped bytes
        assertEquals(6, assembler.push(0x00000004L, ByteArray(6) { 9 }))
        val capped = assembler.push(0x0000000AL, byteArrayOf(10, 11, 12, 13, 14, 15))
        assertEquals(4, capped)
        assertEquals(0x0000000EL, assembler.rcvNxt)
    }

    @Test
    fun collectFirstReachableStopsAfterFiveAndPicksLowestLatency() = runBlocking {
        // Server timings (delayMs, pingMs): s1..s5 respond quickly (including fake/null sfake),
        // while s6..s10 are slower so probing must stop once 5 valid pings arrive.
        val specs = mapOf(
            "s1" to (40L to 180L),
            "s_fake" to (10L to null),
            "s2" to (25L to 95L),
            "s3" to (35L to 220L),
            "s4" to (50L to 70L),
            "s5" to (55L to 140L),
            "s6" to (400L to 10L),
            "s7" to (450L to 12L),
        )
        val completed = mutableListOf<String>()
        val firstFive = ServerPolicy.collectFirstReachable(
            candidates = specs.keys.toList(),
            targetCount = 5,
            concurrency = 8,
            probe = { id ->
                val (d, ping) = specs.getValue(id)
                delay(d)
                synchronized(completed) { completed += id }
                if (ping != null) {
                    ProbeResult(ping, 1_000L, "TEST")
                } else {
                    ProbeResult(null, 1_000L, "TEST", "FAKE_PING")
                }
            },
        )
        assertEquals(5, firstFive.size)
        val best = firstFive.minByOrNull { it.second.millis ?: Long.MAX_VALUE }?.first
        assertEquals("s4", best)
        assertFalse("s6" in completed)
        assertFalse("s7" in completed)
    }
}
