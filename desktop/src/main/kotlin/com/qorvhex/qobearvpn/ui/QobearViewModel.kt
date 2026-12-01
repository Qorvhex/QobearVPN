package com.qorvhex.qobearvpn.ui

import com.qorvhex.qobearvpn.core.ConfigArchiveExtractor
import com.qorvhex.qobearvpn.core.OpenVpnLatency
import com.qorvhex.qobearvpn.core.OpenVpnNative
import com.qorvhex.qobearvpn.core.ProfileRuntime
import com.qorvhex.qobearvpn.data.AppSettings
import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.data.LogEntry
import com.qorvhex.qobearvpn.data.QobearCatalog
import com.qorvhex.qobearvpn.data.QobearRepository
import com.qorvhex.qobearvpn.data.SettingsStore
import com.qorvhex.qobearvpn.data.SplitTunnelConfig
import com.qorvhex.qobearvpn.data.SplitTunnelStore
import com.qorvhex.qobearvpn.model.AccountProvider
import com.qorvhex.qobearvpn.model.AppLanguage
import com.qorvhex.qobearvpn.model.AppThemeMode
import com.qorvhex.qobearvpn.model.AuthState
import com.qorvhex.qobearvpn.model.BypassRegion
import com.qorvhex.qobearvpn.model.ConnectionMode
import com.qorvhex.qobearvpn.model.ConnectionPhase
import com.qorvhex.qobearvpn.model.CountryGeoMapper
import com.qorvhex.qobearvpn.model.DnsPreset
import com.qorvhex.qobearvpn.model.OpenVpnConnection
import com.qorvhex.qobearvpn.model.ProbeResult
import com.qorvhex.qobearvpn.model.Profile
import com.qorvhex.qobearvpn.model.ServerFilter
import com.qorvhex.qobearvpn.model.ServerPolicy
import com.qorvhex.qobearvpn.model.SplitTunnelMode
import com.qorvhex.qobearvpn.service.OpenVpnRuntime
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.io.File
import kotlin.system.exitProcess

class QobearViewModel {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val repo = QobearRepository.get()
    private val settingsStore = SettingsStore.get()
    private val splitStore = SplitTunnelStore.get()

    val catalog: StateFlow<QobearCatalog> = repo.data
    val settings: StateFlow<AppSettings> = settingsStore.settings
    val splitConfig: StateFlow<SplitTunnelConfig> = splitStore.config
    val connection: StateFlow<OpenVpnConnection> = OpenVpnRuntime.connection
    val logs: StateFlow<List<LogEntry>> = ConnectionLogStore.logs

    private val _probingIds = MutableStateFlow<Set<String>>(emptySet())
    val probingIds: StateFlow<Set<String>> = _probingIds.asStateFlow()

    private val _probeTotal = MutableStateFlow(0)
    val probeTotal: StateFlow<Int> = _probeTotal.asStateFlow()

    private val _bannerMessage = MutableStateFlow<String?>(null)
    val bannerMessage: StateFlow<String?> = _bannerMessage.asStateFlow()

    private var batchProbeJob: Job? = null
    private var autoPickJob: Job? = null
    private var activeProbeToken: Long = 0L
    private var lastConnectedProbeKey: String? = null

    init {
        scope.launch {
            connection.collect { conn ->
                if (conn.phase == ConnectionPhase.CONNECTED && conn.profileId != null && conn.connectedAt != null) {
                    val key = "${conn.profileId}:${conn.connectedAt}"
                    if (lastConnectedProbeKey != key) {
                        lastConnectedProbeKey = key
                        catalog.value.profiles.firstOrNull { it.id == conn.profileId }?.let { profile ->
                            pingSingle(profile)
                        }
                    }
                }
            }
        }
    }

    fun clearBanner() {
        _bannerMessage.value = null
    }

    fun showBanner(msg: String) {
        _bannerMessage.value = msg
    }

    fun resetStorage() {
        scope.launch(Dispatchers.IO) {
            try {
                repo.resetCorruptStorage()
                _bannerMessage.value = null
            } catch (e: Exception) {
                ConnectionLogStore.append("Vault", "Reset failed: ${e.message}", isError = true)
                _bannerMessage.value = "SAVE_FAILED"
            }
        }
    }

    fun completeOnboarding(
        region: BypassRegion,
        dpiBypassEnabled: Boolean,
        language: AppLanguage,
    ) {
        settingsStore.update {
            it.copy(
                onboardingCompleted = true,
                bypassRegion = region,
                dpiBypassEnabled = dpiBypassEnabled,
                language = language,
            )
        }
    }

    fun saveAccount(
        id: String?,
        provider: AccountProvider,
        username: String,
        password: String,
        onDone: (errorCode: String?) -> Unit,
    ) {
        scope.launch(Dispatchers.IO) {
            val errCode = try {
                val acc = repo.saveAccount(
                    id = id,
                    username = username,
                    password = password,
                    provider = provider,
                    authState = AuthState.UNKNOWN,
                )
                repo.selectAccount(acc.id)
                val err = OpenVpnRuntime.connection.value.error
                if (err == "AUTH_FAILED" || err == "ACCOUNT_REQUIRED" ||
                    err == "PROTON_AUTH_FAILED" || err == "PROTON_ACCOUNT_REQUIRED"
                ) {
                    OpenVpnRuntime.clearError()
                }
                _bannerMessage.value = "ACCOUNT_SAVED"
                null
            } catch (e: Exception) {
                ConnectionLogStore.append("Account", "Save failed: ${e.message}", isError = true)
                _bannerMessage.value = "SAVE_FAILED"
                "SAVE_FAILED"
            }
            withContext(Dispatchers.Main) {
                onDone(errCode)
            }
        }
    }

    fun selectAccount(id: String) {
        scope.launch(Dispatchers.IO) {
            runCatching { repo.selectAccount(id) }.onFailure {
                ConnectionLogStore.append("Account", "Select failed: ${it.message}", isError = true)
                _bannerMessage.value = "SAVE_FAILED"
            }
        }
    }

    fun removeAccount(id: String) {
        scope.launch(Dispatchers.IO) {
            try {
                val conn = OpenVpnRuntime.connection.value
                if (conn.active && conn.accountId == id) {
                    OpenVpnRuntime.disconnect()
                } else if (!conn.active && conn.accountId == id && conn.error != null) {
                    OpenVpnRuntime.clearError()
                }
                repo.removeAccount(id)
            } catch (e: Exception) {
                ConnectionLogStore.append("Account", "Remove failed: ${e.message}", isError = true)
                _bannerMessage.value = "SAVE_FAILED"
            }
        }
    }

    fun setBypassRegion(region: BypassRegion) = settingsStore.update { it.copy(bypassRegion = region) }
    fun setLanguage(language: AppLanguage) = settingsStore.update { it.copy(language = language) }
    fun setThemeMode(mode: AppThemeMode) = settingsStore.update { it.copy(themeMode = mode) }
    fun setDns(preset: DnsPreset, customDns: String = settings.value.customDns) =
        settingsStore.update { it.copy(dnsPreset = preset, customDns = customDns) }
    fun setLanBypass(enabled: Boolean) = settingsStore.update { it.copy(lanBypass = enabled) }
    fun setAutoReconnect(enabled: Boolean) = settingsStore.update { it.copy(autoReconnect = enabled) }
    fun setDpiBypassEnabled(enabled: Boolean) = settingsStore.update { it.copy(dpiBypassEnabled = enabled) }
    fun setAdBlockEnabled(enabled: Boolean) = settingsStore.update { it.copy(adBlockEnabled = enabled) }
    fun setConnectionMode(mode: ConnectionMode) = settingsStore.update { it.copy(connectionMode = mode) }
    fun setProxyPort(port: Int) {
        if (port in 1024..65535) settingsStore.update { it.copy(proxyPort = port) }
    }
    fun setAutoSystemProxy(enabled: Boolean) = settingsStore.update { it.copy(autoSystemProxy = enabled) }
    fun setMinimizeToTray(enabled: Boolean) = settingsStore.update { it.copy(minimizeToTray = enabled) }
    fun setLastServerFilter(filter: ServerFilter) = settingsStore.update { it.copy(lastServerFilter = filter) }
    fun setSortByFastest(enabled: Boolean) = settingsStore.update { it.copy(sortByFastest = enabled) }
    fun setOnlyReachable(enabled: Boolean) = settingsStore.update { it.copy(onlyReachable = enabled) }

    fun selectProfile(profileId: String, clearAutoFastest: Boolean = true) {
        if (clearAutoFastest) {
            settingsStore.update { it.copy(autoFastestSelected = false) }
        }
        scope.launch(Dispatchers.IO) {
            runCatching { repo.selectProfile(profileId) }.onFailure {
                ConnectionLogStore.append("Profiles", "Select failed: ${it.message}", isError = true)
                _bannerMessage.value = "SAVE_FAILED"
            }
        }
    }

    fun toggleFavorite(profileId: String) {
        scope.launch(Dispatchers.IO) {
            runCatching { repo.updateProfile(profileId) { it.copy(favorite = !it.favorite) } }.onFailure {
                ConnectionLogStore.append("Profiles", "Toggle favorite failed: ${it.message}", isError = true)
                _bannerMessage.value = "SAVE_FAILED"
            }
        }
    }

    fun removeCustomProfile(profileId: String) = removeCustomProfiles(setOf(profileId))

    fun removeCustomProfiles(profileIds: Set<String>) {
        if (profileIds.isEmpty()) return
        scope.launch(Dispatchers.IO) {
            try {
                val conn = OpenVpnRuntime.connection.value
                if (conn.active && conn.profileId in profileIds) {
                    OpenVpnRuntime.disconnect()
                } else if (!conn.active && conn.profileId in profileIds && conn.error != null) {
                    OpenVpnRuntime.clearError()
                }
                profileIds.forEach { OpenVpnRuntime.clearTransientProfileCredentials(it) }
                repo.removeCustomProfiles(profileIds)
                if (profileIds.size > 1) {
                    _bannerMessage.value = "DELETED_CUSTOM:${profileIds.size}"
                }
            } catch (e: Exception) {
                ConnectionLogStore.append("Profiles", "Remove custom profile failed: ${e.message}", isError = true)
                _bannerMessage.value = "SAVE_FAILED"
            }
        }
    }

    fun saveCustomProfileCredentials(
        profileId: String,
        username: String,
        password: String,
        onSaved: () -> Unit,
    ) {
        scope.launch(Dispatchers.IO) {
            val saved = try {
                repo.saveProfileCredentials(profileId, username, password)
                true
            } catch (e: Exception) {
                ConnectionLogStore.append("Vault", "Save custom creds failed: ${e.message}", isError = true)
                _bannerMessage.value = "SAVE_FAILED"
                false
            }
            if (saved) {
                withContext(Dispatchers.Main) { onSaved() }
            }
        }
    }

    fun pingSingle(profile: Profile) {
        if (profile.id in _probingIds.value) return
        val currentSettings = settings.value
        val region = currentSettings.bypassRegion
        val dpi = currentSettings.dpiBypassEnabled
        val tokenAtStart = activeProbeToken
        _probingIds.update { it + profile.id }
        scope.launch(Dispatchers.IO) {
            try {
                val res = withTimeoutOrNull(8_500L) {
                    OpenVpnLatency.measure(profile, region, dpi)
                } ?: ProbeResult(null, System.currentTimeMillis(), "TIMEOUT", "NO_RESPONSE")
                runCatching { repo.updateProfile(profile.id) { it.copy(probe = res) } }
            } finally {
                if (activeProbeToken == tokenAtStart) {
                    _probingIds.update { it - profile.id }
                }
            }
        }
    }

    fun pingAll() {
        if (batchProbeJob?.isActive == true || autoPickJob?.isActive == true) {
            cancelProbes()
            return
        }
        val profiles = catalog.value.profiles
        if (profiles.isEmpty()) return
        val currentSettings = settings.value
        val region = currentSettings.bypassRegion
        val dpi = currentSettings.dpiBypassEnabled
        val ownIds = profiles.map { it.id }.toSet()
        val token = ++activeProbeToken
        _probingIds.value = ownIds
        _probeTotal.value = profiles.size

        batchProbeJob = scope.launch {
            val semaphore = Semaphore(12)
            try {
                coroutineScope {
                    profiles.map { profile ->
                        launch(Dispatchers.IO) {
                            semaphore.withPermit {
                                val res = withTimeoutOrNull(8_500L) {
                                    OpenVpnLatency.measure(profile, region, dpi)
                                } ?: ProbeResult(null, System.currentTimeMillis(), "TIMEOUT", "NO_RESPONSE")
                                repo.updateProfileProbeInMemory(profile.id, res)
                                if (activeProbeToken == token) {
                                    _probingIds.update { it - profile.id }
                                }
                            }
                        }
                    }.joinAll()
                }
            } catch (_: CancellationException) {
            } catch (e: Exception) {
                ConnectionLogStore.append("Probe", "Batch probe error: ${e.message}", isError = true)
                _bannerMessage.value = "PROBE_FAILED"
            } finally {
                withContext(NonCancellable + Dispatchers.IO) {
                    runCatching { repo.persistCatalog() }
                }
                if (activeProbeToken == token) {
                    _probingIds.update { it - ownIds }
                    if (_probingIds.value.isEmpty()) _probeTotal.value = 0
                }
            }
        }
    }

    fun cancelProbes() {
        activeProbeToken++
        batchProbeJob?.cancel()
        autoPickJob?.cancel()
        _probingIds.value = emptySet()
        _probeTotal.value = 0
    }

    fun connectProfile(profile: Profile, preserveAutoFastest: Boolean = false) {
        cancelProbes()
        val data = catalog.value
        val liveProfile = data.profiles.firstOrNull { it.id == profile.id } ?: profile
        val accountId = OpenVpnRuntime.resolveAccountId(
            liveProfile,
            data.activeAccountId,
            data.activeProtonAccountId,
        ) ?: run {
            _bannerMessage.value = when {
                ProfileRuntime.isTunnelBear(liveProfile) -> "ACCOUNT_REQUIRED"
                ProfileRuntime.isProton(liveProfile) -> "PROTON_ACCOUNT_REQUIRED"
                else -> "CUSTOM_AUTH_FAILED"
            }
            return
        }
        if (!preserveAutoFastest) {
            settingsStore.update { it.copy(autoFastestSelected = false) }
        }
        scope.launch(Dispatchers.IO) {
            runCatching { repo.selectProfile(liveProfile.id) }
        }
        if (!OpenVpnRuntime.connect(liveProfile.id, accountId)) {
            OpenVpnRuntime.clearTransientProfileCredentials(liveProfile.id)
        }
    }

    fun connectAutoBest(
        onNeedCustomAuth: (Profile) -> Unit = {},
        onNeedTunnelBearAccount: () -> Unit = {},
    ) {
        if (autoPickJob?.isActive == true) {
            cancelProbes()
            return
        }
        val data = catalog.value
        val candidatePool = data.profiles.filter { profile ->
            OpenVpnRuntime.resolveAccountId(profile, data.activeAccountId, data.activeProtonAccountId) != null
        }
        if (candidatePool.isEmpty()) {
            _bannerMessage.value = when {
                data.profiles.isEmpty() -> "NO_PROFILES"
                data.activeAccountId == null && data.activeProtonAccountId != null -> "ACCOUNT_REQUIRED"
                data.activeProtonAccountId == null && data.profiles.any { ProfileRuntime.isProton(it) } &&
                    data.profiles.none { ProfileRuntime.isTunnelBear(it) } -> "PROTON_ACCOUNT_REQUIRED"
                else -> "ACCOUNT_REQUIRED"
            }
            if (data.profiles.isNotEmpty()) onNeedTunnelBearAccount()
            return
        }
        settingsStore.update { it.copy(autoFastestSelected = true) }

        batchProbeJob?.cancel()
        val diverseProton = candidatePool
            .filter { ProfileRuntime.isProton(it) }
            .groupBy { CountryGeoMapper.resolve(it).isoCode ?: it.name }
            .values
            .flatMap { it.take(2) }
        val tunnelBearList = candidatePool.filter { ProfileRuntime.isTunnelBear(it) }
        val interleaved = buildList {
            val maxLen = maxOf(tunnelBearList.size, diverseProton.size)
            for (i in 0 until maxLen) {
                if (i < tunnelBearList.size) add(tunnelBearList[i])
                if (i < diverseProton.size) add(diverseProton[i])
            }
        }
        val allCandidates = (
            candidatePool.filter { it.favorite } +
                candidatePool.filter { it.isCustom } +
                interleaved +
                candidatePool
            ).distinctBy { it.id }

        val currentSettings = settings.value
        val region = currentSettings.bypassRegion
        val dpi = currentSettings.dpiBypassEnabled
        val ownIds = allCandidates.map { it.id }.toSet()
        val token = ++activeProbeToken
        _probingIds.value = ownIds
        _probeTotal.value = allCandidates.size

        autoPickJob = scope.launch {
            try {
                val firstFive = ServerPolicy.collectFirstReachable(
                    candidates = allCandidates,
                    targetCount = AUTO_BEST_TARGET_COUNT,
                    concurrency = 16,
                    probe = { profile ->
                        withTimeoutOrNull(8_500L) {
                            OpenVpnLatency.measure(profile, region, dpi)
                        } ?: ProbeResult(null, System.currentTimeMillis(), "TIMEOUT", "NO_RESPONSE")
                    },
                    onEachResult = { profile, res ->
                        repo.updateProfileProbeInMemory(profile.id, res)
                        if (activeProbeToken == token) {
                            _probingIds.update { it - profile.id }
                        }
                    },
                )
                val chosen = firstFive
                    .minByOrNull { (_, probe) -> probe.millis ?: Long.MAX_VALUE }
                    ?.first
                if (chosen != null) {
                    selectProfile(chosen.id, clearAutoFastest = false)
                    val resolvedAcc = OpenVpnRuntime.resolveAccountId(
                        chosen,
                        catalog.value.activeAccountId,
                        catalog.value.activeProtonAccountId,
                    )
                    when {
                        resolvedAcc != null -> connectProfile(chosen, preserveAutoFastest = true)
                        !ProfileRuntime.isTunnelBear(chosen) && !ProfileRuntime.isProton(chosen) ->
                            onNeedCustomAuth(chosen)
                        else -> {
                            _bannerMessage.value = if (ProfileRuntime.isProton(chosen)) "PROTON_ACCOUNT_REQUIRED" else "ACCOUNT_REQUIRED"
                            onNeedTunnelBearAccount()
                        }
                    }
                } else {
                    _bannerMessage.value = "AUTO_PROBE_FAILED"
                }
            } catch (_: CancellationException) {
            } catch (e: Exception) {
                ConnectionLogStore.append("Probe", "Auto-pick probe error: ${e.message}", isError = true)
                _bannerMessage.value = "AUTO_PROBE_FAILED"
            } finally {
                withContext(NonCancellable + Dispatchers.IO) {
                    runCatching { repo.persistCatalog() }
                }
                if (activeProbeToken == token) {
                    _probingIds.update { it - ownIds }
                    if (_probingIds.value.isEmpty()) _probeTotal.value = 0
                }
            }
        }
    }

    fun importOvpnFiles(selectedFiles: List<File>) {
        if (selectedFiles.isEmpty()) return
        scope.launch(Dispatchers.IO) {
            try {
                require(selectedFiles.size <= ConfigArchiveExtractor.MAX_SELECTED_ITEMS)
                var totalRawBytes = 0L
                val rawInputs = selectedFiles.map { file ->
                    totalRawBytes += file.length()
                    require(totalRawBytes <= ConfigArchiveExtractor.MAX_TOTAL_BYTES) { "Import size limit exceeded" }
                    file.name to file.readBytes()
                }
                val files = ConfigArchiveExtractor.collectFromInputs(rawInputs)
                val summary = repo.importFiles(files)
                _bannerMessage.value = when {
                    summary.errors.isNotEmpty() -> "IMPORT_ERROR:${summary.errors.first()}"
                    summary.imported > 0 -> "IMPORTED:${summary.imported}"
                    summary.duplicates > 0 -> "IMPORT_DUPLICATE:${summary.duplicates}"
                    else -> "IMPORT_ERROR:No valid .ovpn profile found"
                }
            } catch (e: Exception) {
                _bannerMessage.value = "IMPORT_ERROR:${e.message ?: "Invalid file"}"
            }
        }
    }

    fun applySplitTunnelConfig(mode: SplitTunnelMode, rules: Set<String>) {
        splitStore.save(mode, rules)
        val conn = connection.value
        val activeProfile = conn.profileId
        val activeAccount = conn.accountId
        if (conn.active && activeProfile != null && activeAccount != null) {
            val started = OpenVpnRuntime.connect(activeProfile, activeAccount)
            _bannerMessage.value = if (started) "SPLIT_SAVED_RECONNECTED" else "SAVE_FAILED"
        } else {
            _bannerMessage.value = "SPLIT_SAVED"
        }
    }

    fun relaunchAsAdmin() {
        if (OpenVpnNative.available() && OpenVpnNative.relaunchElevated()) {
            OpenVpnRuntime.shutdown()
            exitProcess(0)
        } else {
            _bannerMessage.value = "ELEVATION_REQUIRED"
        }
    }

    companion object {
        private const val AUTO_BEST_TARGET_COUNT = 5
    }
}
