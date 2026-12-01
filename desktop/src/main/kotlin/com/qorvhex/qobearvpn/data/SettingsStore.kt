package com.qorvhex.qobearvpn.data

import com.qorvhex.qobearvpn.model.AppLanguage
import com.qorvhex.qobearvpn.model.AppThemeMode
import com.qorvhex.qobearvpn.model.BypassRegion
import com.qorvhex.qobearvpn.model.ConnectionMode
import com.qorvhex.qobearvpn.model.DnsPreset
import com.qorvhex.qobearvpn.model.ServerFilter
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONObject
import java.io.File
import java.net.Inet4Address
import java.net.InetAddress
import java.nio.file.Files
import java.nio.file.StandardCopyOption

data class AppSettings(
    val onboardingCompleted: Boolean = false,
    val bypassRegion: BypassRegion = BypassRegion.IRAN,
    val language: AppLanguage = AppLanguage.FA,
    val themeMode: AppThemeMode = AppThemeMode.DARK,
    val dnsPreset: DnsPreset = DnsPreset.CLOUDFLARE,
    val customDns: String = "",
    val lanBypass: Boolean = true,
    val autoReconnect: Boolean = true,
    val dpiBypassEnabled: Boolean = false,
    val autoConnectBestServer: Boolean = true,
    val adBlockEnabled: Boolean = false,
    val connectionMode: ConnectionMode = ConnectionMode.VPN,
    val proxyPort: Int = DEFAULT_PROXY_PORT,
    val lastServerFilter: ServerFilter = ServerFilter.ALL,
    val sortByFastest: Boolean = true,
    val onlyReachable: Boolean = false,
    val autoFastestSelected: Boolean = true,
    val autoSystemProxy: Boolean = true,
    val minimizeToTray: Boolean = true,
) {
    fun effectiveDnsServers(): List<String> = when {
        adBlockEnabled -> DnsPreset.ADGUARD.servers
        dnsPreset == DnsPreset.TUNNELBEAR -> emptyList()
        dnsPreset == DnsPreset.CUSTOM -> parseValidIpv4List(customDns).orEmpty().ifEmpty { DnsPreset.CLOUDFLARE.servers }
        else -> dnsPreset.servers
    }

    companion object {
        const val DEFAULT_PROXY_PORT = 10808

        fun parseValidProxyPort(input: String): Int? {
            val port = input.trim().toIntOrNull() ?: return null
            return port.takeIf { it in 1024..65535 }
        }

        private val STRICT_IPV4_REGEX = Regex(
            "^((25[0-5]|2[0-4]\\d|1\\d\\d|[1-9]?\\d)\\.){3}(25[0-5]|2[0-4]\\d|1\\d\\d|[1-9]?\\d)$"
        )

        fun parseValidIpv4List(input: String): List<String>? {
            val tokens = input.split(',', ' ', '\n').map { it.trim() }.filter { it.isNotEmpty() }
            if (tokens.isEmpty() || tokens.size > 2) return null
            val out = mutableListOf<String>()
            for (token in tokens) {
                if (!STRICT_IPV4_REGEX.matches(token)) return null
                val firstOctet = token.substringBefore('.').toIntOrNull() ?: return null
                if (firstOctet == 0 || firstOctet == 127 || firstOctet >= 224) return null
                val valid = runCatching { InetAddress.getByName(token) is Inet4Address }.getOrDefault(false)
                if (!valid) return null
                if (token !in out) out += token
            }
            return out
        }
    }
}

class SettingsStore private constructor(private val file: File) {
    private val _settings = MutableStateFlow(read())
    val settings: StateFlow<AppSettings> = _settings.asStateFlow()

    private fun read(): AppSettings {
        if (!file.isFile) return AppSettings()
        return runCatching {
            val j = JSONObject(file.readText(Charsets.UTF_8))
            AppSettings(
                onboardingCompleted = j.optBoolean(KEY_ONBOARDED, false),
                bypassRegion = BypassRegion.fromId(j.optString(KEY_BYPASS_REGION, BypassRegion.IRAN.id)),
                language = AppLanguage.fromId(j.optString(KEY_LANGUAGE, AppLanguage.FA.id)),
                themeMode = AppThemeMode.fromId(j.optString(KEY_THEME, AppThemeMode.DARK.id)),
                dnsPreset = DnsPreset.fromId(j.optString(KEY_DNS_PRESET, DnsPreset.CLOUDFLARE.id)),
                customDns = j.optString(KEY_CUSTOM_DNS, ""),
                lanBypass = j.optBoolean(KEY_LAN_BYPASS, true),
                autoReconnect = j.optBoolean(KEY_AUTO_RECONNECT, true),
                dpiBypassEnabled = j.optBoolean(KEY_DPI_BYPASS, false),
                autoConnectBestServer = j.optBoolean(KEY_AUTO_SERVER, true),
                adBlockEnabled = j.optBoolean(KEY_ADBLOCK, false),
                connectionMode = ConnectionMode.fromId(j.optString(KEY_CONNECTION_MODE, ConnectionMode.VPN.id)),
                proxyPort = j.optInt(KEY_PROXY_PORT, AppSettings.DEFAULT_PROXY_PORT)
                    .takeIf { it in 1024..65535 } ?: AppSettings.DEFAULT_PROXY_PORT,
                lastServerFilter = ServerFilter.fromId(j.optString(KEY_LAST_SERVER_FILTER, ServerFilter.ALL.id)),
                sortByFastest = j.optBoolean(KEY_SORT_FASTEST, true),
                onlyReachable = j.optBoolean(KEY_ONLY_REACHABLE, false),
                autoFastestSelected = j.optBoolean(KEY_AUTO_FASTEST_SELECTED, true),
                autoSystemProxy = j.optBoolean(KEY_AUTO_SYSTEM_PROXY, true),
                minimizeToTray = j.optBoolean(KEY_MINIMIZE_TO_TRAY, true),
            )
        }.getOrDefault(AppSettings())
    }

    @Synchronized
    fun update(transform: (AppSettings) -> AppSettings) {
        val next = transform(_settings.value)
        val j = JSONObject().apply {
            put(KEY_ONBOARDED, next.onboardingCompleted)
            put(KEY_BYPASS_REGION, next.bypassRegion.id)
            put(KEY_LANGUAGE, next.language.id)
            put(KEY_THEME, next.themeMode.id)
            put(KEY_DNS_PRESET, next.dnsPreset.id)
            put(KEY_CUSTOM_DNS, next.customDns)
            put(KEY_LAN_BYPASS, next.lanBypass)
            put(KEY_AUTO_RECONNECT, next.autoReconnect)
            put(KEY_DPI_BYPASS, next.dpiBypassEnabled)
            put(KEY_AUTO_SERVER, next.autoConnectBestServer)
            put(KEY_ADBLOCK, next.adBlockEnabled)
            put(KEY_CONNECTION_MODE, next.connectionMode.id)
            put(KEY_PROXY_PORT, next.proxyPort)
            put(KEY_LAST_SERVER_FILTER, next.lastServerFilter.id)
            put(KEY_SORT_FASTEST, next.sortByFastest)
            put(KEY_ONLY_REACHABLE, next.onlyReachable)
            put(KEY_AUTO_FASTEST_SELECTED, next.autoFastestSelected)
            put(KEY_AUTO_SYSTEM_PROXY, next.autoSystemProxy)
            put(KEY_MINIMIZE_TO_TRAY, next.minimizeToTray)
        }
        file.parentFile?.mkdirs()
        val tmp = File(file.parentFile, "${file.name}.tmp")
        tmp.writeText(j.toString(2), Charsets.UTF_8)
        Files.move(tmp.toPath(), file.toPath(), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE)
        _settings.value = next
    }

    companion object {
        private const val KEY_ONBOARDED = "onboarded"
        private const val KEY_BYPASS_REGION = "bypass_region"
        private const val KEY_LANGUAGE = "language"
        private const val KEY_THEME = "theme"
        private const val KEY_DNS_PRESET = "dns_preset"
        private const val KEY_CUSTOM_DNS = "custom_dns"
        private const val KEY_LAN_BYPASS = "lan_bypass"
        private const val KEY_AUTO_RECONNECT = "auto_reconnect"
        private const val KEY_DPI_BYPASS = "dpi_bypass_enabled"
        private const val KEY_AUTO_SERVER = "auto_server"
        private const val KEY_ADBLOCK = "adblock_enabled"
        private const val KEY_CONNECTION_MODE = "connection_mode"
        private const val KEY_PROXY_PORT = "proxy_port"
        private const val KEY_LAST_SERVER_FILTER = "last_server_filter"
        private const val KEY_SORT_FASTEST = "sort_fastest"
        private const val KEY_ONLY_REACHABLE = "only_reachable"
        private const val KEY_AUTO_FASTEST_SELECTED = "auto_fastest_selected"
        private const val KEY_AUTO_SYSTEM_PROXY = "auto_system_proxy"
        private const val KEY_MINIMIZE_TO_TRAY = "minimize_to_tray"

        @Volatile
        private var instance: SettingsStore? = null

        fun get(): SettingsStore =
            instance ?: synchronized(this) {
                instance ?: SettingsStore(File(AppPaths.dataDir(), "settings.json")).also { instance = it }
            }

        internal fun createForTest(file: File): SettingsStore = SettingsStore(file)
    }
}
