import org.jetbrains.compose.desktop.application.dsl.TargetFormat

plugins {
    alias(libs.plugins.kotlin.jvm)
    alias(libs.plugins.jetbrains.compose)
    alias(libs.plugins.compose.compiler)
}

fun readDesktopVersion(): String {
    val raw = System.getenv("QOBEAR_VERSION_NAME")?.trim().orEmpty().ifEmpty { "1.0.0" }
    val clean = raw.substringBefore('-').split('.').mapNotNull { it.toIntOrNull() }
    return when {
        clean.size >= 3 -> "${clean[0].coerceAtLeast(1)}.${clean[1]}.${clean[2]}"
        clean.size == 2 -> "${clean[0].coerceAtLeast(1)}.${clean[1]}.0"
        clean.size == 1 -> "${clean[0].coerceAtLeast(1)}.0.0"
        else -> "1.0.0"
    }
}

val syncSharedKotlin by tasks.registering(Sync::class) {
    from(rootProject.file("app/src/main/java")) {
        include(
            "com/qorvhex/qobearvpn/core/AdBlockFilter.kt",
            "com/qorvhex/qobearvpn/core/ConfigArchiveExtractor.kt",
            "com/qorvhex/qobearvpn/core/OpenVpnProbePacket.kt",
            "com/qorvhex/qobearvpn/core/ProfileImporter.kt",
            "com/qorvhex/qobearvpn/core/ProfileRuntime.kt",
            "com/qorvhex/qobearvpn/data/ConnectionLogStore.kt",
            "com/qorvhex/qobearvpn/model/BypassModels.kt",
            "com/qorvhex/qobearvpn/model/CountryGeoMapper.kt",
            "com/qorvhex/qobearvpn/model/ProfileImportException.kt",
            "com/qorvhex/qobearvpn/model/TunnelBearModels.kt",
            "com/qorvhex/qobearvpn/ui/theme/QobearStrings.kt",
            "com/qorvhex/qobearvpn/ui/components/CustomProfileAuthDialog.kt",
            "com/qorvhex/qobearvpn/ui/components/DotMatrixComponents.kt",
            "com/qorvhex/qobearvpn/ui/screens/HomeScreen.kt",
            "com/qorvhex/qobearvpn/ui/screens/LogsScreen.kt",
            "com/qorvhex/qobearvpn/ui/screens/OnboardingScreen.kt",
            "com/qorvhex/qobearvpn/ui/screens/ServersScreen.kt",
        )
    }
    into(layout.buildDirectory.dir("generated/shared/kotlin"))
}

val syncSharedResources by tasks.registering(Sync::class) {
    from(rootProject.file("app/src/main/assets")) {
        include("geoip/**", "profiles/**", "proton_profiles/**")
    }
    from(rootProject.file("app/src/main/res")) {
        include("font/*.ttf")
    }
    into(layout.buildDirectory.dir("generated/shared/resources"))
    doLast {
        listOf("profiles", "proton_profiles").forEach { dirName ->
            val dir = destinationDir.resolve(dirName)
            if (dir.exists()) {
                val names = dir.listFiles()
                    ?.filter { it.isFile && it.name.endsWith(".ovpn", ignoreCase = true) }
                    ?.map { it.name }
                    ?.sorted()
                    .orEmpty()
                dir.resolve("manifest.txt").writeText(names.joinToString("\n"), Charsets.UTF_8)
            }
        }
    }
}

kotlin {
    jvmToolchain(17)
    sourceSets.named("main") {
        kotlin.srcDir(syncSharedKotlin)
        resources.srcDir(syncSharedResources)
    }
}

dependencies {
    implementation(compose.desktop.currentOs)
    implementation(compose.material3)
    implementation(compose.materialIconsExtended)
    implementation(libs.kotlinx.coroutines.core)
    implementation(libs.kotlinx.coroutines.swing)
    implementation(libs.org.json)

    testImplementation(libs.junit)
    testImplementation(libs.kotlinx.coroutines.test)
    testImplementation(libs.org.json)
}

compose.desktop {
    application {
        mainClass = "com.qorvhex.qobearvpn.desktop.MainKt"

        nativeDistributions {
            targetFormats(TargetFormat.Msi, TargetFormat.Exe)
            packageName = "QobearVPN"
            packageVersion = readDesktopVersion()
            description = "QobearVPN - OpenVPN 3 Client for Windows with DPI Bypass & Geo-Bypass"
            vendor = "Qorvhex"
            copyright = "Copyright 2026 Qorvhex"
            licenseFile.set(rootProject.file("LICENSE"))
            appResourcesRootDir.set(project.layout.projectDirectory.dir("native-libs"))

            modules(
                "java.desktop",
                "java.logging",
                "java.naming",
                "java.management",
                "jdk.crypto.ec",
                "jdk.crypto.cryptoki",
                "jdk.unsupported",
            )

            windows {
                iconFile.set(project.file("src/main/resources/qobear.ico"))
                menuGroup = "QobearVPN"
                shortcut = true
                dirChooser = true
                perUserInstall = false
                upgradeUuid = "7e8e38f9-8b9f-4e37-9a43-34848c1a2d90"
            }
        }
    }
}
