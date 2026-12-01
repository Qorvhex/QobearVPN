package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.model.AccountProvider
import com.qorvhex.qobearvpn.model.BypassRegion
import com.qorvhex.qobearvpn.model.CountryGeoMapper
import com.qorvhex.qobearvpn.model.Profile
import com.qorvhex.qobearvpn.model.RelayProfile
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.cancelChildren
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.net.Inet4Address
import java.net.InetAddress
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread
import kotlin.coroutines.resume

sealed class AccountVerifyResult {
    data object Verified : AccountVerifyResult()
    data object AuthFailed : AccountVerifyResult()
    data class NetworkError(val reason: String) : AccountVerifyResult()
}

object AccountVerifier {
    private const val TAG = "AccountVerify"
    private const val TIMEOUT_SEC = 6
    private const val HARD_TIMEOUT_MS = 7_500L
    private val PREFERRED_HUB_ISOS = setOf("DE", "NL", "FI", "SE", "GB", "CH", "CA", "US", "JP", "SG")

    suspend fun verify(
        provider: AccountProvider,
        username: String,
        password: String,
        profiles: List<Profile>,
        bypassRegion: BypassRegion,
        dpiBypass: Boolean,
    ): AccountVerifyResult = withContext(Dispatchers.IO) {
        if (!OpenVpnNative.available()) {
            return@withContext AccountVerifyResult.NetworkError("CORE_UNAVAILABLE")
        }

        val matching = profiles.filter {
            when (provider) {
                AccountProvider.TUNNELBEAR -> ProfileRuntime.isTunnelBear(it)
                AccountProvider.PROTON -> ProfileRuntime.isProton(it)
            }
        }
        val candidates = matching
            .sortedWith(
                compareByDescending<Profile> { it.probe?.isReachable == true }
                    .thenBy { it.probe?.millis ?: Long.MAX_VALUE }
                    .thenByDescending { CountryGeoMapper.resolve(it).isoCode in PREFERRED_HUB_ISOS }
            )
            .distinctBy { CountryGeoMapper.resolve(it).isoCode ?: it.id }
            .take(3)
            .ifEmpty { matching.take(3) }

        if (candidates.isEmpty()) {
            return@withContext AccountVerifyResult.NetworkError("NO_PROFILES")
        }

        val adaptiveRelay = bypassRegion.effectiveDpiRelay(true)
        val directRelay = bypassRegion.effectiveDpiRelay(dpiBypass)

        val attempts = buildList {
            candidates.forEach { p ->
                add(p to directRelay)
                if (!dpiBypass && adaptiveRelay != null && ProfileRuntime.supportsTcpRelay(p)) {
                    add(p to adaptiveRelay)
                }
            }
        }.distinctBy { (p, r) -> "${p.id}:${r != null}" }

        val winner = CompletableDeferred<AccountVerifyResult>()
        val lastNetError = AtomicReference<String?>(null)

        coroutineScope {
            val jobs = attempts.map { (candidate, relay) ->
                async {
                    val outcome = withTimeoutOrNull(HARD_TIMEOUT_MS) {
                        verifySingle(
                            profile = candidate,
                            username = username,
                            password = password,
                            relay = relay,
                        )
                    } ?: "NETWORK_ERROR:TIMEOUT"

                    when {
                        outcome == "VERIFIED" -> {
                            ConnectionLogStore.append(
                                TAG,
                                "${provider.id} account verified via ${candidate.name} (dpi=${relay != null})"
                            )
                            winner.complete(AccountVerifyResult.Verified)
                        }
                        outcome == "AUTH_FAILED" -> {
                            ConnectionLogStore.append(
                                TAG,
                                "${provider.id} account rejected (AUTH_FAILED)",
                                isError = true
                            )
                            winner.complete(AccountVerifyResult.AuthFailed)
                        }
                        else -> {
                            lastNetError.set(outcome.removePrefix("NETWORK_ERROR:"))
                        }
                    }
                }
            }

            val allDone = async {
                jobs.awaitAll()
                if (!winner.isCompleted) {
                    val err = lastNetError.get() ?: "TIMEOUT"
                    winner.complete(AccountVerifyResult.NetworkError(err))
                }
            }

            val result = winner.await()
            coroutineContext.cancelChildren()
            allDone.cancel()
            if (result is AccountVerifyResult.NetworkError) {
                ConnectionLogStore.append(TAG, "${provider.id} verification unreachable: ${result.reason}", isError = true)
            }
            result
        }
    }

    private suspend fun verifySingle(
        profile: Profile,
        username: String,
        password: String,
        relay: RelayProfile?,
    ): String {
        val handle = OpenVpnNative.create()
        if (handle == 0L) return "NETWORK_ERROR:CORE_UNAVAILABLE"
        var tempRelay: SplitBypassRelay? = null

        return try {
            val useRelay = relay != null && ProfileRuntime.supportsTcpRelay(profile)
            val rawConfig = if (useRelay) {
                val endpoints = profile.remotes.flatMap { rem ->
                    val ips = withTimeoutOrNull(2_000L) {
                        runCatching {
                            InetAddress.getAllByName(rem.host)
                                .filterIsInstance<Inet4Address>()
                                .mapNotNull { it.hostAddress }
                        }.getOrDefault(emptyList())
                    }.orEmpty().ifEmpty { listOf(rem.host) }
                    val port = if (ProfileRuntime.isTunnelBear(profile)) ProfileRuntime.TUNNELBEAR_TCP_PORT else rem.port
                    ips.map { ip -> ip to port }
                }.distinct()

                val splitRelay = SplitBypassRelay(
                    endpoints = endpoints,
                    profile = relay!!,
                )
                tempRelay = splitRelay
                splitRelay.start()
                ProfileRuntime.effective(profile, forceTcp = ProfileRuntime.isTunnelBear(profile), relayPort = splitRelay.localPort)
            } else {
                ProfileRuntime.effective(profile, forceTcp = ProfileRuntime.isTunnelBear(profile), relayPort = null)
            }

            suspendCancellableCoroutine { cont ->
                cont.invokeOnCancellation {
                    runCatching { OpenVpnNative.stop(handle) }
                    runCatching { tempRelay?.close() }
                }
                thread(name = "qobear-verify-auth", isDaemon = true) {
                    val res = runCatching {
                        OpenVpnNative.verifyCredentials(
                            handle,
                            rawConfig,
                            username,
                            password,
                            TIMEOUT_SEC,
                            null,
                        )
                    }.getOrElse { err ->
                        ConnectionLogStore.append(TAG, "Native verify error: ${err.message}", isError = true)
                        "NETWORK_ERROR:CORE_ERROR"
                    }
                    if (cont.isActive) cont.resume(res)
                }
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            ConnectionLogStore.append(TAG, "Verify failed: ${e.message}", isError = true)
            "NETWORK_ERROR:CORE_ERROR"
        } finally {
            runCatching { tempRelay?.close() }
            runCatching { OpenVpnNative.release(handle) }
        }
    }
}
