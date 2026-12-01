package com.qorvhex.qobearvpn.data

import com.qorvhex.qobearvpn.model.SplitTunnelMode
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption

data class SplitTunnelConfig(
    val mode: SplitTunnelMode = SplitTunnelMode.ALL,
    val rules: Set<String> = emptySet(),
)

class SplitTunnelStore private constructor(private val file: File) {
    private val _config = MutableStateFlow(read())
    val config: StateFlow<SplitTunnelConfig> = _config.asStateFlow()

    private fun read(): SplitTunnelConfig {
        if (!file.isFile) return SplitTunnelConfig()
        return runCatching {
            val j = JSONObject(file.readText(Charsets.UTF_8))
            val mode = SplitTunnelMode.fromId(j.optString("mode", SplitTunnelMode.ALL.id))
            val arr = j.optJSONArray("rules") ?: JSONArray()
            val rules = (0 until arr.length()).mapNotNull { i ->
                arr.optString(i)?.trim()?.takeIf { it.isNotEmpty() }
            }.toSet()
            SplitTunnelConfig(mode, rules)
        }.getOrDefault(SplitTunnelConfig())
    }

    @Synchronized
    fun save(mode: SplitTunnelMode, rules: Set<String>) {
        val cleanRules = rules.map { it.trim() }.filter { it.isNotEmpty() }.toSet()
        val j = JSONObject()
            .put("mode", mode.id)
            .put("rules", JSONArray(cleanRules.sorted()))
        file.parentFile?.mkdirs()
        val tmp = File(file.parentFile, "${file.name}.tmp")
        tmp.writeText(j.toString(2), Charsets.UTF_8)
        Files.move(tmp.toPath(), file.toPath(), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE)
        _config.value = SplitTunnelConfig(mode, cleanRules)
    }

    companion object {
        @Volatile
        private var instance: SplitTunnelStore? = null

        fun get(): SplitTunnelStore =
            instance ?: synchronized(this) {
                instance ?: SplitTunnelStore(File(AppPaths.dataDir(), "split_tunnel.json")).also { instance = it }
            }

        internal fun createForTest(file: File): SplitTunnelStore = SplitTunnelStore(file)
    }
}
