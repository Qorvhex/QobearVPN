package com.qorvhex.qobearvpn.data

import java.io.File

object AppPaths {
    @Volatile
    internal var overrideDataDir: File? = null

    fun dataDir(): File {
        overrideDataDir?.let {
            it.mkdirs()
            return it
        }
        val appData = System.getenv("APPDATA")?.takeIf { it.isNotBlank() }
        val base = if (appData != null) {
            File(appData, "QobearVPN")
        } else {
            File(System.getProperty("user.home"), ".qobearvpn")
        }
        base.mkdirs()
        return base
    }
}
