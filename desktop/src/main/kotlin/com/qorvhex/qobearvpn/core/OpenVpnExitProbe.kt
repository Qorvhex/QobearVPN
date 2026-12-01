package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.URL

object OpenVpnExitProbe {
    private val ENDPOINTS = listOf(
        "https://ipinfo.io/json" to Pair("ip", "country"),
        "https://ifconfig.co/json" to Pair("ip", "country_iso"),
        "https://api.ipify.org?format=json" to Pair("ip", ""),
    )

    fun probeViaProxy(proxyPort: Int, timeoutMs: Int): Pair<String, String?>? {
        val proxy = Proxy(Proxy.Type.HTTP, InetSocketAddress("127.0.0.1", proxyPort))
        return queryEndpoints(proxy, timeoutMs, label = "via proxy")
    }

    fun probeDirectVpn(timeoutMs: Int): Pair<String, String?>? =
        queryEndpoints(Proxy.NO_PROXY, timeoutMs, label = "via VPN")

    private fun queryEndpoints(proxy: Proxy, timeoutMs: Int, label: String): Pair<String, String?>? {
        for ((rawUrl, fields) in ENDPOINTS) {
            var conn: HttpURLConnection? = null
            try {
                conn = (URL(rawUrl).openConnection(proxy) as HttpURLConnection).apply {
                    connectTimeout = timeoutMs
                    readTimeout = timeoutMs
                    useCaches = false
                    setRequestProperty("Accept", "application/json")
                    setRequestProperty("User-Agent", "QobearVPN/1.0")
                }
                val code = conn.responseCode
                if (code !in 200..299) {
                    ConnectionLogStore.append("ExitProbe", "$rawUrl $label returned HTTP $code")
                    continue
                }
                val body = conn.inputStream.bufferedReader().use { it.readText() }
                val json = JSONObject(body)
                val ip = json.optString(fields.first).takeIf { it.isNotBlank() } ?: continue
                val cc = if (fields.second.isNotEmpty()) {
                    json.optString(fields.second).takeIf { it.length == 2 }
                } else {
                    null
                }
                return ip to cc
            } catch (e: Exception) {
                ConnectionLogStore.append("ExitProbe", "$rawUrl $label failed: ${e.message}")
            } finally {
                conn?.disconnect()
            }
        }
        return null
    }
}
