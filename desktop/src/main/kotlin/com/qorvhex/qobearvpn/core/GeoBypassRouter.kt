package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.model.BypassRegion
import java.net.Inet4Address
import java.net.InetAddress
import java.util.Locale

data class CidrPrefix(val networkLong: Long, val prefixLen: Int) {
    init {
        require(prefixLen in 0..32)
    }

    fun contains(ipLong: Long): Boolean {
        if (prefixLen == 0) return true
        val mask = (0xFFFF_FFFFL shl (32 - prefixLen)) and 0xFFFF_FFFFL
        return (ipLong and mask) == (networkLong and mask)
    }

    fun overlaps(other: CidrPrefix): Boolean {
        val minPrefix = minOf(prefixLen, other.prefixLen)
        if (minPrefix == 0) return true
        val mask = (0xFFFF_FFFFL shl (32 - minPrefix)) and 0xFFFF_FFFFL
        return (networkLong and mask) == (other.networkLong and mask)
    }

    fun toInetAddress(): InetAddress {
        val bytes = byteArrayOf(
            ((networkLong ushr 24) and 0xFF).toByte(),
            ((networkLong ushr 16) and 0xFF).toByte(),
            ((networkLong ushr 8) and 0xFF).toByte(),
            (networkLong and 0xFF).toByte(),
        )
        return InetAddress.getByAddress(bytes)
    }

    fun netmaskString(): String {
        val mask = if (prefixLen == 0) 0L else (0xFFFF_FFFFL shl (32 - prefixLen)) and 0xFFFF_FFFFL
        return "${(mask ushr 24) and 0xFF}.${(mask ushr 16) and 0xFF}.${(mask ushr 8) and 0xFF}.${mask and 0xFF}"
    }

    fun format(): String = "${toInetAddress().hostAddress}/$prefixLen"

    companion object {
        fun ipv4ToLong(ip: Inet4Address): Long {
            val b = ip.address
            return ((b[0].toLong() and 0xFF) shl 24) or
                ((b[1].toLong() and 0xFF) shl 16) or
                ((b[2].toLong() and 0xFF) shl 8) or
                (b[3].toLong() and 0xFF)
        }

        fun parse(cidr: String): CidrPrefix? {
            val trimmed = cidr.trim()
            if (trimmed.isEmpty() || trimmed.startsWith("#")) return null
            val slash = trimmed.indexOf('/')
            val ipPart: String
            val prefixPart: Int
            if (slash < 0) {
                ipPart = trimmed
                prefixPart = 32
            } else {
                if (slash == 0) return null
                ipPart = trimmed.substring(0, slash).trim()
                prefixPart = trimmed.substring(slash + 1).trim().toIntOrNull() ?: return null
            }
            if (prefixPart !in 0..32) return null
            val octets = ipPart.split('.')
            if (octets.size != 4) return null
            var addr = 0L
            for (o in octets) {
                val v = o.toIntOrNull() ?: return null
                if (v !in 0..255) return null
                addr = (addr shl 8) or v.toLong()
            }
            val mask = if (prefixPart == 0) 0L else (0xFFFF_FFFFL shl (32 - prefixPart)) and 0xFFFF_FFFFL
            return CidrPrefix(addr and mask, prefixLen = prefixPart)
        }
    }
}

data class ResolvedSplitRules(
    val cidrs: List<CidrPrefix>,
    val domains: List<String>,
) {
    fun matchesHostOrIp(host: String, ip: Inet4Address?): Boolean {
        val clean = host.trim().trim('[', ']').trimEnd('.').lowercase(Locale.ROOT)
        for (rule in domains) {
            val r = rule.lowercase(Locale.ROOT)
            if (r.startsWith("*.")) {
                val suffix = r.removePrefix("*.")
                if (clean == suffix || clean.endsWith(".$suffix")) return true
            } else if (r.startsWith(".")) {
                val suffix = r.removePrefix(".")
                if (clean == suffix || clean.endsWith(".$suffix")) return true
            } else {
                if (clean == r || clean.endsWith(".$r")) return true
            }
        }
        if (ip != null) {
            val ipLong = CidrPrefix.ipv4ToLong(ip)
            if (cidrs.any { it.contains(ipLong) }) return true
        }
        return false
    }
}

object GeoBypassRouter {
    const val MAX_WINDOWS_BYPASS_ROUTES = 1536

    val LAN_IPV4_CIDRS: List<CidrPrefix> = listOf(
        "10.0.0.0/8",
        "100.64.0.0/10",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "169.254.0.0/16",
    ).mapNotNull { CidrPrefix.parse(it) }

    fun loadCountryCidrs(region: BypassRegion): List<CidrPrefix> {
        val asset = region.cidrAsset ?: return emptyList()
        return runCatching {
            val stream = GeoBypassRouter::class.java.getResourceAsStream("/$asset")
                ?: error("Resource missing: /$asset")
            stream.bufferedReader().useLines { lines ->
                lines.mapNotNull { CidrPrefix.parse(it) }.toList()
            }
        }.onFailure { err ->
            ConnectionLogStore.append("GeoBypass", "Failed loading $asset: ${err.message}", isError = true)
        }.getOrDefault(emptyList())
    }

    fun buildBypassCidrs(
        countryCidrs: List<CidrPrefix>,
        lanBypass: Boolean,
        extraCidrs: List<CidrPrefix> = emptyList(),
        cap: Int = MAX_WINDOWS_BYPASS_ROUTES,
    ): List<CidrPrefix> {
        val combined = buildList {
            if (lanBypass) addAll(LAN_IPV4_CIDRS)
            addAll(extraCidrs)
            addAll(countryCidrs)
        }
        return combined.filter { it.prefixLen > 1 }.distinct().take(cap)
    }

    fun parseSplitRules(rules: Set<String>, resolveDomains: Boolean = false): ResolvedSplitRules {
        val cidrs = mutableListOf<CidrPrefix>()
        val domains = mutableListOf<String>()
        for (raw in rules) {
            val trimmed = raw.trim()
            if (trimmed.isEmpty()) continue
            val parsedCidr = CidrPrefix.parse(trimmed)
            if (parsedCidr != null) {
                cidrs += parsedCidr
            } else {
                domains += trimmed.lowercase(Locale.ROOT)
                if (resolveDomains && !trimmed.startsWith("*") && !trimmed.startsWith(".")) {
                    runCatching {
                        InetAddress.getAllByName(trimmed)
                            .filterIsInstance<Inet4Address>()
                            .forEach { addr ->
                                CidrPrefix.parse("${addr.hostAddress}/32")?.let { cidrs += it }
                            }
                    }
                }
            }
        }
        return ResolvedSplitRules(cidrs.distinct(), domains.distinct())
    }
}
