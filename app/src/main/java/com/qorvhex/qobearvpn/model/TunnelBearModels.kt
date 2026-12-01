package com.qorvhex.qobearvpn.model

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit

enum class AuthState { UNKNOWN, ACCEPTED, FAILED }

enum class AccountProvider(val id: String) {
    TUNNELBEAR("tunnelbear"),
    PROTON("proton");

    companion object {
        fun fromId(id: String?): AccountProvider =
            entries.firstOrNull { it.id.equals(id, ignoreCase = true) } ?: TUNNELBEAR
    }
}

enum class ProfileProvider(val id: String) {
    TUNNELBEAR("tunnelbear"),
    PROTON("proton"),
    CUSTOM("custom");

    companion object {
        fun fromId(id: String?): ProfileProvider =
            entries.firstOrNull { it.id.equals(id, ignoreCase = true) } ?: CUSTOM
    }
}

data class Account(
    val id: String,
    val username: String,
    val provider: AccountProvider = AccountProvider.TUNNELBEAR,
    val auth: AuthState = AuthState.UNKNOWN,
    val lastConnected: Long? = null,
    val lastError: String? = null,
    val credentialRef: String = id,
)

data class Remote(val host: String, val port: Int, val protocol: String)

data class ProbeResult(
    val millis: Long?,
    val checkedAt: Long,
    val method: String,
    val error: String? = null,
    val healthy: List<String> = emptyList(),
) {
    val isReachable: Boolean get() = millis != null && error == null
}

data class Profile(
    val id: String,
    val name: String,
    val config: String,
    val remotes: List<Remote>,
    val provider: ProfileProvider = ProfileProvider.CUSTOM,
    val authenticatedControl: Boolean = false,
    val favorite: Boolean = false,
    val isCustom: Boolean = false,
    val hasSavedCredentials: Boolean = false,
    val probe: ProbeResult? = null,
) {
    val ownCredentials: Pair<String, String>? get() = inlineCredentials(config)

    val selfContained: Boolean
        get() = ownCredentials != null ||
            config.lineSequence().none { it.trim().lowercase().startsWith("auth-user-pass") }

    companion object {
        fun inlineCredentials(config: String): Pair<String, String>? {
            val lines = config.lineSequence().map { it.trim() }.toList()
            val start = lines.indexOf("<auth-user-pass>")
            if (start < 0) return null
            val end = lines.indexOf("</auth-user-pass>")
            if (end < start) return null
            val body = lines.subList(start + 1, end).filter { it.isNotEmpty() }
            return body.getOrNull(0)?.let { it to body.getOrElse(1) { "" } }
        }
    }
}

enum class ConnectionPhase {
    DISCONNECTED,
    CONNECTING,
    CONNECTED,
    RECONNECTING,
    DISCONNECTING,
    ERROR;

    val isActive: Boolean get() = this != DISCONNECTED && this != ERROR
}

data class TrafficSample(val rxPerSec: Long, val txPerSec: Long)

data class OpenVpnConnection(
    val phase: ConnectionPhase = ConnectionPhase.DISCONNECTED,
    val profileId: String? = null,
    val accountId: String? = null,
    val bypassRegion: BypassRegion = BypassRegion.IRAN,
    val connectionMode: ConnectionMode = ConnectionMode.VPN,
    val proxyPort: Int = 10808,
    val connectedAt: Long? = null,
    val received: Long = 0,
    val sent: Long = 0,
    val rxSpeedBps: Long = 0,
    val txSpeedBps: Long = 0,
    val speedHistory: List<TrafficSample> = emptyList(),
    val error: String? = null,
    val detail: String? = null,
    val exitIp: String? = null,
    val exitCountry: String? = null,
) {
    val active: Boolean get() = phase.isActive
}

object ServerPolicy {
    private const val PROBE_FRESH_MS = 10 * 60 * 1000L

    fun fastest(profiles: List<Profile>, now: Long, allowStale: Boolean = false): Profile? {
        val fresh = profiles.filter { p ->
            val probe = p.probe ?: return@filter false
            probe.isReachable && (allowStale || (now - probe.checkedAt in 0..PROBE_FRESH_MS))
        }
        return fresh.minByOrNull { it.probe!!.millis!! }
    }

    /**
     * Probes [candidates] concurrently and cancels all remaining probes as soon as
     * [targetCount] servers respond with a reachable ping, returning those first
     * [targetCount] results (or fewer if the full candidate list finishes first).
     */
    suspend fun <T> collectFirstReachable(
        candidates: List<T>,
        targetCount: Int = 5,
        concurrency: Int = 16,
        dispatcher: CoroutineDispatcher = Dispatchers.IO,
        probe: suspend (T) -> ProbeResult,
        onEachResult: (T, ProbeResult) -> Unit = { _, _ -> },
    ): List<Pair<T, ProbeResult>> = coroutineScope {
        if (candidates.isEmpty() || targetCount <= 0) return@coroutineScope emptyList()
        val semaphore = Semaphore(concurrency.coerceAtLeast(1))
        val lock = Any()
        val reached = ArrayList<Pair<T, ProbeResult>>(targetCount)
        val doneSignal = CompletableDeferred<Unit>()

        val workers = candidates.map { item ->
            launch(dispatcher) {
                semaphore.withPermit {
                    if (doneSignal.isCompleted) return@withPermit
                    val res = probe(item)
                    onEachResult(item, res)
                    if (res.isReachable && res.millis != null) {
                        val reachedTarget = synchronized(lock) {
                            if (reached.size < targetCount) {
                                reached += item to res
                                reached.size >= targetCount
                            } else {
                                false
                            }
                        }
                        if (reachedTarget) doneSignal.complete(Unit)
                    }
                }
            }
        }
        val exhaustWatcher = launch {
            workers.joinAll()
            doneSignal.complete(Unit)
        }
        try {
            doneSignal.await()
        } finally {
            workers.forEach { it.cancel() }
            exhaustWatcher.cancel()
        }
        synchronized(lock) { reached.toList() }
    }
}
