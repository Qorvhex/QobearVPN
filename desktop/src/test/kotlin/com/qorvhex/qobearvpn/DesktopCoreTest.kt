package com.qorvhex.qobearvpn

import com.qorvhex.qobearvpn.core.AdBlockFilter
import com.qorvhex.qobearvpn.core.CidrPrefix
import com.qorvhex.qobearvpn.core.GeoBypassRouter
import com.qorvhex.qobearvpn.core.LocalProxyServer
import com.qorvhex.qobearvpn.core.ProfileImporter
import com.qorvhex.qobearvpn.core.ProfileRuntime
import com.qorvhex.qobearvpn.data.AppSettings
import com.qorvhex.qobearvpn.data.QobearRepository
import com.qorvhex.qobearvpn.data.QobearVault
import com.qorvhex.qobearvpn.data.SettingsStore
import com.qorvhex.qobearvpn.data.SplitTunnelStore
import com.qorvhex.qobearvpn.model.AccountProvider
import com.qorvhex.qobearvpn.model.AppLanguage
import com.qorvhex.qobearvpn.model.BypassRegion
import com.qorvhex.qobearvpn.model.ConnectionMode
import com.qorvhex.qobearvpn.model.ProfileProvider
import com.qorvhex.qobearvpn.model.SplitTunnelMode
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.net.Inet4Address
import java.net.InetAddress

class DesktopCoreTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    @Test
    fun countryCidrsLoadAndBuildBypassExcludesDefaultRoutes() {
        val irCidrs = GeoBypassRouter.loadCountryCidrs(BypassRegion.IRAN)
        assertTrue("Expected non-empty Iran CIDR list", irCidrs.size > 100)

        val extra = listOf(
            CidrPrefix.parse("0.0.0.0/0")!!,
            CidrPrefix.parse("128.0.0.0/1")!!,
            CidrPrefix.parse("185.143.232.0/22")!!,
        )
        val built = GeoBypassRouter.buildBypassCidrs(irCidrs, lanBypass = true, extraCidrs = extra)
        assertTrue(built.none { it.prefixLen <= 1 })
        assertTrue(built.any { it.format() == "192.168.0.0/16" })
        assertTrue(built.any { it.format() == "185.143.232.0/22" })
    }

    @Test
    fun splitRulesMatchWildcardDomainsAndCidrs() {
        val parsed = GeoBypassRouter.parseSplitRules(
            setOf("*.ir", "digikala.com", "185.143.232.0/22", "9.9.9.9"),
            resolveDomains = false,
        )
        assertTrue(parsed.matchesHostOrIp("bankmellat.ir", null))
        assertTrue(parsed.matchesHostOrIp("sub.digikala.com", null))
        assertFalse(parsed.matchesHostOrIp("google.com", null))

        val insideCidr = InetAddress.getByName("185.143.233.10") as Inet4Address
        val exactIp = InetAddress.getByName("9.9.9.9") as Inet4Address
        val outside = InetAddress.getByName("1.1.1.1") as Inet4Address

        assertTrue(parsed.matchesHostOrIp("unknown", insideCidr))
        assertTrue(parsed.matchesHostOrIp("dns.quad9.net", exactIp))
        assertFalse(parsed.matchesHostOrIp("one.one.one.one", outside))
    }

    @Test
    fun settingsAndSplitStoresPersistCleanly() {
        val settingsFile = tempFolder.newFile("settings.json")
        val settingsStore = SettingsStore.createForTest(settingsFile)
        settingsStore.update {
            it.copy(
                onboardingCompleted = true,
                language = AppLanguage.EN,
                connectionMode = ConnectionMode.PROXY,
                proxyPort = 20808,
                autoSystemProxy = false,
                minimizeToTray = false,
            )
        }
        val reloaded = SettingsStore.createForTest(settingsFile).settings.value
        assertTrue(reloaded.onboardingCompleted)
        assertEquals(AppLanguage.EN, reloaded.language)
        assertEquals(ConnectionMode.PROXY, reloaded.connectionMode)
        assertEquals(20808, reloaded.proxyPort)
        assertFalse(reloaded.autoSystemProxy)
        assertFalse(reloaded.minimizeToTray)

        val splitFile = tempFolder.newFile("split.json")
        val splitStore = SplitTunnelStore.createForTest(splitFile)
        splitStore.save(SplitTunnelMode.EXCLUDE, setOf("*.ir", "192.168.0.0/16"))
        val reloadedSplit = SplitTunnelStore.createForTest(splitFile).config.value
        assertEquals(SplitTunnelMode.EXCLUDE, reloadedSplit.mode)
        assertEquals(setOf("*.ir", "192.168.0.0/16"), reloadedSplit.rules)
    }

    @Test
    fun bundledProfilesAndVaultRoundTripWork() {
        val vaultDir = tempFolder.newFolder("vault")
        val vault = QobearVault(
            directory = vaultDir,
            protectFn = { plain -> plain.map { (it.toInt() xor 0x5A).toByte() }.toByteArray() },
            unprotectFn = { cipher -> cipher.map { (it.toInt() xor 0x5A).toByte() }.toByteArray() },
        )
        val repo = QobearRepository.createForTest(vault)
        val catalog = repo.data.value
        assertFalse(catalog.storageError)
        val tbCount = catalog.profiles.count { ProfileRuntime.isTunnelBear(it) }
        val protonCount = catalog.profiles.count { it.provider == ProfileProvider.PROTON }
        assertTrue("Expected bundled TunnelBear profiles, got $tbCount", tbCount >= 40)
        assertTrue("Expected bundled Proton profiles, got $protonCount", protonCount >= 100)

        val acc = repo.saveAccount(null, "user@example.com", "secret-pass", AccountProvider.TUNNELBEAR)
        assertEquals("secret-pass", repo.password(acc.id))

        val reopened = QobearRepository.createForTest(vault)
        assertEquals(1, reopened.data.value.accounts.size)
        assertEquals("secret-pass", reopened.password(acc.id))
    }

    @Test
    fun proxyParsersAndAdBlockBehaveCorrectly() {
        assertEquals("example.com" to 443, LocalProxyServer.parseConnectAuthority("example.com:443"))
        assertEquals("example.com" to 443, LocalProxyServer.parseConnectAuthority("example.com"))
        assertNull(LocalProxyServer.parseConnectAuthority("bad\r\nhost:443"))

        val target = LocalProxyServer.parseHttpProxyTarget("http://example.com:8080/api?v=1", null)
        assertNotNull(target)
        assertEquals("example.com", target!!.host)
        assertEquals(8080, target.port)
        assertEquals("/api?v=1", target.pathAndQuery)

        assertTrue(AdBlockFilter.isBlocked("pagead2.googlesyndication.com"))
        assertFalse(AdBlockFilter.isBlocked("example.org"))
        assertEquals(10808, AppSettings.parseValidProxyPort("10808"))
        assertNull(AppSettings.parseValidProxyPort("80"))
    }
}
