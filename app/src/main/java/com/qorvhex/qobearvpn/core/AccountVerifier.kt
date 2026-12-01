package com.qorvhex.qobearvpn.core

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import androidx.annotation.Keep
import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.model.AccountProvider
import com.qorvhex.qobearvpn.model.BypassRegion
import com.qorvhex.qobearvpn.model.Profile
import com.qorvhex.qobearvpn.model.RelayProfile
import com.qorvhex.qobearvpn.service.OpenVpnRuntime
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import java.net.Inet4Address
import java.net.InetAddress
import kotlin.concurrent.thread
import kotlin.coroutines.resume

sealed class AccountVerifyResult {
    data object Verified : AccountVerifyResult()
    data object AuthFailed : AccountVerifyResult()
    data class NetworkError(val reason: String) : AccountVerifyResult()
}

object AccountVerifier {
    private const val TAG = "AccountVerify"
    private const val TIMEOUT_SEC = 10

    @Keep
    private class VerifyCallback {
        @Keep
        fun configureTun(operation: String, value: Int): Boolean {
            if (operation == "protect") {
                return OpenVpnRuntime.protectFd(value)
            }
            return true
        }
    }

    suspend fun verify(
        context: Context,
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

        val candidates = profiles
            .filter {
                when (provider) {
                    AccountProvider.TUNNELBEAR -> ProfileRuntime.isTunnelBear(it)
                    AccountProvider.PROTON -> ProfileRuntime.isProton(it)
                }
            }
            .sortedWith(
                compareByDescending<Profile> { it.probe?.isReachable == true }
                    .thenBy { it.probe?.millis ?: Long.MAX_VALUE }
            )
            .take(3)

        if (candidates.isEmpty()) {
            return@withContext AccountVerifyResult.NetworkError("NO_PROFILES")
        }

        val relay = bypassRegion.effectiveDpiRelay(dpiBypass)
        val physicalNetwork = activePhysicalNetwork(context)
        var lastError = "TIMEOUT"

        for (candidate in candidates) {
            val outcome = verifySingle(
                profile = candidate,
                username = username,
                password = password,
                relay = relay,
                physicalNetwork = physicalNetwork,
            )
            when {
                outcome == "VERIFIED" -> {
                    ConnectionLogStore.append(TAG, "${provider.id} account verified via ${candidate.name}")
                    return@withContext AccountVerifyResult.Verified
                }
                outcome == "AUTH_FAILED" -> {
                    ConnectionLogStore.append(TAG, "${provider.id} account rejected (AUTH_FAILED)", isError = true)
                    return@withContext AccountVerifyResult.AuthFailed
                }
                else -> {
                    lastError = outcome.removePrefix("NETWORK_ERROR:")
                }
            }
        }

        ConnectionLogStore.append(TAG, "${provider.id} verification unreachable: $lastError", isError = true)
        AccountVerifyResult.NetworkError(lastError)
    }

    private suspend fun verifySingle(
        profile: Profile,
        username: String,
        password: String,
        relay: RelayProfile?,
        physicalNetwork: Network?,
    ): String {
        val handle = OpenVpnNative.create()
        if (handle == 0L) return "NETWORK_ERROR:CORE_UNAVAILABLE"
        var tempRelay: SplitBypassRelay? = null

        return try {
            val useRelay = relay != null && ProfileRuntime.supportsTcpRelay(profile)
            val effectiveConfig = if (useRelay) {
                val endpoints = profile.remotes.flatMap { rem ->
                    val ips = runCatching {
                        (physicalNetwork?.getAllByName(rem.host) ?: InetAddress.getAllByName(rem.host))
                            .filterIsInstance<Inet4Address>()
                            .mapNotNull { it.hostAddress }
                    }.getOrDefault(emptyList()).ifEmpty { listOf(rem.host) }
                    val port = if (ProfileRuntime.isTunnelBear(profile)) ProfileRuntime.TUNNELBEAR_TCP_PORT else rem.port
                    ips.map { ip -> ip to port }
                }.distinct()

                val splitRelay = SplitBypassRelay(
                    endpoints = endpoints,
                    profile = relay!!,
                    protectSocket = { s ->
                        runCatching { physicalNetwork?.bindSocket(s) }.onFailure { err ->
                            ConnectionLogStore.append(TAG, "Verify bindSocket failed: ${err.message}")
                        }
                        OpenVpnRuntime.protect(s)
                    },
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
                            effectiveConfig,
                            username,
                            password,
                            TIMEOUT_SEC,
                            VerifyCallback(),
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

    @Suppress("DEPRECATION")
    private fun activePhysicalNetwork(context: Context): Network? {
        val cm = context.getSystemService(ConnectivityManager::class.java) ?: return null
        return cm.allNetworks.firstOrNull { net ->
            val caps = cm.getNetworkCapabilities(net)
            caps != null &&
                caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
                caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
        }
    }
}
