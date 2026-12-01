package com.qorvhex.qobearvpn.ui

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.ErrorOutline
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.qorvhex.qobearvpn.core.OpenVpnNative
import com.qorvhex.qobearvpn.core.ProfileRuntime
import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.model.ConnectionPhase
import com.qorvhex.qobearvpn.model.Profile
import com.qorvhex.qobearvpn.service.OpenVpnRuntime
import com.qorvhex.qobearvpn.ui.components.CustomProfileAuthDialog
import com.qorvhex.qobearvpn.ui.components.MainTab
import com.qorvhex.qobearvpn.ui.components.NothingCapsuleNavBar
import com.qorvhex.qobearvpn.ui.screens.HomeScreen
import com.qorvhex.qobearvpn.ui.screens.LogsScreen
import com.qorvhex.qobearvpn.ui.screens.OnboardingScreen
import com.qorvhex.qobearvpn.ui.screens.ServersScreen
import com.qorvhex.qobearvpn.ui.screens.SettingsScreen
import com.qorvhex.qobearvpn.ui.screens.SplitTunnelScreen
import com.qorvhex.qobearvpn.ui.theme.LocalNothingPalette
import com.qorvhex.qobearvpn.ui.theme.QobearStrings
import com.qorvhex.qobearvpn.ui.theme.QobearTheme
import kotlinx.coroutines.delay
import java.awt.Desktop
import java.awt.FileDialog
import java.awt.Frame
import java.io.File
import java.net.URI
import kotlin.concurrent.thread

@Composable
fun QobearApp(vm: QobearViewModel) {
    val catalog by vm.catalog.collectAsState()
    val settings by vm.settings.collectAsState()
    val splitConfig by vm.splitConfig.collectAsState()
    val connection by vm.connection.collectAsState()
    val probingIds by vm.probingIds.collectAsState()
    val probeTotal by vm.probeTotal.collectAsState()
    val banner by vm.bannerMessage.collectAsState()
    val logs by vm.logs.collectAsState()

    val isAdmin = remember { OpenVpnNative.available() && OpenVpnNative.isElevated() }

    var currentTab by rememberSaveable { mutableStateOf(MainTab.CONNECT) }
    var showingLogs by rememberSaveable { mutableStateOf(false) }
    var customAuthProfileId by rememberSaveable { mutableStateOf<String?>(null) }
    val customAuthProfile = customAuthProfileId?.let { id -> catalog.profiles.firstOrNull { it.id == id } }

    LaunchedEffect(banner) {
        if (!banner.isNullOrBlank()) {
            delay(4_500)
            vm.clearBanner()
        }
    }

    var handledAuthRedirect by remember { mutableStateOf(false) }
    LaunchedEffect(connection.phase, connection.error) {
        val err = connection.error
        val isAccountAuthError = connection.phase == ConnectionPhase.ERROR &&
            (err == "AUTH_FAILED" || err == "PROTON_AUTH_FAILED")
        if (isAccountAuthError && err != null) {
            if (!handledAuthRedirect) {
                handledAuthRedirect = true
                currentTab = MainTab.SETTINGS
                vm.showBanner(err)
            }
        } else if (connection.phase != ConnectionPhase.ERROR) {
            handledAuthRedirect = false
        }
    }

    QobearTheme(
        themeMode = settings.themeMode,
        language = settings.language,
    ) {
        val palette = LocalNothingPalette.current
        val strings = remember(settings.language) { QobearStrings.of(settings.language) }

        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(palette.bgCanvas),
            contentAlignment = Alignment.TopCenter,
        ) {
            Box(
                modifier = Modifier
                    .widthIn(max = 560.dp)
                    .fillMaxSize(),
            ) {
                when {
                    catalog.storageError -> {
                        Column(
                            modifier = Modifier
                                .fillMaxSize()
                                .padding(24.dp),
                            verticalArrangement = Arrangement.Center,
                            horizontalAlignment = Alignment.CenterHorizontally,
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.ErrorOutline,
                                contentDescription = null,
                                tint = palette.nothingRed,
                                modifier = Modifier.size(44.dp),
                            )
                            Spacer(Modifier.height(14.dp))
                            Text(
                                text = strings.storageErrorTitle,
                                color = palette.textPrimary,
                                fontSize = 19.sp,
                                fontWeight = FontWeight.Bold,
                            )
                            Spacer(Modifier.height(8.dp))
                            Text(
                                text = strings.storageErrorSub,
                                color = palette.textSecondary,
                                fontSize = 13.sp,
                            )
                            Spacer(Modifier.height(22.dp))
                            Button(
                                onClick = vm::resetStorage,
                                colors = ButtonDefaults.buttonColors(
                                    containerColor = palette.nothingRed,
                                    contentColor = palette.onAccent,
                                ),
                                shape = RoundedCornerShape(999.dp),
                            ) {
                                Text(strings.resetVaultAction)
                            }
                        }
                    }

                    else -> {
                        AnimatedContent(
                            targetState = settings.onboardingCompleted,
                            transitionSpec = {
                                (fadeIn(tween(320)) + scaleIn(initialScale = 0.96f, animationSpec = tween(320)))
                                    .togetherWith(fadeOut(tween(220)))
                            },
                            label = "rootOnboardingGate",
                        ) { onboarded ->
                            if (!onboarded) {
                                OnboardingScreen(
                                    initialRegion = settings.bypassRegion,
                                    initialDpiBypass = settings.dpiBypassEnabled,
                                    initialLanguage = settings.language,
                                    onLanguageChange = vm::setLanguage,
                                    onComplete = { region, dpiBypass, lang ->
                                        vm.completeOnboarding(region, dpiBypass, lang)
                                    },
                                )
                            } else if (showingLogs) {
                                LogsScreen(
                                    logs = logs,
                                    strings = strings,
                                    onCopied = { vm.showBanner("COPIED") },
                                    onClear = { ConnectionLogStore.clear() },
                                    onBack = { showingLogs = false },
                                )
                            } else {
                                Box(modifier = Modifier.fillMaxSize()) {
                                    AnimatedContent(
                                        targetState = currentTab,
                                        modifier = Modifier.fillMaxSize(),
                                        transitionSpec = {
                                            val forward = targetState.ordinal > initialState.ordinal
                                            (slideInHorizontally(tween(300)) { w -> if (forward) w / 4 else -w / 4 } +
                                                fadeIn(tween(260)))
                                                .togetherWith(
                                                    slideOutHorizontally(tween(260)) { w -> if (forward) -w / 5 else w / 5 } +
                                                        fadeOut(tween(180))
                                                )
                                        },
                                        label = "mainTabTransition",
                                    ) { tab ->
                                        fun launchProfileConnection(profile: Profile, switchToHome: Boolean = false) {
                                            val accountId = OpenVpnRuntime.resolveAccountId(
                                                profile,
                                                catalog.activeAccountId,
                                                catalog.activeProtonAccountId,
                                            )
                                            when {
                                                accountId != null -> {
                                                    vm.connectProfile(profile, preserveAutoFastest = false)
                                                    if (switchToHome) currentTab = MainTab.CONNECT
                                                }
                                                !ProfileRuntime.isTunnelBear(profile) && !ProfileRuntime.isProton(profile) -> {
                                                    vm.selectProfile(profile.id)
                                                    customAuthProfileId = profile.id
                                                }
                                                ProfileRuntime.isProton(profile) -> {
                                                    vm.selectProfile(profile.id)
                                                    vm.showBanner("PROTON_ACCOUNT_REQUIRED")
                                                    currentTab = MainTab.SETTINGS
                                                }
                                                else -> {
                                                    vm.selectProfile(profile.id)
                                                    vm.showBanner("ACCOUNT_REQUIRED")
                                                    currentTab = MainTab.SETTINGS
                                                }
                                            }
                                        }

                                        fun triggerAutoBest(switchToHome: Boolean = false) {
                                            if (switchToHome) currentTab = MainTab.CONNECT
                                            vm.connectAutoBest(
                                                onNeedCustomAuth = { customAuthProfileId = it.id },
                                                onNeedTunnelBearAccount = { currentTab = MainTab.SETTINGS },
                                            )
                                        }

                                        when (tab) {
                                            MainTab.CONNECT -> HomeScreen(
                                                catalog = catalog,
                                                settings = settings,
                                                connection = connection,
                                                probingIds = probingIds,
                                                probeTotal = probeTotal,
                                                strings = strings,
                                                onDismissError = {
                                                    if (connection.error == "ELEVATION_REQUIRED") {
                                                        vm.relaunchAsAdmin()
                                                    } else {
                                                        OpenVpnRuntime.clearError()
                                                    }
                                                },
                                                onDialClick = {
                                                    if (connection.active) {
                                                        OpenVpnRuntime.disconnect()
                                                    } else if (settings.autoFastestSelected) {
                                                        triggerAutoBest(switchToHome = false)
                                                    } else {
                                                        val selected = catalog.profiles.firstOrNull { it.id == catalog.selectedProfileId }
                                                            ?: catalog.profiles.firstOrNull()
                                                        if (selected == null) {
                                                            vm.showBanner("NO_PROFILES")
                                                        } else {
                                                            launchProfileConnection(selected)
                                                        }
                                                    }
                                                },
                                                onOpenServers = { currentTab = MainTab.SERVERS },
                                                onPingSelected = vm::pingSingle,
                                                onOpenTelegram = {
                                                    if (!openTelegramChannel()) {
                                                        vm.showBanner("NO_INTENT_APP")
                                                    }
                                                },
                                                onOpenAccountSettings = { currentTab = MainTab.SETTINGS },
                                                onRetryCustomAuth = { failedId ->
                                                    OpenVpnRuntime.clearError()
                                                    val targetId = failedId ?: catalog.selectedProfileId
                                                    val target = catalog.profiles.firstOrNull { it.id == targetId }
                                                    if (target != null && !target.selfContained &&
                                                        !ProfileRuntime.isTunnelBear(target) && !ProfileRuntime.isProton(target)
                                                    ) {
                                                        customAuthProfileId = target.id
                                                    }
                                                },
                                            )

                                            MainTab.SERVERS -> ServersScreen(
                                                catalog = catalog,
                                                settings = settings,
                                                connection = connection,
                                                probingIds = probingIds,
                                                probeTotal = probeTotal,
                                                strings = strings,
                                                onFilterChange = vm::setLastServerFilter,
                                                onToggleSortFastest = { vm.setSortByFastest(!settings.sortByFastest) },
                                                onToggleOnlyReachable = { vm.setOnlyReachable(!settings.onlyReachable) },
                                                onPingAll = vm::pingAll,
                                                onPingSingle = vm::pingSingle,
                                                onSelectAndConnect = { profile ->
                                                    launchProfileConnection(profile, switchToHome = true)
                                                },
                                                onAutoBest = {
                                                    triggerAutoBest(switchToHome = true)
                                                },
                                                onToggleFavorite = { vm.toggleFavorite(it.id) },
                                                onDeleteCustom = { vm.removeCustomProfile(it.id) },
                                                onDeleteCustomBatch = vm::removeCustomProfiles,
                                                onImportOvpn = {
                                                    pickOvpnFiles(strings.importOvpn) { files ->
                                                        if (files.isNotEmpty()) vm.importOvpnFiles(files)
                                                    }
                                                },
                                            )

                                            MainTab.SPLIT -> SplitTunnelScreen(
                                                config = splitConfig,
                                                connectionActive = connection.active,
                                                strings = strings,
                                                onSave = vm::applySplitTunnelConfig,
                                            )

                                            MainTab.SETTINGS -> SettingsScreen(
                                                catalog = catalog,
                                                settings = settings,
                                                vpnActive = connection.active,
                                                isAdmin = isAdmin,
                                                strings = strings,
                                                onSaveAccount = vm::saveAccount,
                                                onSelectAccount = vm::selectAccount,
                                                onRemoveAccount = vm::removeAccount,
                                                onSelectBypassRegion = vm::setBypassRegion,
                                                onSetDns = vm::setDns,
                                                onSetLanBypass = vm::setLanBypass,
                                                onSetAutoReconnect = vm::setAutoReconnect,
                                                onSetDpiBypass = vm::setDpiBypassEnabled,
                                                onSetAdBlock = vm::setAdBlockEnabled,
                                                onSetConnectionMode = vm::setConnectionMode,
                                                onSetProxyPort = vm::setProxyPort,
                                                onSetAutoSystemProxy = vm::setAutoSystemProxy,
                                                onSetMinimizeToTray = vm::setMinimizeToTray,
                                                onSetTheme = vm::setThemeMode,
                                                onSetLanguage = vm::setLanguage,
                                                onRelaunchAdmin = vm::relaunchAsAdmin,
                                                onOpenLogs = { showingLogs = true },
                                                onReportBanner = vm::showBanner,
                                            )
                                        }
                                    }

                                    customAuthProfile?.let { target ->
                                        CustomProfileAuthDialog(
                                            profile = target,
                                            strings = strings,
                                            onDismiss = { customAuthProfileId = null },
                                            onSubmit = { user, pass, savePassword ->
                                                if (savePassword) {
                                                    vm.saveCustomProfileCredentials(target.id, user, pass) {
                                                        customAuthProfileId = null
                                                        vm.connectProfile(target)
                                                        currentTab = MainTab.CONNECT
                                                    }
                                                } else {
                                                    customAuthProfileId = null
                                                    OpenVpnRuntime.setTransientProfileCredentials(target.id, user, pass)
                                                    vm.connectProfile(target)
                                                    currentTab = MainTab.CONNECT
                                                }
                                            },
                                        )
                                    }

                                    NothingCapsuleNavBar(
                                        selected = currentTab,
                                        strings = strings,
                                        onSelect = { currentTab = it },
                                        modifier = Modifier.align(Alignment.BottomCenter),
                                    )
                                }
                            }
                        }
                    }
                }

                AnimatedVisibility(
                    visible = !banner.isNullOrBlank(),
                    enter = fadeIn() + slideInVertically { -it },
                    exit = fadeOut() + slideOutVertically { -it },
                    modifier = Modifier
                        .align(Alignment.TopCenter)
                        .padding(horizontal = 16.dp, vertical = 10.dp),
                ) {
                    val isError = banner?.let {
                        it.contains("ERROR", true) ||
                            it.contains("FAILED", true) ||
                            it == "ELEVATION_REQUIRED" ||
                            it == "ACCOUNT_REQUIRED" ||
                            it == "PROTON_ACCOUNT_REQUIRED" ||
                            it == "NO_PROFILES" ||
                            it == "NO_INTENT_APP"
                    } == true
                    Surface(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(16.dp))
                            .clickable { vm.clearBanner() },
                        color = palette.surfaceElevated,
                        shape = RoundedCornerShape(16.dp),
                        border = BorderStroke(1.dp, if (isError) palette.nothingRed else palette.statusConnected),
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 14.dp, vertical = 12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Icon(
                                imageVector = if (isError) Icons.Rounded.ErrorOutline else Icons.Rounded.Info,
                                contentDescription = null,
                                tint = if (isError) palette.nothingRed else palette.statusConnected,
                                modifier = Modifier.size(18.dp),
                            )
                            Spacer(Modifier.width(10.dp))
                            Text(
                                text = strings.bannerText(banner),
                                color = palette.textPrimary,
                                fontSize = 12.sp,
                                modifier = Modifier.weight(1f),
                            )
                            Icon(
                                imageVector = Icons.Rounded.Close,
                                contentDescription = "Dismiss",
                                tint = palette.textSecondary,
                                modifier = Modifier.size(16.dp),
                            )
                        }
                    }
                }
            }
        }
    }
}

private fun openTelegramChannel(): Boolean =
    runCatching {
        Desktop.getDesktop().browse(URI("https://t.me/Qorvhex_Channel"))
        true
    }.getOrDefault(false)

private fun pickOvpnFiles(title: String, onPicked: (List<File>) -> Unit) {
    thread(name = "qobear-file-picker", isDaemon = true) {
        val dialog = FileDialog(null as Frame?, title, FileDialog.LOAD).apply {
            isMultipleMode = true
            setFilenameFilter { _, name ->
                name.endsWith(".ovpn", true) ||
                    name.endsWith(".ovpn.txt", true) ||
                    name.endsWith(".zip", true)
            }
            isVisible = true
        }
        val files = dialog.files?.toList().orEmpty()
        onPicked(files)
    }
}
