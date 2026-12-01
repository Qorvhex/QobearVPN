package com.qorvhex.qobearvpn.core

import com.qorvhex.qobearvpn.data.ConnectionLogStore
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean

object OpenVpnNative {
    private val loaded = AtomicBoolean(false)
    private var loadError: Throwable? = null

    init {
        loadNativeLibraries()
    }

    private fun loadNativeLibraries() {
        val candidates = buildList {
            System.getProperty("compose.application.resources.dir")
                ?.takeIf { it.isNotBlank() }
                ?.let { add(File(it)) }
            add(File("native-libs/windows"))
            add(File("desktop/native-libs/windows"))
            add(File("build/win-native/Release"))
            add(File("desktop/build/win-native/Release"))
            System.getProperty("user.dir")
                ?.takeIf { it.isNotBlank() }
                ?.let {
                    add(File(it))
                    add(File(it, "native-libs/windows"))
                }
        }

        for (dir in candidates) {
            val core = File(dir, "qobearopenvpn.dll")
            if (core.isFile) {
                try {
                    val wintun = File(dir, "wintun.dll")
                    if (wintun.isFile) {
                        runCatching { System.load(wintun.absolutePath) }
                    }
                    System.load(core.absolutePath)
                    loaded.set(true)
                    return
                } catch (t: Throwable) {
                    loadError = t
                }
            }
        }

        try {
            runCatching { System.loadLibrary("wintun") }
            System.loadLibrary("qobearopenvpn")
            loaded.set(true)
        } catch (t: Throwable) {
            loadError = t
            ConnectionLogStore.append("Native", "Failed loading qobearopenvpn.dll: ${t.message}", isError = true)
        }
    }

    fun available(): Boolean = loaded.get() && runCatching { apiVersion() == 1 }.getOrDefault(false)

    fun lastLoadError(): String? = loadError?.message

    external fun apiVersion(): Int

    external fun evaluate(configText: String): String

    external fun create(): Long

    external fun stop(handle: Long)

    external fun release(handle: Long)

    external fun runWindows(
        handle: Long,
        configText: String,
        username: String,
        password: String,
        proxyMode: Boolean,
        bypassCidrs: Array<String>,
        callback: Any,
    ): String

    external fun probeHandshake(
        handle: Long,
        configText: String,
        timeoutSec: Int,
        callback: Any?,
    ): String

    external fun verifyCredentials(
        handle: Long,
        configText: String,
        username: String,
        password: String,
        timeoutSec: Int,
        callback: Any?,
    ): String

    external fun dpapiProtect(plain: ByteArray): ByteArray?

    external fun dpapiUnprotect(cipher: ByteArray): ByteArray?

    external fun isElevated(): Boolean

    external fun relaunchElevated(): Boolean

    external fun setWindowsSystemProxy(enabled: Boolean, hostPort: String): Boolean

    external fun getPhysicalInterfaceIndex(): Int

    external fun nativeTcpConnect(
        dstIp: ByteArray,
        port: Int,
        ifIndex: Int,
        localIp: ByteArray?,
        timeoutMs: Int,
    ): Long

    external fun nativeTcpRead(handle: Long, buf: ByteArray, offset: Int, length: Int): Int

    external fun nativeTcpWrite(handle: Long, buf: ByteArray, offset: Int, length: Int): Int

    external fun nativeTcpShutdownOutput(handle: Long)

    external fun nativeTcpClose(handle: Long)

    external fun nativeUdpExchange(
        dstIp: ByteArray,
        port: Int,
        query: ByteArray,
        ifIndex: Int,
        localIp: ByteArray?,
        timeoutMs: Int,
    ): ByteArray?

    external fun nativeUdpOpen(ifIndex: Int, localIp: ByteArray?): Long

    external fun nativeUdpSend(
        handle: Long,
        dstIp: ByteArray,
        port: Int,
        data: ByteArray,
        length: Int,
    ): Boolean

    external fun nativeUdpRecv(handle: Long, timeoutMs: Int): ByteArray?

    external fun nativeUdpClose(handle: Long)
}
