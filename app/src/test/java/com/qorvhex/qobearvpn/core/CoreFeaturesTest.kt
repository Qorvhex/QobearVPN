package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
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
}
