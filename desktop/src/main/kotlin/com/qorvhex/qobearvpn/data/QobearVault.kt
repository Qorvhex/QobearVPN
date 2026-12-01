package com.qorvhex.qobearvpn.data

import com.qorvhex.qobearvpn.core.OpenVpnNative
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption

/**
 * Encrypted local vault backed by Windows DPAPI (CryptProtectData / CryptUnprotectData)
 * tied to the current Windows user account, with atomic temp-file writes.
 */
class QobearVault(
    private val directory: File = File(AppPaths.dataDir(), "vault"),
    private val protectFn: (ByteArray) -> ByteArray? = { plain ->
        check(OpenVpnNative.available()) { "Windows DPAPI native library unavailable" }
        OpenVpnNative.dpapiProtect(plain)
    },
    private val unprotectFn: (ByteArray) -> ByteArray? = { cipher ->
        check(OpenVpnNative.available()) { "Windows DPAPI native library unavailable" }
        OpenVpnNative.dpapiUnprotect(cipher)
    },
) {
    init {
        directory.mkdirs()
    }

    private fun file(name: String): File {
        require(name.matches(Regex("[a-zA-Z0-9_-]{1,100}")))
        return File(directory, "$name.bin")
    }

    fun exists(name: String): Boolean = file(name).isFile

    fun read(name: String): String? {
        val target = file(name)
        if (!target.isFile) return null
        val data = target.readBytes()
        require(data.size in 2..16_777_216 && data[0] == VERSION_DPAPI) { "Unsupported vault entry" }
        val payload = data.copyOfRange(1, data.size)
        val plain = unprotectFn(payload) ?: error("DPAPI decryption failed")
        return plain.toString(Charsets.UTF_8)
    }

    fun write(name: String, plaintext: String) {
        val raw = plaintext.toByteArray(Charsets.UTF_8)
        require(raw.size <= 16_777_187) { "Encrypted vault size limit reached" }
        val protectedBytes = protectFn(raw) ?: error("DPAPI encryption failed")
        val out = byteArrayOf(VERSION_DPAPI) + protectedBytes
        val target = file(name)
        val tmp = File(directory, "$name.tmp")
        tmp.writeBytes(out)
        Files.move(tmp.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE)
    }

    fun remove(name: String) {
        runCatching { file(name).delete() }
    }

    fun removeMatchingPrefix(prefix: String) {
        require(prefix.matches(Regex("[a-zA-Z0-9_-]{1,50}")))
        directory.listFiles()?.forEach { f ->
            if (f.name.startsWith(prefix)) {
                runCatching { f.delete() }
            }
        }
    }

    companion object {
        private const val VERSION_DPAPI: Byte = 2
    }
}
