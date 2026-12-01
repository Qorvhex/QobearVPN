package com.qorvhex.qobearvpn.ui

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.net.VpnService
import android.os.Build
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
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
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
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
import androidx.compose.runtime.DisposableEffect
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
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.lifecycle.viewmodel.compose.viewModel
import com.qorvhex.qobearvpn.core.ProfileRuntime
import com.qorvhex.qobearvpn.data.ConnectionLogStore
import com.qorvhex.qobearvpn.model.ConnectionMode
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

@Composable
fun QobearApp(vm: QobearViewModel = viewModel()) {
    val context = LocalContext.current
    val catalog by vm.catalog.collectAsState()
    val settings by vm.settings.collectAsState()
    val splitConfig by vm.splitConfig.collectAsState()
    val connection by vm.connection.collectAsState()
    val probingIds by vm.probingIds.collectAsState()
    val probeTotal by vm.probeTotal.collectAsState()
    val banner by vm.bannerMessage.collectAsState()
    val apps by vm.installedApps.collectAsState()
    val appsLoading by vm.appsLoading.collectAsState()
    val logs by vm.logs.collectAsState()

    var currentTab by rememberSaveable { mutableStateOf(MainTab.CONNECT) }
    var showingLogs by rememberSaveable { mutableStateOf(false) }
    var customAuthProfileId by rememberSaveable { mutableStateOf<String?>(null) }
    val customAuthProfile = customAuthProfileId?.let { id -> catalog.profiles.firstOrNull { it.id == id } }

    val vpnPermissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) { result ->
        val pendingId = vm.pendingConnectProfileId
        val preserveAuto = vm.pendingConnectPreserveAutoFastest
        vm.pendingConnectProfileId = null
        vm.pendingConnectAccountId = null
        vm.pendingConnectPreserveAutoFastest = false
        val pendingProfile = pendingId?.let { id -> catalog.profiles.firstOrNull { it.id == id } }
        when {
            result.resultCode == Activity.RESULT_OK && pendingProfile != null ->
                vm.connectProfile(pendingProfile, preserveAutoFastest = preserveAuto)
            result.resultCode != Activity.RESULT_OK && pendingId != null -> {
                OpenVpnRuntime.clearTransientProfileCredentials(pendingId)
                vm.showBanner("VPN_DENIED")
            }
            pendingId != null -> OpenVpnRuntime.clearTransientProfileCredentials(pendingId)
        }
    }

    val notificationPermLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { _ ->
        val pendingId = vm.pendingConnectProfileId
        val preserveAuto = vm.pendingConnectPreserveAutoFastest
        val pendingProfile = pendingId?.let { id -> catalog.profiles.firstOrNull { it.id == id } }
        if (pendingProfile != null) {
            val vpnIntent = if (settings.connectionMode == ConnectionMode.VPN) VpnService.prepare(context) else null
            if (vpnIntent != null) {
                vpnPermissionLauncher.launch(vpnIntent)
            } else {
                vm.pendingConnectProfileId = null
                vm.pendingConnectAccountId = null
                vm.pendingConnectPreserveAutoFastest = false
                vm.connectProfile(pendingProfile, preserveAutoFastest = preserveAuto)
            }
        } else {
            vm.pendingConnectProfileId = null
            vm.pendingConnectAccountId = null
            vm.pendingConnectPreserveAutoFastest = false
        }
    }

    val importOvpnLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenMultipleDocuments()
    ) { uris ->
        if (uris.isNotEmpty()) vm.importOvpnUris(uris)
    }

    fun requestConnect(profile: Profile, accountId: String, preserveAutoFastest: Boolean = false) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            val granted = ContextCompat.checkSelfPermission(
                context,
                Manifest.permission.POST_NOTIFICATIONS
            ) == PackageManager.PERMISSION_GRANTED
            if (!granted) {
                vm.pendingConnectProfileId = profile.id
                vm.pendingConnectAccountId = accountId
                vm.pendingConnectPreserveAutoFastest = preserveAutoFastest
                notificationPermLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                return
            }
        }
        val vpnIntent = if (settings.connectionMode == ConnectionMode.VPN) VpnService.prepare(context) else null
        if (vpnIntent != null) {
            vm.pendingConnectProfileId = profile.id
            vm.pendingConnectAccountId = accountId
            vm.pendingConnectPreserveAutoFastest = preserveAutoFastest
            vpnPermissionLauncher.launch(vpnIntent)
        } else {
            vm.connectProfile(profile, preserveAutoFastest = preserveAutoFastest)
        }
    }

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

        DisposableEffect(palette.isDark) {
            val activity = context as? ComponentActivity
            activity?.enableEdgeToEdge(
                statusBarStyle = if (palette.isDark) {
                    SystemBarStyle.dark(android.graphics.Color.TRANSPARENT)
                } else {
                    SystemBarStyle.light(android.graphics.Color.TRANSPARENT, android.graphics.Color.TRANSPARENT)
                },
                navigationBarStyle = if (palette.isDark) {
                    SystemBarStyle.dark(android.graphics.Color.TRANSPARENT)
                } else {
                    SystemBarStyle.light(android.graphics.Color.TRANSPARENT, android.graphics.Color.TRANSPARENT)
                },
            )
            onDispose {}
        }

        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(palette.bgCanvas),
        ) {
            when {
                catalog.storageError -> {
                    Column(
                        modifier = Modifier
                            .fillMaxSize()
                            .statusBarsPadding()
                            .navigationBarsPadding()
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
                            BackHandler { showingLogs = false }
                            LogsScreen(
                                logs = logs,
                                strings = strings,
                                onCopied = { vm.showBanner("COPIED") },
                                onClear = { ConnectionLogStore.clear() },
                                onBack = { showingLogs = false },
                            )
                        } else {
                            BackHandler(enabled = currentTab != MainTab.CONNECT) {
                                currentTab = MainTab.CONNECT
                            }

                            Box(
                                modifier = Modifier
                                    .fillMaxSize()
                                    .statusBarsPadding()
                                    .navigationBarsPadding(),
                            ) {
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
                                                requestConnect(profile, accountId, preserveAutoFastest = false)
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
                                            onNeedVpnPermission = { best, acc ->
                                                requestConnect(best, acc, preserveAutoFastest = true)
                                            },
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
                                            onDismissError = { OpenVpnRuntime.clearError() },
                                            onDialClick = {
                                                if (connection.active) {
                                                    OpenVpnRuntime.disconnect(context)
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
                                                if (!openTelegramChannel(context)) {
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
                                            onImportOvpn = { importOvpnLauncher.launch(arrayOf("*/*")) },
                                        )

                                        MainTab.SPLIT -> SplitTunnelScreen(
                                            config = splitConfig,
                                            connectionActive = connection.active,
                                            apps = apps,
                                            loading = appsLoading,
                                            strings = strings,
                                            onLoadApps = vm::loadInstalledAppsIfNeeded,
                                            onSave = vm::applySplitTunnelConfig,
                                        )

                                        MainTab.SETTINGS -> SettingsScreen(
                                            catalog = catalog,
                                            settings = settings,
                                            vpnActive = connection.active,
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
                                            onSetTheme = vm::setThemeMode,
                                            onSetLanguage = vm::setLanguage,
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
                                                    requestConnect(target, OpenVpnRuntime.CUSTOM_PROFILE_CREDENTIAL)
                                                    currentTab = MainTab.CONNECT
                                                }
                                            } else {
                                                customAuthProfileId = null
                                                OpenVpnRuntime.setTransientProfileCredentials(target.id, user, pass)
                                                requestConnect(target, OpenVpnRuntime.CUSTOM_PROFILE_CREDENTIAL)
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

            // Global Notification Banner across ALL screens (Home, Servers, Split, Settings)
            AnimatedVisibility(
                visible = !banner.isNullOrBlank(),
                enter = fadeIn() + slideInVertically { -it },
                exit = fadeOut() + slideOutVertically { -it },
                modifier = Modifier
                    .align(Alignment.TopCenter)
                    .statusBarsPadding()
                    .padding(horizontal = 16.dp, vertical = 10.dp),
            ) {
                val isError = banner?.let {
                    it.contains("ERROR", true) ||
                        it.contains("FAILED", true) ||
                        it == "VPN_DENIED" ||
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

private fun openTelegramChannel(context: Context): Boolean {
    val tgUri = Uri.parse("tg://resolve?domain=Qorvhex_Channel")
    val webUri = Uri.parse("https://t.me/Qorvhex_Channel")
    val openedTg = runCatching {
        context.startActivity(Intent(Intent.ACTION_VIEW, tgUri).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        true
    }.getOrDefault(false)
    if (openedTg) return true
    return runCatching {
        context.startActivity(Intent(Intent.ACTION_VIEW, webUri).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        true
    }.getOrDefault(false)
}
