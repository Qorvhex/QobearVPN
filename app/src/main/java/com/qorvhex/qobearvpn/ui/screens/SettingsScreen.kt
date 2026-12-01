package com.qorvhex.qobearvpn.ui.screens

import android.content.Intent
import android.net.Uri
import android.os.PowerManager
import android.provider.Settings
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.HelpOutline
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.BatteryChargingFull
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.Edit
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.OpenInNew
import androidx.compose.material.icons.rounded.Security
import androidx.compose.material.icons.rounded.Terminal
import androidx.compose.material.icons.rounded.Visibility
import androidx.compose.material.icons.rounded.VisibilityOff
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.qorvhex.qobearvpn.core.AccountVerifyResult
import com.qorvhex.qobearvpn.data.AppSettings
import com.qorvhex.qobearvpn.data.QobearCatalog
import com.qorvhex.qobearvpn.model.Account
import com.qorvhex.qobearvpn.model.AccountProvider
import com.qorvhex.qobearvpn.model.AppLanguage
import com.qorvhex.qobearvpn.model.AppThemeMode
import com.qorvhex.qobearvpn.model.AuthState
import com.qorvhex.qobearvpn.model.BypassRegion
import com.qorvhex.qobearvpn.model.ConnectionMode
import com.qorvhex.qobearvpn.model.DnsPreset
import com.qorvhex.qobearvpn.ui.components.BypassRegionSheet
import com.qorvhex.qobearvpn.ui.theme.DotMatrixFamily
import com.qorvhex.qobearvpn.ui.theme.LocalNothingPalette
import com.qorvhex.qobearvpn.ui.theme.QobearStrings
import com.qorvhex.qobearvpn.ui.theme.SpaceMonoFamily
import com.qorvhex.qobearvpn.ui.theme.VazirmatnFamily

@Composable
fun SettingsScreen(
    catalog: QobearCatalog,
    settings: AppSettings,
    vpnActive: Boolean,
    strings: QobearStrings,
    onVerifyAndSaveAccount: (
        id: String?,
        provider: AccountProvider,
        user: String,
        pass: String,
        forceUnverified: Boolean,
        onResult: (AccountVerifyResult) -> Unit,
    ) -> Unit,
    onSelectAccount: (String) -> Unit,
    onRemoveAccount: (String) -> Unit,
    onSelectBypassRegion: (BypassRegion) -> Unit,
    onSetDns: (DnsPreset, String) -> Unit,
    onSetLanBypass: (Boolean) -> Unit,
    onSetAutoReconnect: (Boolean) -> Unit,
    onSetDpiBypass: (Boolean) -> Unit,
    onSetAdBlock: (Boolean) -> Unit,
    onSetConnectionMode: (ConnectionMode) -> Unit,
    onSetProxyPort: (Int) -> Unit,
    onSetTheme: (AppThemeMode) -> Unit,
    onSetLanguage: (AppLanguage) -> Unit,
    onOpenLogs: () -> Unit,
    onReportBanner: (String) -> Unit,
) {
    val palette = LocalNothingPalette.current
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val powerManager = remember(context) { context.getSystemService(PowerManager::class.java) }
    var batteryExempt by remember {
        mutableStateOf(powerManager?.isIgnoringBatteryOptimizations(context.packageName) == true)
    }

    DisposableEffect(lifecycleOwner, powerManager) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                batteryExempt = powerManager?.isIgnoringBatteryOptimizations(context.packageName) == true
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    var editingAccount by remember { mutableStateOf<Account?>(null) }
    var dialogProvider by remember { mutableStateOf(AccountProvider.TUNNELBEAR) }
    var showAccountDialog by remember { mutableStateOf(false) }
    var guideProvider by remember { mutableStateOf<AccountProvider?>(null) }
    var showBypassSheet by remember { mutableStateOf(false) }
    var showCustomDnsDialog by remember { mutableStateOf(false) }
    var showProxyPortDialog by remember { mutableStateOf(false) }

    if (showBypassSheet && !vpnActive) {
        BypassRegionSheet(
            current = settings.bypassRegion,
            strings = strings,
            onSelect = onSelectBypassRegion,
            onDismiss = { showBypassSheet = false },
        )
    }

    if (showAccountDialog) {
        AccountEditorDialog(
            provider = editingAccount?.provider ?: dialogProvider,
            existing = editingAccount,
            strings = strings,
            onDismiss = { showAccountDialog = false },
            onOpenGuide = { prov -> guideProvider = prov },
            onVerifyAndSave = { u, p, forceUnverified, onDone ->
                val targetProvider = editingAccount?.provider ?: dialogProvider
                onVerifyAndSaveAccount(editingAccount?.id, targetProvider, u, p, forceUnverified) { res ->
                    onDone(res)
                    if (res is AccountVerifyResult.Verified) {
                        showAccountDialog = false
                    }
                }
            },
        )
    }

    guideProvider?.let { prov ->
        AccountGuideDialog(
            provider = prov,
            strings = strings,
            onReportBanner = onReportBanner,
            onDismiss = { guideProvider = null },
        )
    }

    if (showCustomDnsDialog && !vpnActive) {
        CustomDnsDialog(
            initial = settings.customDns,
            strings = strings,
            onDismiss = { showCustomDnsDialog = false },
            onSave = { raw ->
                onSetDns(DnsPreset.CUSTOM, raw)
                showCustomDnsDialog = false
            },
        )
    }

    if (showProxyPortDialog && !vpnActive) {
        ProxyPortDialog(
            initialPort = settings.proxyPort,
            strings = strings,
            onDismiss = { showProxyPortDialog = false },
            onSave = { port ->
                onSetProxyPort(port)
                showProxyPortDialog = false
            },
        )
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp),
    ) {
        Spacer(Modifier.height(10.dp))
        Text(
            text = strings.settingsTitle,
            style = TextStyle(
                fontFamily = if (strings.fa) VazirmatnFamily else DotMatrixFamily,
                fontWeight = FontWeight.Bold,
                fontSize = 20.sp,
                color = palette.textPrimary,
            ),
        )
        Spacer(Modifier.height(14.dp))

        // TunnelBear Accounts Section
        SectionHeader(strings.sectionAccount)
        ProviderAccountsCard(
            accounts = catalog.accountsFor(AccountProvider.TUNNELBEAR),
            activeAccountId = catalog.activeAccountId,
            addLabel = strings.addAccount,
            strings = strings,
            onSelect = onSelectAccount,
            onEdit = { acc ->
                editingAccount = acc
                dialogProvider = AccountProvider.TUNNELBEAR
                showAccountDialog = true
            },
            onRemove = onRemoveAccount,
            onAdd = {
                editingAccount = null
                dialogProvider = AccountProvider.TUNNELBEAR
                showAccountDialog = true
            },
        )

        Spacer(Modifier.height(16.dp))

        // Proton VPN OpenVPN Accounts Section
        SectionHeader(strings.sectionProtonAccount)
        ProviderAccountsCard(
            accounts = catalog.accountsFor(AccountProvider.PROTON),
            activeAccountId = catalog.activeProtonAccountId,
            addLabel = strings.addProtonAccount,
            strings = strings,
            onSelect = onSelectAccount,
            onEdit = { acc ->
                editingAccount = acc
                dialogProvider = AccountProvider.PROTON
                showAccountDialog = true
            },
            onRemove = onRemoveAccount,
            onAdd = {
                editingAccount = null
                dialogProvider = AccountProvider.PROTON
                showAccountDialog = true
            },
        )

        Spacer(Modifier.height(16.dp))
        SectionHeader(strings.sectionNetwork)
        Surface(
            color = palette.surfaceCard,
            shape = RoundedCornerShape(20.dp),
            border = BorderStroke(1.dp, palette.borderHairline),
            modifier = Modifier.fillMaxWidth(),
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                if (vpnActive) {
                    Surface(
                        color = palette.surfaceElevated,
                        shape = RoundedCornerShape(12.dp),
                        border = BorderStroke(1.dp, palette.borderHairline),
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 9.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.Lock,
                                contentDescription = null,
                                tint = palette.textSecondary,
                                modifier = Modifier.size(16.dp),
                            )
                            Spacer(Modifier.width(8.dp))
                            Text(
                                text = strings.vpnConnectedLockedHint,
                                color = palette.textSecondary,
                                fontSize = 11.sp,
                            )
                        }
                    }
                }

                // Connection Mode: VPN vs Proxy (SOCKS5 + HTTP)
                Text(
                    text = strings.connectionModeLabel,
                    color = if (vpnActive) palette.disabledText else palette.textSecondary,
                    fontSize = 12.sp,
                )
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    listOf(
                        ConnectionMode.VPN to strings.modeVpnLabel,
                        ConnectionMode.PROXY to strings.modeProxyLabel,
                    ).forEach { (mode, label) ->
                        val active = settings.connectionMode == mode
                        Surface(
                            modifier = Modifier
                                .weight(1f)
                                .clip(RoundedCornerShape(999.dp))
                                .clickable(enabled = !vpnActive) { onSetConnectionMode(mode) },
                            color = when {
                                vpnActive -> palette.disabledSurface
                                active -> palette.nothingRed
                                else -> palette.surfaceElevated
                            },
                            shape = RoundedCornerShape(999.dp),
                            border = if (vpnActive) BorderStroke(1.dp, palette.borderHairline) else null,
                        ) {
                            Text(
                                text = label,
                                color = when {
                                    vpnActive -> palette.disabledText
                                    active -> palette.onAccent
                                    else -> palette.textPrimary
                                },
                                fontSize = 11.sp,
                                fontWeight = FontWeight.Medium,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.padding(vertical = 9.dp, horizontal = 10.dp),
                            )
                        }
                    }
                }

                // Proxy Port Editor Row (default 10808, SOCKS5 + HTTP)
                if (settings.connectionMode == ConnectionMode.PROXY) {
                    Surface(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(14.dp))
                            .clickable(enabled = !vpnActive) { showProxyPortDialog = true },
                        color = if (vpnActive) palette.disabledSurface else palette.surfaceElevated,
                        shape = RoundedCornerShape(14.dp),
                        border = BorderStroke(1.dp, palette.borderHairline),
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    text = strings.proxyPortLabel,
                                    color = if (vpnActive) palette.disabledText else palette.textPrimary,
                                    fontSize = 13.sp,
                                    fontWeight = FontWeight.Medium,
                                )
                                Spacer(Modifier.height(2.dp))
                                Text(
                                    text = strings.proxyEndpointHint(settings.proxyPort),
                                    color = if (vpnActive) palette.disabledText else palette.textSecondary,
                                    fontSize = 11.sp,
                                )
                            }
                            Text(
                                text = ":${settings.proxyPort}",
                                style = TextStyle(
                                    fontFamily = SpaceMonoFamily,
                                    fontSize = 14.sp,
                                    fontWeight = FontWeight.Bold,
                                    color = if (vpnActive) palette.disabledText else palette.nothingRed,
                                    fontFeatureSettings = "tnum",
                                ),
                            )
                            Spacer(Modifier.width(4.dp))
                            Icon(
                                imageVector = Icons.Rounded.Edit,
                                contentDescription = null,
                                tint = if (vpnActive) palette.disabledText else palette.textSecondary,
                                modifier = Modifier.size(16.dp),
                            )
                        }
                    }
                }

                // AdBlock Toggle
                ToggleRow(
                    label = strings.adBlockLabel,
                    checked = settings.adBlockEnabled,
                    onCheckedChange = onSetAdBlock,
                    subtitle = strings.adBlockSub,
                    enabled = !vpnActive,
                )

                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(12.dp))
                        .clickable(enabled = !vpnActive) { showBypassSheet = true }
                        .padding(vertical = 4.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = settings.bypassRegion.flag,
                        fontSize = 22.sp,
                        modifier = Modifier.alpha(if (vpnActive) 0.45f else 1f),
                    )
                    Spacer(Modifier.width(10.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = strings.regionTitle(settings.bypassRegion),
                            color = if (vpnActive) palette.disabledText else palette.textPrimary,
                            fontSize = 14.sp,
                            fontWeight = FontWeight.Bold,
                        )
                        Text(
                            text = strings.regionDesc(settings.bypassRegion),
                            color = if (vpnActive) palette.disabledText else palette.textSecondary,
                            fontSize = 11.sp,
                        )
                    }
                    Icon(
                        imageVector = Icons.Rounded.ChevronRight,
                        contentDescription = null,
                        tint = if (vpnActive) palette.disabledText else palette.textSecondary,
                    )
                }

                // DNS Selector Capsules
                Text(
                    text = strings.dnsLabel,
                    color = if (vpnActive) palette.disabledText else palette.textSecondary,
                    fontSize = 12.sp,
                )
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    DnsPreset.entries.forEach { preset ->
                        val active = settings.dnsPreset == preset
                        Surface(
                            modifier = Modifier
                                .clip(RoundedCornerShape(999.dp))
                                .clickable(enabled = !vpnActive) {
                                    if (preset == DnsPreset.CUSTOM) showCustomDnsDialog = true
                                    else onSetDns(preset, settings.customDns)
                                },
                            color = when {
                                vpnActive -> palette.disabledSurface
                                active -> palette.nothingRed
                                else -> palette.surfaceElevated
                            },
                            shape = RoundedCornerShape(999.dp),
                            border = if (vpnActive) BorderStroke(1.dp, palette.borderHairline) else null,
                        ) {
                            Text(
                                text = preset.id.uppercase(),
                                style = TextStyle(
                                    fontFamily = SpaceMonoFamily,
                                    fontSize = 11.sp,
                                    color = when {
                                        vpnActive -> palette.disabledText
                                        active -> palette.onAccent
                                        else -> palette.textPrimary
                                    },
                                ),
                                modifier = Modifier.padding(horizontal = 12.dp, vertical = 7.dp),
                            )
                        }
                    }
                }

                ToggleRow(strings.lanBypassLabel, settings.lanBypass, onSetLanBypass, enabled = !vpnActive)
                ToggleRow(strings.autoReconnectLabel, settings.autoReconnect, onSetAutoReconnect, enabled = true)
                ToggleRow(
                    label = strings.dpiBypassLabel,
                    checked = settings.dpiBypassEnabled,
                    onCheckedChange = onSetDpiBypass,
                    subtitle = strings.dpiBypassSub,
                    enabled = !vpnActive,
                )

                // Always-on VPN & Kill Switch system settings
                ActionRow(
                    icon = Icons.Rounded.Security,
                    title = strings.alwaysOnSystem,
                    onClick = {
                        runCatching { context.startActivity(Intent(Settings.ACTION_VPN_SETTINGS)) }
                            .onFailure { onReportBanner("NO_INTENT_APP") }
                    },
                )

                // Battery optimization exemption
                ActionRow(
                    icon = Icons.Rounded.BatteryChargingFull,
                    title = if (batteryExempt) strings.batteryExemptActive else strings.batteryOpt,
                    accent = if (batteryExempt) palette.statusConnected else palette.nothingRed,
                    onClick = {
                        if (batteryExempt) {
                            onReportBanner("BATTERY_ALREADY_EXEMPT")
                        } else {
                            val popupIntent = Intent(
                                Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS,
                                Uri.parse("package:${context.packageName}"),
                            )
                            runCatching { context.startActivity(popupIntent) }.onFailure {
                                runCatching {
                                    context.startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
                                }.onFailure { onReportBanner("NO_INTENT_APP") }
                            }
                        }
                    },
                )
            }
        }

        Spacer(Modifier.height(16.dp))
        SectionHeader(strings.sectionAppearance)
        Surface(
            color = palette.surfaceCard,
            shape = RoundedCornerShape(20.dp),
            border = BorderStroke(1.dp, palette.borderHairline),
            modifier = Modifier.fillMaxWidth(),
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text(strings.themeLabel, color = palette.textSecondary, fontSize = 12.sp)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    listOf(
                        AppThemeMode.DARK to if (strings.fa) "دارک Nothing" else "Nothing Dark",
                        AppThemeMode.LIGHT to if (strings.fa) "لایت کاغذی" else "Paper Light",
                        AppThemeMode.SYSTEM to if (strings.fa) "سیستم" else "System",
                    ).forEach { (mode, label) ->
                        val active = settings.themeMode == mode
                        Surface(
                            modifier = Modifier
                                .weight(1f)
                                .clip(RoundedCornerShape(999.dp))
                                .clickable { onSetTheme(mode) },
                            color = if (active) palette.nothingRed else palette.surfaceElevated,
                            shape = RoundedCornerShape(999.dp),
                        ) {
                            Text(
                                text = label,
                                color = if (active) palette.onAccent else palette.textPrimary,
                                fontSize = 11.sp,
                                fontWeight = FontWeight.Medium,
                                modifier = Modifier.padding(vertical = 8.dp, horizontal = 8.dp),
                            )
                        }
                    }
                }

                Text(strings.languageLabel, color = palette.textSecondary, fontSize = 12.sp)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    listOf(AppLanguage.FA to "فارسی", AppLanguage.EN to "English").forEach { (lang, label) ->
                        val active = settings.language == lang
                        Surface(
                            modifier = Modifier
                                .weight(1f)
                                .clip(RoundedCornerShape(999.dp))
                                .clickable { onSetLanguage(lang) },
                            color = if (active) palette.nothingRed else palette.surfaceElevated,
                            shape = RoundedCornerShape(999.dp),
                        ) {
                            Text(
                                text = label,
                                color = if (active) palette.onAccent else palette.textPrimary,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.Medium,
                                modifier = Modifier.padding(vertical = 8.dp, horizontal = 12.dp),
                            )
                        }
                    }
                }

                ActionRow(
                    icon = Icons.Rounded.Terminal,
                    title = strings.viewLogs,
                    onClick = onOpenLogs,
                )
            }
        }

        Spacer(Modifier.height(96.dp))
    }
}

@Composable
private fun ProviderAccountsCard(
    accounts: List<Account>,
    activeAccountId: String?,
    addLabel: String,
    strings: QobearStrings,
    onSelect: (String) -> Unit,
    onEdit: (Account) -> Unit,
    onRemove: (String) -> Unit,
    onAdd: () -> Unit,
) {
    val palette = LocalNothingPalette.current
    Surface(
        color = palette.surfaceCard,
        shape = RoundedCornerShape(20.dp),
        border = BorderStroke(1.dp, palette.borderHairline),
        modifier = Modifier.fillMaxWidth(),
    ) {
        Column(modifier = Modifier.padding(14.dp)) {
            accounts.forEach { acc ->
                val active = acc.id == activeAccountId
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(12.dp))
                        .clickable { onSelect(acc.id) }
                        .padding(vertical = 8.dp, horizontal = 6.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Icon(
                        imageVector = Icons.Rounded.CheckCircle,
                        contentDescription = null,
                        tint = if (active) palette.nothingRed else palette.borderHairline,
                        modifier = Modifier.size(18.dp),
                    )
                    Spacer(Modifier.width(10.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = acc.username,
                            style = TextStyle(
                                fontFamily = SpaceMonoFamily,
                                fontSize = 13.sp,
                                color = palette.textPrimary,
                            ),
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                        if (!acc.lastError.isNullOrBlank()) {
                            Text(
                                text = strings.errorMessage(acc.lastError),
                                color = palette.nothingRed,
                                fontSize = 11.sp,
                            )
                        } else if (acc.auth == AuthState.ACCEPTED) {
                            Text(
                                text = strings.accountVerifiedBadge,
                                color = palette.statusConnected,
                                fontSize = 10.sp,
                            )
                        }
                    }
                    IconButton(
                        onClick = { onEdit(acc) },
                        modifier = Modifier.size(34.dp),
                    ) {
                        Icon(Icons.Rounded.Edit, contentDescription = null, tint = palette.textSecondary, modifier = Modifier.size(17.dp))
                    }
                    IconButton(
                        onClick = { onRemove(acc.id) },
                        modifier = Modifier.size(34.dp),
                    ) {
                        Icon(Icons.Rounded.DeleteOutline, contentDescription = null, tint = palette.textSecondary, modifier = Modifier.size(18.dp))
                    }
                }
            }

            if (accounts.isNotEmpty()) Spacer(Modifier.height(6.dp))
            Surface(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .clickable(onClick = onAdd),
                color = palette.surfaceElevated,
                shape = RoundedCornerShape(14.dp),
            ) {
                Row(
                    modifier = Modifier.padding(vertical = 11.dp),
                    horizontalArrangement = Arrangement.Center,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Icon(Icons.Rounded.Add, contentDescription = null, tint = palette.nothingRed, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                    Text(text = addLabel, color = palette.textPrimary, fontSize = 13.sp, fontWeight = FontWeight.Medium)
                }
            }
        }
    }
}

@Composable
private fun SectionHeader(title: String) {
    val palette = LocalNothingPalette.current
    Text(
        text = title,
        color = palette.textSecondary,
        fontSize = 12.sp,
        fontWeight = FontWeight.Bold,
        modifier = Modifier.padding(start = 4.dp, bottom = 6.dp),
    )
}

@Composable
private fun ToggleRow(
    label: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit,
    subtitle: String? = null,
    enabled: Boolean = true,
) {
    val palette = LocalNothingPalette.current
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = label,
                color = if (enabled) palette.textPrimary else palette.disabledText,
                fontSize = 13.sp,
            )
            if (!subtitle.isNullOrBlank()) {
                Spacer(Modifier.height(2.dp))
                Text(
                    text = subtitle,
                    color = if (enabled) palette.textSecondary else palette.disabledText,
                    fontSize = 11.sp,
                )
            }
        }
        Spacer(Modifier.width(8.dp))
        Switch(
            checked = checked,
            onCheckedChange = onCheckedChange,
            enabled = enabled,
            colors = SwitchDefaults.colors(
                checkedThumbColor = palette.onAccent,
                checkedTrackColor = palette.nothingRed,
                disabledCheckedThumbColor = palette.disabledText,
                disabledCheckedTrackColor = palette.disabledSurface,
                disabledUncheckedThumbColor = palette.disabledText,
                disabledUncheckedTrackColor = palette.disabledSurface,
                disabledCheckedBorderColor = palette.borderHairline,
                disabledUncheckedBorderColor = palette.borderHairline,
            ),
        )
    }
}

@Composable
private fun ActionRow(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    title: String,
    accent: androidx.compose.ui.graphics.Color = LocalNothingPalette.current.nothingRed,
    onClick: () -> Unit,
) {
    val palette = LocalNothingPalette.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .clickable(onClick = onClick)
            .padding(vertical = 8.dp, horizontal = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(icon, contentDescription = null, tint = accent, modifier = Modifier.size(19.dp))
        Spacer(Modifier.width(10.dp))
        Text(text = title, color = palette.textPrimary, fontSize = 13.sp, modifier = Modifier.weight(1f))
        Icon(Icons.Rounded.ChevronRight, contentDescription = null, tint = palette.textSecondary)
    }
}

@Composable
private fun AccountEditorDialog(
    provider: AccountProvider,
    existing: Account?,
    strings: QobearStrings,
    onDismiss: () -> Unit,
    onOpenGuide: (AccountProvider) -> Unit,
    onVerifyAndSave: (
        user: String,
        pass: String,
        forceUnverified: Boolean,
        onDone: (AccountVerifyResult) -> Unit,
    ) -> Unit,
) {
    val palette = LocalNothingPalette.current
    var user by remember { mutableStateOf(existing?.username.orEmpty()) }
    var pass by remember { mutableStateOf("") }
    var visible by remember { mutableStateOf(false) }
    var verifying by remember { mutableStateOf(false) }
    var errorMsg by remember { mutableStateOf<String?>(null) }
    var allowUnverifiedFallback by remember { mutableStateOf(false) }

    val valid = user.isNotBlank() && pass.isNotEmpty()
    val titleText = if (provider == AccountProvider.PROTON) {
        strings.enterProtonCredentialsTitle
    } else {
        strings.enterCredentialsTitle
    }
    val userLabel = if (provider == AccountProvider.PROTON) {
        strings.protonUsernameLabel
    } else {
        strings.usernameLabel
    }
    val passLabel = if (provider == AccountProvider.PROTON) {
        strings.protonPasswordLabel
    } else {
        strings.passwordLabel
    }
    val guideLabel = if (provider == AccountProvider.PROTON) {
        strings.protonGuideButton
    } else {
        strings.tbGuideButton
    }

    AlertDialog(
        onDismissRequest = { if (!verifying) onDismiss() },
        containerColor = palette.surfaceCard,
        title = {
            Text(
                text = titleText,
                color = palette.textPrimary,
                fontSize = 16.sp,
                fontWeight = FontWeight.Bold,
            )
        },
        text = {
            Column(
                verticalArrangement = Arrangement.spacedBy(10.dp),
                modifier = Modifier.verticalScroll(rememberScrollState()),
            ) {
                OutlinedTextField(
                    value = user,
                    onValueChange = {
                        user = it
                        errorMsg = null
                        allowUnverifiedFallback = false
                    },
                    label = { Text(userLabel) },
                    enabled = !verifying,
                    singleLine = true,
                )
                OutlinedTextField(
                    value = pass,
                    onValueChange = {
                        pass = it
                        errorMsg = null
                        allowUnverifiedFallback = false
                    },
                    label = { Text(passLabel) },
                    enabled = !verifying,
                    singleLine = true,
                    visualTransformation = if (visible) VisualTransformation.None else PasswordVisualTransformation(),
                    trailingIcon = {
                        IconButton(onClick = { visible = !visible }, enabled = !verifying) {
                            Icon(
                                if (visible) Icons.Rounded.VisibilityOff else Icons.Rounded.Visibility,
                                contentDescription = null,
                            )
                        }
                    },
                )

                if (verifying) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        CircularProgressIndicator(
                            modifier = Modifier.size(16.dp),
                            strokeWidth = 2.dp,
                            color = palette.nothingRed,
                        )
                        Text(
                            text = strings.verifyingAccount,
                            color = palette.textSecondary,
                            fontSize = 12.sp,
                        )
                    }
                }

                errorMsg?.let { msg ->
                    Text(
                        text = msg,
                        color = palette.nothingRed,
                        fontSize = 12.sp,
                    )
                }

                if (allowUnverifiedFallback && valid && !verifying) {
                    TextButton(
                        onClick = {
                            verifying = true
                            onVerifyAndSave(user.trim(), pass, true) { res ->
                                verifying = false
                                if (res is AccountVerifyResult.NetworkError) {
                                    errorMsg = strings.accountVerifyNetworkErr(res.reason)
                                }
                            }
                        },
                    ) {
                        Text(
                            text = strings.saveWithoutVerify,
                            color = palette.textSecondary,
                            fontSize = 12.sp,
                        )
                    }
                }

                OutlinedButton(
                    onClick = { onOpenGuide(provider) },
                    enabled = !verifying,
                    shape = RoundedCornerShape(14.dp),
                    border = BorderStroke(1.dp, palette.borderHairline),
                    colors = ButtonDefaults.outlinedButtonColors(contentColor = palette.textPrimary),
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Icon(
                        imageVector = Icons.AutoMirrored.Rounded.HelpOutline,
                        contentDescription = null,
                        tint = palette.nothingRed,
                        modifier = Modifier.size(17.dp),
                    )
                    Spacer(Modifier.width(8.dp))
                    Text(
                        text = guideLabel,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.Medium,
                    )
                }
            }
        },
        confirmButton = {
            Button(
                onClick = {
                    if (valid && !verifying) {
                        verifying = true
                        errorMsg = null
                        allowUnverifiedFallback = false
                        onVerifyAndSave(user.trim(), pass, false) { result ->
                            verifying = false
                            when (result) {
                                AccountVerifyResult.Verified -> Unit
                                AccountVerifyResult.AuthFailed -> {
                                    errorMsg = strings.accountVerifyInvalid
                                    allowUnverifiedFallback = false
                                }
                                is AccountVerifyResult.NetworkError -> {
                                    errorMsg = strings.accountVerifyNetworkErr(result.reason)
                                    allowUnverifiedFallback = true
                                }
                            }
                        }
                    }
                },
                enabled = valid && !verifying,
                colors = ButtonDefaults.buttonColors(
                    containerColor = palette.nothingRed,
                    contentColor = palette.onAccent,
                    disabledContainerColor = palette.disabledSurface,
                    disabledContentColor = palette.disabledText,
                ),
            ) {
                Text(strings.verifyAndSave)
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss, enabled = !verifying) {
                Text(strings.cancelAction, color = palette.textSecondary)
            }
        },
    )
}

@Composable
private fun AccountGuideDialog(
    provider: AccountProvider,
    strings: QobearStrings,
    onReportBanner: (String) -> Unit,
    onDismiss: () -> Unit,
) {
    val palette = LocalNothingPalette.current
    val context = LocalContext.current
    val title = if (provider == AccountProvider.PROTON) strings.protonGuideTitle else strings.tbGuideTitle
    val steps = if (provider == AccountProvider.PROTON) strings.protonGuideSteps else strings.tbGuideSteps

    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = palette.surfaceCard,
        title = {
            Text(
                text = title,
                color = palette.textPrimary,
                fontSize = 16.sp,
                fontWeight = FontWeight.Bold,
            )
        },
        text = {
            Column(
                modifier = Modifier.verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                steps.forEach { (stepTitle, stepBody) ->
                    Surface(
                        color = palette.surfaceElevated,
                        shape = RoundedCornerShape(14.dp),
                        border = BorderStroke(1.dp, palette.borderHairline),
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Column(modifier = Modifier.padding(12.dp)) {
                            Text(
                                text = stepTitle,
                                color = palette.nothingRed,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.Bold,
                            )
                            Spacer(Modifier.height(4.dp))
                            Text(
                                text = stepBody,
                                color = palette.textPrimary,
                                fontSize = 12.sp,
                                lineHeight = 18.sp,
                            )
                        }
                    }
                }

                if (provider == AccountProvider.TUNNELBEAR) {
                    OutlinedButton(
                        onClick = {
                            runCatching {
                                context.startActivity(
                                    Intent(Intent.ACTION_VIEW, Uri.parse("https://www.tunnelbear.com/account/signup"))
                                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                )
                            }.onFailure { onReportBanner("NO_INTENT_APP") }
                        },
                        shape = RoundedCornerShape(999.dp),
                        border = BorderStroke(1.dp, palette.nothingRed),
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Icon(Icons.Rounded.OpenInNew, contentDescription = null, tint = palette.nothingRed, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text(strings.openTunnelBearWeb, color = palette.textPrimary, fontSize = 12.sp)
                    }
                    OutlinedButton(
                        onClick = {
                            val market = Intent(Intent.ACTION_VIEW, Uri.parse("market://details?id=com.tunnelbear.android"))
                                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                            val web = Intent(Intent.ACTION_VIEW, Uri.parse("https://play.google.com/store/apps/details?id=com.tunnelbear.android"))
                                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                            if (runCatching { context.startActivity(market); true }.getOrDefault(false).not()) {
                                runCatching { context.startActivity(web) }
                                    .onFailure { onReportBanner("NO_INTENT_APP") }
                            }
                        },
                        shape = RoundedCornerShape(999.dp),
                        border = BorderStroke(1.dp, palette.borderHairline),
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Text(strings.openTunnelBearPlay, color = palette.textPrimary, fontSize = 12.sp)
                    }
                } else {
                    OutlinedButton(
                        onClick = {
                            runCatching {
                                context.startActivity(
                                    Intent(Intent.ACTION_VIEW, Uri.parse("https://account.protonvpn.com"))
                                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                )
                            }.onFailure { onReportBanner("NO_INTENT_APP") }
                        },
                        shape = RoundedCornerShape(999.dp),
                        border = BorderStroke(1.dp, palette.nothingRed),
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Icon(Icons.Rounded.OpenInNew, contentDescription = null, tint = palette.nothingRed, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text(strings.openProtonDashboard, color = palette.textPrimary, fontSize = 12.sp)
                    }
                }
            }
        },
        confirmButton = {
            Button(
                onClick = onDismiss,
                colors = ButtonDefaults.buttonColors(
                    containerColor = palette.nothingRed,
                    contentColor = palette.onAccent,
                ),
            ) {
                Text(if (strings.fa) "متوجه شدم" else "Got it")
            }
        },
    )
}

@Composable
private fun ProxyPortDialog(
    initialPort: Int,
    strings: QobearStrings,
    onDismiss: () -> Unit,
    onSave: (Int) -> Unit,
) {
    val palette = LocalNothingPalette.current
    var portText by remember { mutableStateOf(initialPort.toString()) }
    val parsedPort = AppSettings.parseValidProxyPort(portText)

    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = palette.surfaceCard,
        title = {
            Text(
                text = strings.proxyPortLabel,
                color = palette.textPrimary,
                fontSize = 16.sp,
                fontWeight = FontWeight.Bold,
            )
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = portText,
                    onValueChange = { portText = it.filter { ch -> ch.isDigit() }.take(5) },
                    label = { Text("1024 - 65535") },
                    isError = parsedPort == null,
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                )
                Text(
                    text = strings.proxyEndpointHint(parsedPort ?: AppSettings.DEFAULT_PROXY_PORT),
                    color = palette.textSecondary,
                    fontSize = 11.sp,
                )
            }
        },
        confirmButton = {
            Button(
                onClick = { parsedPort?.let(onSave) },
                enabled = parsedPort != null,
                colors = ButtonDefaults.buttonColors(
                    containerColor = palette.nothingRed,
                    contentColor = palette.onAccent,
                    disabledContainerColor = palette.disabledSurface,
                    disabledContentColor = palette.disabledText,
                ),
            ) {
                Text(if (strings.fa) "تایید" else "Apply")
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text(strings.cancelAction, color = palette.textSecondary)
            }
        },
    )
}

@Composable
private fun CustomDnsDialog(
    initial: String,
    strings: QobearStrings,
    onDismiss: () -> Unit,
    onSave: (String) -> Unit,
) {
    val palette = LocalNothingPalette.current
    var dnsText by remember { mutableStateOf(initial.ifBlank { "1.1.1.1, 1.0.0.1" }) }
    val valid = AppSettings.parseValidIpv4List(dnsText) != null

    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = palette.surfaceCard,
        title = { Text(strings.dnsLabel, color = palette.textPrimary, fontSize = 16.sp, fontWeight = FontWeight.Bold) },
        text = {
            Column {
                OutlinedTextField(
                    value = dnsText,
                    onValueChange = { dnsText = it },
                    label = { Text("IPv4 (e.g. 1.1.1.1, 8.8.8.8)") },
                    isError = !valid,
                    singleLine = true,
                )
            }
        },
        confirmButton = {
            Button(
                onClick = { onSave(dnsText) },
                enabled = valid,
                colors = ButtonDefaults.buttonColors(
                    containerColor = palette.nothingRed,
                    contentColor = palette.onAccent,
                    disabledContainerColor = palette.disabledSurface,
                    disabledContentColor = palette.disabledText,
                ),
            ) {
                Text(if (strings.fa) "تایید" else "Apply")
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text(strings.cancelAction, color = palette.textSecondary)
            }
        },
    )
}
