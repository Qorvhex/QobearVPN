package com.qorvhex.qobearvpn.service

import com.qorvhex.qobearvpn.core.GeoBypassRouter
import com.qorvhex.qobearvpn.core.LocalProxyServer
import com.qorvhex.qobearvpn.core.OpenVpnExitProbe
import com.qorvhex.qobearvpn.core.OpenVpnLatency
import com.qorvhex.qobearvpn.core.OpenVpnNative
import com.qorvhex.qobearvpn.core.ProfileRuntime
import com.qorvhex.qobearvpn.core.ResolvedSplitRules
import com.qorvhex.qobearvpn.core.SplitBypassRelay
import com.qorvhex.qobearvpn.core.WindowsTunnelRouter
import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.data.QobearRepository
import com.qorvhex.qobearvpn.data.SettingsStore
import com.qorvhex.qobearvpn.data.SplitTunnelStore
import com.qorvhex.qobearvpn.model.AccountProvider
import com.qorvhex.qobearvpn.model.AuthState
import com.qorvhex.qobearvpn.model.BypassRegion
import com.qorvhex.qobearvpn.model.ConnectionMode
import com.qorvhex.qobearvpn.model.ConnectionPhase
import com.qorvhex.qobearvpn.model.OpenVpnConnection
import com.qorvhex.qobearvpn.model.Profile
import com.qorvhex.qobearvpn.model.RelayProfile
import com.qorvhex.qobearvpn.model.ServerPolicy
import com.qorvhex.qobearvpn.model.SplitTunnelMode
import com.qorvhex.qobearvpn.model.TrafficSample
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import java.net.Inet4Address
import java.net.InetAddress
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

object OpenVpnRuntime {
    private const val TAG = "OpenVpnRuntime"
    private const val STOP_GRACE_MS = 5_000L
    private const val CONNECT_DEADLINE_MS = 55_000L

    internal val mutable = MutableStateFlow(OpenVpnConnection())
    val connection: StateFlow<OpenVpnConnection> = mutable.asStateFlow()

    const val SELF_CREDENTIAL = "@profile"
    const val CUSTOM_PROFILE_CREDENTIAL = "@custom"

    private val transientCredentials = ConcurrentHashMap<String, Pair<String, String>>()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val commands = Channel<Command>(Channel.UNLIMITED)

    private var runningJob: Job? = null

    @Volatile
    private var activeSession: Session? = null

    @Volatile
    private var appliedSystemProxy = false

    @Volatile
    private var networkWatcherJob: Job? = null

    private val repo by lazy { QobearRepository.get() }
    private val settingsStore by lazy { SettingsStore.get() }
    private val splitStore by lazy { SplitTunnelStore.get() }

    private data class Command(
        val profileId: String? = null,
        val accountId: String? = null,
        val forceFallbackRelay: Boolean = false,
        val preserveError: Boolean = false,
        val finished: Session? = null,
        val deadlineExpired: Session? = null,
    )

    init {
        scope.launch {
            for (cmd in commands) {
                val expired = cmd.deadlineExpired
                if (expired != null) {
                    if (activeSession !== expired) continue
                    expired.timeOut()
                    val stoppedCleanly = withTimeoutOrNull(STOP_GRACE_MS) {
                        runningJob?.join()
                        true
                    } == true
                    if (!stoppedCleanly) expired.abandon()
                    runningJob = null
                    activeSession = null
                    handleSessionFinished(expired, forceErrorIfNoFallback = "CONNECT_DEADLINE")
                    continue
                }

                val finished = cmd.finished
                if (finished != null) {
                    if (activeSession !== finished) continue
                    runningJob?.join()
                    runningJob = null
                    activeSession = null
                    handleSessionFinished(finished, forceErrorIfNoFallback = null)
                    continue
                }

                val prevProfileId = activeSession?.profileId
                activeSession?.userStop()
                val stoppedCleanly = withTimeoutOrNull(STOP_GRACE_MS) {
                    runningJob?.join()
                    true
                } == true

                if (!stoppedCleanly) {
                    activeSession?.abandon()
                    mutable.update {
                        OpenVpnConnection(bypassRegion = settingsStore.settings.value.bypassRegion)
                    }
                }
                runningJob = null
                activeSession = null
                if (prevProfileId != null && prevProfileId != cmd.profileId) {
                    clearTransientProfileCredentials(prevProfileId)
                }

                if (cmd.profileId == null || cmd.accountId == null) {
                    clearAllTransientProfileCredentials()
                    restoreSystemProxyIfApplied()
                    if (!cmd.preserveError) {
                        mutable.update {
                            OpenVpnConnection(bypassRegion = settingsStore.settings.value.bypassRegion)
                        }
                    }
                    continue
                }

                startSession(cmd)
            }
        }
        startPhysicalNetworkWatcher()
    }

    fun setTransientProfileCredentials(profileId: String, username: String, password: String) {
        transientCredentials[profileId] = username to password
    }

    fun transientProfileCredentials(profileId: String): Pair<String, String>? =
        transientCredentials[profileId]

    fun hasTransientProfileCredentials(profileId: String): Boolean =
        transientCredentials.containsKey(profileId)

    fun clearTransientProfileCredentials(profileId: String) {
        transientCredentials.remove(profileId)
    }

    fun clearAllTransientProfileCredentials() {
        transientCredentials.clear()
    }

    fun resolveAccountId(
        profile: Profile,
        activeTunnelBearAccountId: String?,
        activeProtonAccountId: String?,
    ): String? {
        val isTb = ProfileRuntime.isTunnelBear(profile)
        val isProton = ProfileRuntime.isProton(profile)
        return when {
            isTb -> activeTunnelBearAccountId
            isProton -> activeProtonAccountId
            profile.selfContained -> SELF_CREDENTIAL
            profile.hasSavedCredentials || hasTransientProfileCredentials(profile.id) -> CUSTOM_PROFILE_CREDENTIAL
            else -> null
        }
    }

    fun connect(profileId: String, accountId: String): Boolean {
        if (!OpenVpnNative.available()) {
            mutable.update {
                OpenVpnConnection(
                    phase = ConnectionPhase.ERROR,
                    profileId = profileId,
                    accountId = accountId,
                    bypassRegion = settingsStore.settings.value.bypassRegion,
                    error = "CORE_UNAVAILABLE",
                )
            }
            return false
        }
        if (!OpenVpnNative.isElevated()) {
            mutable.update {
                OpenVpnConnection(
                    phase = ConnectionPhase.ERROR,
                    profileId = profileId,
                    accountId = accountId,
                    bypassRegion = settingsStore.settings.value.bypassRegion,
                    error = "ELEVATION_REQUIRED",
                )
            }
            return false
        }
        if (!connection.value.active) {
            mutable.update {
                OpenVpnConnection(
                    phase = ConnectionPhase.CONNECTING,
                    profileId = profileId,
                    accountId = accountId,
                    bypassRegion = settingsStore.settings.value.bypassRegion,
                )
            }
        }
        commands.trySend(Command(profileId, accountId))
        return true
    }

    fun disconnect(): Boolean {
        if (!connection.value.active) {
            restoreSystemProxyIfApplied()
            return true
        }
        activeSession?.userStop()
        commands.trySend(Command())
        return true
    }

    fun shutdown() {
        networkWatcherJob?.cancel()
        activeSession?.userStop()
        restoreSystemProxyIfApplied()
        commands.trySend(Command())
    }

    fun clearError() {
        mutable.update { current ->
            if (!current.active) OpenVpnConnection(bypassRegion = current.bypassRegion) else current
        }
    }

    fun switchToFastest(): Boolean {
        val catalog = repo.data.value
        val candidatePool = catalog.profiles.filter { p ->
            resolveAccountId(p, catalog.activeAccountId, catalog.activeProtonAccountId) != null
        }
        val best = ServerPolicy.fastest(candidatePool, System.currentTimeMillis(), allowStale = true)
            ?: candidatePool.firstOrNull { it.id == catalog.selectedProfileId }
            ?: candidatePool.firstOrNull()
            ?: return false
        val accountId = resolveAccountId(best, catalog.activeAccountId, catalog.activeProtonAccountId)
            ?: return false
        runCatching { repo.selectProfile(best.id) }
        return connect(best.id, accountId)
    }

    private fun handleSessionFinished(finished: Session, forceErrorIfNoFallback: String?) {
        if (finished.accountId == CUSTOM_PROFILE_CREDENTIAL) {
            clearTransientProfileCredentials(finished.profileId)
        }
        restoreSystemProxyIfApplied()
        val settings = settingsStore.settings.value
        val terminal = finished.terminalError ?: forceErrorIfNoFallback
        if (forceErrorIfNoFallback != null || terminal != null) {
            val shouldReportError = !finished.userStopped || finished.timedOut
            mutable.update { current ->
                OpenVpnConnection(
                    phase = if (shouldReportError && terminal != null) ConnectionPhase.ERROR else ConnectionPhase.DISCONNECTED,
                    profileId = current.profileId,
                    accountId = current.accountId,
                    bypassRegion = settings.bypassRegion,
                    error = if (shouldReportError) terminal else null,
                )
            }
        }
    }

    private fun startSession(cmd: Command) {
        val profileId = cmd.profileId ?: return
        val accountId = cmd.accountId ?: return
        val profile = repo.data.value.profiles.firstOrNull { it.id == profileId }
        val settings = settingsStore.settings.value
        val region = settings.bypassRegion
        val dpiEnabled = settings.dpiBypassEnabled
        val allowRelay = profile?.let { ProfileRuntime.supportsTcpRelay(it) } ?: false
        val relayProfile = if (allowRelay) region.effectiveDpiRelay(dpiEnabled || cmd.forceFallbackRelay) else null

        val newSession = Session(
            profileId = profileId,
            accountId = accountId,
            bypassRegion = region,
            connectionMode = settings.connectionMode,
            proxyPort = settings.proxyPort,
            autoSystemProxy = settings.autoSystemProxy,
            relayProfile = relayProfile,
            supportsTcpRelay = allowRelay,
        )
        activeSession = newSession
        mutable.update {
            OpenVpnConnection(
                phase = ConnectionPhase.CONNECTING,
                profileId = profileId,
                accountId = accountId,
                bypassRegion = region,
                connectionMode = settings.connectionMode,
                proxyPort = settings.proxyPort,
                detail = if (relayProfile != null) "DPI_RELAY" else "DIRECT",
            )
        }

        runningJob = scope.launch(Dispatchers.IO) { newSession.run() }

        scope.launch {
            delay(CONNECT_DEADLINE_MS)
            if (activeSession === newSession &&
                connection.value.phase != ConnectionPhase.CONNECTED &&
                connection.value.connectedAt == null
            ) {
                commands.trySend(Command(deadlineExpired = newSession))
            }
        }
    }

    private fun startPhysicalNetworkWatcher() {
        networkWatcherJob = scope.launch(Dispatchers.IO) {
            var lastPhysIf = if (OpenVpnNative.available()) OpenVpnNative.getPhysicalInterfaceIndex() else 0
            while (isActive) {
                delay(3_000L)
                if (!OpenVpnNative.available()) continue
                val currentPhysIf = OpenVpnNative.getPhysicalInterfaceIndex()
                if (lastPhysIf > 0 && currentPhysIf > 0 && currentPhysIf != lastPhysIf) {
                    val conn = connection.value
                    if (conn.phase == ConnectionPhase.CONNECTED &&
                        settingsStore.settings.value.autoReconnect &&
                        activeSession?.userStopped != true &&
                        conn.profileId != null &&
                        conn.accountId != null
                    ) {
                        ConnectionLogStore.append(TAG, "Physical interface changed ($lastPhysIf -> $currentPhysIf); reconnecting")
                        commands.trySend(Command(conn.profileId, conn.accountId))
                    }
                }
                if (currentPhysIf > 0) lastPhysIf = currentPhysIf
            }
        }
    }

    private fun restoreSystemProxyIfApplied() {
        if (appliedSystemProxy) {
            appliedSystemProxy = false
            if (OpenVpnNative.available()) {
                runCatching { OpenVpnNative.setWindowsSystemProxy(false, "") }
            }
        }
    }

    class Session(
        val profileId: String,
        val accountId: String,
        val bypassRegion: BypassRegion,
        val connectionMode: ConnectionMode,
        val proxyPort: Int,
        val autoSystemProxy: Boolean,
        private val relayProfile: RelayProfile?,
        val supportsTcpRelay: Boolean,
    ) {
        private val stopped = AtomicBoolean(false)
        private val userStoppedFlag = AtomicBoolean(false)
        val userStopped: Boolean get() = userStoppedFlag.get()

        @Volatile
        var terminalError: String? = null
            private set

        @Volatile
        var timedOut = false
            private set

        private val nativeHandle = AtomicLong(0L)

        @Volatile
        private var relay: SplitBypassRelay? = null

        @Volatile
        private var localProxy: LocalProxyServer? = null

        @Volatile
        private var tunnelRouter: WindowsTunnelRouter? = null

        private var activeDnsServers: List<String> = listOf("1.1.1.1", "1.0.0.1")

        private var lastTrafficTickMs = 0L
        private var lastRxBytes = 0L
        private var lastTxBytes = 0L

        private val verifyGeneration = AtomicInteger(0)

        @Volatile
        private var verifyJob: Job? = null

        fun timeOut() {
            timedOut = true
            if (terminalError == null) terminalError = "CONNECT_DEADLINE"
            stopNative()
        }

        fun userStop() {
            userStoppedFlag.set(true)
            stopNative()
        }

        private fun stopNative() {
            stopped.set(true)
            verifyJob?.cancel()
            if (activeSession === this && connection.value.active) {
                mutable.update { it.copy(phase = ConnectionPhase.DISCONNECTING) }
            }
            nativeHandle.get().takeIf { it != 0L }?.let { runCatching { OpenVpnNative.stop(it) } }
        }

        fun abandon() {
            stopped.set(true)
            verifyJob?.cancel()
            nativeHandle.get().takeIf { it != 0L }?.let { runCatching { OpenVpnNative.stop(it) } }
            relay?.let { r -> relay = null; runCatching { r.close() } }
            localProxy?.let { p -> localProxy = null; runCatching { p.close() } }
            tunnelRouter = null
            restoreSystemProxyIfApplied()
        }

        suspend fun run() {
            try {
                val catalog = repo.data.value
                val profile = catalog.profiles.firstOrNull { it.id == profileId }
                    ?: run { terminalError = "PROFILE_NOT_FOUND"; return }

                val isTb = ProfileRuntime.isTunnelBear(profile)
                val isProton = ProfileRuntime.isProton(profile)
                val useSelf = profile.selfContained && !isTb && !isProton
                val useCustom = !isTb && !isProton && !useSelf && accountId == CUSTOM_PROFILE_CREDENTIAL
                if (!isTb && !isProton && !useSelf && !useCustom) {
                    terminalError = "ACCOUNT_REQUIRED"
                    return
                }
                val customCreds = if (useCustom) {
                    transientProfileCredentials(profileId) ?: repo.profileCredentials(profileId)
                } else {
                    null
                }
                if (useCustom && customCreds == null) {
                    runCatching { repo.clearProfileCredentials(profileId) }
                    terminalError = "CUSTOM_AUTH_FAILED"
                    return
                }
                val account = if (useSelf || useCustom) {
                    null
                } else {
                    catalog.accounts.firstOrNull { acc ->
                        acc.id == accountId &&
                            ((isTb && acc.provider == AccountProvider.TUNNELBEAR) ||
                                (isProton && acc.provider == AccountProvider.PROTON))
                    }
                }
                if (!useSelf && !useCustom && account == null) {
                    terminalError = if (isProton) "PROTON_ACCOUNT_REQUIRED" else "ACCOUNT_REQUIRED"
                    return
                }
                if (!OpenVpnNative.available()) {
                    terminalError = "CORE_UNAVAILABLE"
                    return
                }

                val own = profile.ownCredentials
                val (username, password) = when {
                    useSelf -> own?.first.orEmpty() to own?.second.orEmpty()
                    useCustom -> customCreds!!
                    else -> account!!.username to repo.password(accountId)
                }

                val settings = settingsStore.settings.value
                val dnsServers = settings.effectiveDnsServers()
                activeDnsServers = dnsServers.ifEmpty { listOf("1.1.1.1", "1.0.0.1") }

                val validation = OpenVpnNative.evaluate(
                    ProfileRuntime.effective(profile, forceTcp = isTb, customDns = dnsServers)
                )
                if (validation.isNotEmpty()) {
                    terminalError = validation
                    return
                }
                if (stopped.get()) return

                val splitConfig = splitStore.config.value
                val resolvedSplit: ResolvedSplitRules = GeoBypassRouter.parseSplitRules(
                    splitConfig.rules,
                    resolveDomains = (connectionMode == ConnectionMode.VPN),
                )
                val countryCidrs = GeoBypassRouter.loadCountryCidrs(bypassRegion)
                val bypassCidrs = if (connectionMode == ConnectionMode.PROXY) {
                    emptyList()
                } else {
                    val extra = if (splitConfig.mode == SplitTunnelMode.EXCLUDE) resolvedSplit.cidrs else emptyList()
                    GeoBypassRouter.buildBypassCidrs(
                        countryCidrs = countryCidrs,
                        lanBypass = settings.lanBypass,
                        extraCidrs = extra,
                    ).map { it.format() }
                }

                val rawHosts = (profile.probe?.healthy.orEmpty() + OpenVpnLatency.candidates(profile))
                    .distinct()
                    .ifEmpty { listOf(profile.remotes.first().host) }
                val resolvedIps = rawHosts.flatMap { h ->
                    runCatching {
                        InetAddress.getAllByName(h).filterIsInstance<Inet4Address>().mapNotNull { it.hostAddress }
                    }.getOrDefault(emptyList())
                }.distinct().ifEmpty { rawHosts }

                if (stopped.get()) return

                val physIfAtStart = OpenVpnNative.getPhysicalInterfaceIndex()
                val baseConfig = if (relayProfile != null && supportsTcpRelay) {
                    val endpoints = if (isTb) {
                        resolvedIps.map { ip -> ip to ProfileRuntime.TUNNELBEAR_TCP_PORT }
                    } else {
                        profile.remotes.flatMap { rem ->
                            val remIps = runCatching {
                                InetAddress.getAllByName(rem.host)
                                    .filterIsInstance<Inet4Address>()
                                    .mapNotNull { it.hostAddress }
                            }.getOrDefault(emptyList()).ifEmpty { resolvedIps }
                            remIps.map { ip -> ip to rem.port }
                        }.distinct()
                    }
                    val splitRelay = SplitBypassRelay(
                        endpoints = endpoints,
                        profile = relayProfile,
                        physIfIndexProvider = { physIfAtStart },
                    )
                    relay = splitRelay
                    splitRelay.start()
                    ProfileRuntime.effective(
                        profile = profile,
                        forceTcp = true,
                        relayPort = splitRelay.localPort,
                        customDns = dnsServers,
                    )
                } else {
                    ProfileRuntime.effective(
                        profile = profile,
                        forceTcp = isTb,
                        relayPort = null,
                        customDns = dnsServers,
                    )
                }

                val effectiveConfig = buildWindowsEffectiveConfig(
                    baseConfig = baseConfig,
                    proxyMode = (connectionMode == ConnectionMode.PROXY),
                    splitMode = splitConfig.mode,
                    resolvedSplit = resolvedSplit,
                )

                if (stopped.get()) return

                if (connectionMode == ConnectionMode.PROXY) {
                    try {
                        val proxy = LocalProxyServer(
                            port = proxyPort,
                            routerProvider = { tunnelRouter },
                            adBlockEnabledProvider = { settingsStore.settings.value.adBlockEnabled },
                            bypassMatcherProvider = {
                                val mode = splitStore.config.value.mode
                                if (mode == SplitTunnelMode.ALL) {
                                    null
                                } else {
                                    val rules = GeoBypassRouter.parseSplitRules(splitStore.config.value.rules, resolveDomains = false)
                                    val matcher: (String, Inet4Address?) -> Boolean = { host, ip ->
                                        rules.matchesHostOrIp(host, ip)
                                    }
                                    matcher
                                }
                            },
                            splitModeProvider = { splitStore.config.value.mode },
                        )
                        localProxy = proxy
                        proxy.start()
                    } catch (e: Exception) {
                        ConnectionLogStore.append(TAG, "Failed starting local proxy on port $proxyPort: ${e.message}", isError = true)
                        terminalError = "PROXY_BIND_FAILED"
                        return
                    }
                }

                val handle = OpenVpnNative.create()
                check(handle != 0L)
                nativeHandle.set(handle)
                if (stopped.get()) OpenVpnNative.stop(handle)

                ConnectionLogStore.append(
                    TAG,
                    "Starting Windows OpenVPN 3 session (${bypassRegion.id}, mode=${connectionMode.id}, bypassRoutes=${bypassCidrs.size})"
                )
                val err = OpenVpnNative.runWindows(
                    handle = handle,
                    configText = effectiveConfig,
                    username = username,
                    password = password,
                    proxyMode = (connectionMode == ConnectionMode.PROXY),
                    bypassCidrs = bypassCidrs.toTypedArray(),
                    callback = this,
                )
                if (err == "CREDENTIALS_REJECTED") {
                    markAuthRejected()
                }
                if (terminalError == null && err.isNotEmpty()) terminalError = err
            } catch (_: CancellationException) {
                stopNative()
            } catch (e: Exception) {
                ConnectionLogStore.append(TAG, "Session failure: ${e.message ?: "unknown"}", isError = true)
                if (terminalError == null) terminalError = "CONNECTION_FAILED"
            } catch (_: LinkageError) {
                terminalError = "CORE_UNAVAILABLE"
            } finally {
                verifyJob?.cancel()
                relay?.let { r -> relay = null; runCatching { r.close() } }
                localProxy?.let { p -> localProxy = null; runCatching { p.close() } }
                tunnelRouter = null
                restoreSystemProxyIfApplied()
                nativeHandle.getAndSet(0L).takeIf { it != 0L }?.let { OpenVpnNative.release(it) }

                if (activeSession === this) {
                    if (accountId == CUSTOM_PROFILE_CREDENTIAL) {
                        clearTransientProfileCredentials(profileId)
                    }
                    val nextPhase = if (terminalError != null && (!userStoppedFlag.get() || timedOut)) {
                        ConnectionPhase.ERROR
                    } else {
                        ConnectionPhase.DISCONNECTED
                    }
                    mutable.update { current ->
                        current.copy(
                            phase = nextPhase,
                            rxSpeedBps = 0L,
                            txSpeedBps = 0L,
                            error = if (nextPhase == ConnectionPhase.ERROR) terminalError else null,
                        )
                    }
                }
                commands.trySend(Command(finished = this))
            }
        }

        private fun buildWindowsEffectiveConfig(
            baseConfig: String,
            proxyMode: Boolean,
            splitMode: SplitTunnelMode,
            resolvedSplit: ResolvedSplitRules,
        ): String {
            if (!proxyMode && splitMode != SplitTunnelMode.INCLUDE) {
                return baseConfig
            }
            val lines = baseConfig.lineSequence().toMutableList()
            if (proxyMode) {
                lines += "route-nopull"
                lines += "pull-filter ignore \"redirect-gateway\""
                lines += "pull-filter ignore \"route\""
                lines += "pull-filter ignore \"dhcp-option DNS\""
                lines += "pull-filter ignore \"dns\""
            } else if (splitMode == SplitTunnelMode.INCLUDE) {
                val filtered = lines.filterNot { line ->
                    val key = line.trim().substringBefore(' ').lowercase()
                    key == "redirect-gateway" || key == "route"
                }.toMutableList()
                filtered += "pull-filter ignore \"redirect-gateway\""
                filtered += "pull-filter ignore \"route\""
                if (resolvedSplit.cidrs.isEmpty()) {
                    ConnectionLogStore.append(TAG, "SplitTunnel(include) rule list empty; routing default", isError = false)
                } else {
                    resolvedSplit.cidrs.forEach { cidr ->
                        filtered += "route ${cidr.toInetAddress().hostAddress} ${cidr.netmaskString()}"
                    }
                }
                return filtered.joinToString("\n")
            }
            return lines.joinToString("\n")
        }

        private fun markAuthRejected() {
            when (accountId) {
                CUSTOM_PROFILE_CREDENTIAL -> {
                    terminalError = "CUSTOM_AUTH_FAILED"
                    clearTransientProfileCredentials(profileId)
                    runCatching { repo.clearProfileCredentials(profileId) }
                }
                SELF_CREDENTIAL -> {
                    terminalError = "CUSTOM_AUTH_FAILED"
                }
                else -> {
                    val isProtonAcc = repo.data.value.accounts.firstOrNull { it.id == accountId }?.provider == AccountProvider.PROTON
                    val errCode = if (isProtonAcc) "PROTON_AUTH_FAILED" else "AUTH_FAILED"
                    terminalError = errCode
                    runCatching {
                        repo.updateAccount(accountId) {
                            it.copy(auth = AuthState.FAILED, lastError = errCode)
                        }
                    }
                }
            }
        }

        fun onTunnelReady(ifIndex: Int, localIpStr: String) {
            if (activeSession !== this || stopped.get()) return
            val ip = runCatching { InetAddress.getByName(localIpStr) as? Inet4Address }.getOrNull()
            tunnelRouter = WindowsTunnelRouter(
                tunIfIndex = ifIndex,
                tunLocalIp = ip,
                dnsServers = activeDnsServers,
            )
            ConnectionLogStore.append(TAG, "Wintun adapter ready (ifIndex=$ifIndex, ip=$localIpStr)")
        }

        fun onCoreEvent(name: String, error: Boolean) {
            if (activeSession !== this || stopped.get()) return
            ConnectionLogStore.append("OpenVPN3", "Event: $name", isError = error)

            val mappedPhase = when (name) {
                "CONNECTED" -> null
                "RECONNECTING", "PAUSE", "RESOLVE", "WAIT", "CONNECTING" ->
                    if (connection.value.connectedAt != null) {
                        ConnectionPhase.RECONNECTING
                    } else {
                        ConnectionPhase.CONNECTING
                    }
                "DISCONNECTED" -> ConnectionPhase.DISCONNECTING
                else -> null
            }

            if (name == "AUTH_FAILED") {
                markAuthRejected()
            } else if (error && terminalError == null) {
                terminalError = when (name) {
                    "CERT_VERIFY_FAIL", "TLS_VERSION_MIN", "CONNECTION_TIMEOUT", "NETWORK_UNREACHABLE" -> name
                    else -> "CONNECTION_FAILED"
                }
            }

            if (mappedPhase != null) {
                mutable.update { old -> old.copy(phase = mappedPhase, detail = name) }
            }

            if (name == "CONNECTED") {
                terminalError = null
                if (accountId != SELF_CREDENTIAL && accountId != CUSTOM_PROFILE_CREDENTIAL) {
                    runCatching {
                        repo.updateAccount(accountId) {
                            it.copy(
                                auth = AuthState.ACCEPTED,
                                lastConnected = System.currentTimeMillis(),
                                lastError = null,
                            )
                        }
                    }
                }
                if (connectionMode == ConnectionMode.PROXY && autoSystemProxy) {
                    if (OpenVpnNative.setWindowsSystemProxy(true, "127.0.0.1:$proxyPort")) {
                        appliedSystemProxy = true
                        ConnectionLogStore.append(TAG, "Applied Windows system proxy 127.0.0.1:$proxyPort")
                    }
                }
                mutable.update { old ->
                    old.copy(
                        phase = if (old.phase == ConnectionPhase.RECONNECTING) ConnectionPhase.CONNECTING else old.phase,
                        detail = "VERIFYING",
                    )
                }
                val gen = verifyGeneration.incrementAndGet()
                verifyJob?.cancel()
                verifyJob = scope.launch(Dispatchers.IO) { verifyThroughTunnel(gen) }
            }
        }

        private suspend fun verifyThroughTunnel(generation: Int) {
            val split = splitStore.config.value
            if (connectionMode == ConnectionMode.VPN && split.mode == SplitTunnelMode.INCLUDE) {
                if (stopped.get() || activeSession !== this || verifyGeneration.get() != generation) return
                mutable.update { old ->
                    old.copy(
                        phase = ConnectionPhase.CONNECTED,
                        detail = null,
                        connectedAt = old.connectedAt ?: System.currentTimeMillis(),
                    )
                }
                ConnectionLogStore.append(TAG, "Tunnel connected (whitelist split mode)")
                return
            }

            repeat(3) { attempt ->
                if (stopped.get() || activeSession !== this || verifyGeneration.get() != generation) return
                val exit = runCatching {
                    if (connectionMode == ConnectionMode.PROXY) {
                        OpenVpnExitProbe.probeViaProxy(proxyPort, 6_000)
                    } else {
                        OpenVpnExitProbe.probeDirectVpn(6_000)
                    }
                }.getOrNull()
                if (exit != null) {
                    if (stopped.get() || activeSession !== this || verifyGeneration.get() != generation) return
                    mutable.update { old ->
                        old.copy(
                            phase = ConnectionPhase.CONNECTED,
                            detail = null,
                            connectedAt = old.connectedAt ?: System.currentTimeMillis(),
                            exitIp = exit.first,
                            exitCountry = exit.second,
                        )
                    }
                    ConnectionLogStore.append(TAG, "Tunnel verified: exit ${exit.first} (${exit.second ?: "--"})")
                    return
                }
                if (attempt < 2) delay(1_800)
            }

            if (stopped.get() || activeSession !== this || verifyGeneration.get() != generation) return
            val rxNow = connection.value.received
            if (rxNow > 2_048L) {
                ConnectionLogStore.append(TAG, "Exit IP lookup unreachable, but tunnel carries data ($rxNow B RX)")
                mutable.update { old ->
                    old.copy(
                        phase = ConnectionPhase.CONNECTED,
                        detail = null,
                        connectedAt = old.connectedAt ?: System.currentTimeMillis(),
                    )
                }
            } else {
                ConnectionLogStore.append(TAG, "Tunnel verification timed out (NO_DATA)", isError = true)
                terminalError = "NO_DATA"
                nativeHandle.get().takeIf { it != 0L }?.let { OpenVpnNative.stop(it) }
            }
        }

        fun onCoreTraffic(bytesOut: Long, bytesIn: Long) {
            if (activeSession !== this || stopped.get()) return
            val now = System.currentTimeMillis()
            val rx = bytesIn.coerceAtLeast(0L)
            val tx = bytesOut.coerceAtLeast(0L)

            val prevMs = lastTrafficTickMs
            val dtMs = (now - prevMs).coerceAtLeast(1L)
            val rxSpeed = if (prevMs == 0L) 0L else ((rx - lastRxBytes).coerceAtLeast(0L) * 1000L) / dtMs
            val txSpeed = if (prevMs == 0L) 0L else ((tx - lastTxBytes).coerceAtLeast(0L) * 1000L) / dtMs
            lastTrafficTickMs = now
            lastRxBytes = rx
            lastTxBytes = tx

            mutable.update { old ->
                old.copy(
                    received = rx,
                    sent = tx,
                    rxSpeedBps = rxSpeed,
                    txSpeedBps = txSpeed,
                    speedHistory = (old.speedHistory + TrafficSample(rxSpeed, txSpeed)).takeLast(30),
                )
            }
        }

        fun onCoreLog(line: String) {
            if (activeSession === this && !stopped.get()) {
                ConnectionLogStore.append("OpenVPN3", line)
            }
        }
    }
}
