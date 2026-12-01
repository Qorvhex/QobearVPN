package com.qorvhex.qobearvpn.ui.screens

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.AutoAwesome
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.CheckCircleOutline
import androidx.compose.material.icons.rounded.Checklist
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.NetworkCheck
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Speed
import androidx.compose.material.icons.rounded.Star
import androidx.compose.material.icons.rounded.StarBorder
import androidx.compose.material.icons.rounded.SwapVert
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CheckboxDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.qorvhex.qobearvpn.core.ProfileRuntime
import com.qorvhex.qobearvpn.data.AppSettings
import com.qorvhex.qobearvpn.data.QobearCatalog
import com.qorvhex.qobearvpn.model.CountryGeoMapper
import com.qorvhex.qobearvpn.model.OpenVpnConnection
import com.qorvhex.qobearvpn.model.Profile
import com.qorvhex.qobearvpn.model.ProfileProvider
import com.qorvhex.qobearvpn.model.ServerFilter
import com.qorvhex.qobearvpn.ui.theme.DotMatrixFamily
import com.qorvhex.qobearvpn.ui.theme.LocalNothingPalette
import com.qorvhex.qobearvpn.ui.theme.QobearStrings
import com.qorvhex.qobearvpn.ui.theme.SpaceMonoFamily
import com.qorvhex.qobearvpn.ui.theme.VazirmatnFamily

@Immutable
private data class ServerRowUi(
    val profile: Profile,
    val provider: ProfileProvider,
    val flag: String,
    val displayName: String,
    val searchKey: String,
)

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun ServersScreen(
    catalog: QobearCatalog,
    settings: AppSettings,
    connection: OpenVpnConnection,
    probingIds: Set<String>,
    probeTotal: Int,
    strings: QobearStrings,
    onFilterChange: (ServerFilter) -> Unit,
    onToggleSortFastest: () -> Unit,
    onToggleOnlyReachable: () -> Unit,
    onPingAll: () -> Unit,
    onPingSingle: (Profile) -> Unit,
    onSelectAndConnect: (Profile) -> Unit,
    onAutoBest: () -> Unit,
    onToggleFavorite: (Profile) -> Unit,
    onDeleteCustom: (Profile) -> Unit,
    onDeleteCustomBatch: (Set<String>) -> Unit,
    onImportOvpn: () -> Unit,
) {
    val palette = LocalNothingPalette.current
    var query by rememberSaveable { mutableStateOf("") }
    var batchMode by rememberSaveable { mutableStateOf(false) }
    var selectedCustomIds by rememberSaveable { mutableStateOf(setOf<String>()) }

    val filter = settings.lastServerFilter
    val sortByPing = settings.sortByFastest
    val onlyReachable = settings.onlyReachable
    val isBatchProbing = probingIds.isNotEmpty() && probeTotal > 0

    val rows = remember(catalog.profiles, strings.fa) {
        catalog.profiles.map { profile ->
            val provider = ProfileRuntime.providerOf(profile)
            val place = CountryGeoMapper.resolve(profile)
            val display = place.localizedName(strings.fa)
            val search = buildString {
                append(place.nameFa.lowercase())
                append('|')
                append(place.nameEn.lowercase())
                append('|')
                append(profile.name.lowercase())
                append('|')
                append(provider.id)
                if (!place.isoCode.isNullOrEmpty()) {
                    append('|')
                    append(place.isoCode.lowercase())
                }
            }
            ServerRowUi(
                profile = profile,
                provider = provider,
                flag = place.flag,
                displayName = display,
                searchKey = search,
            )
        }
    }

    val allCustomIds = remember(rows) { rows.filter { it.profile.isCustom }.map { it.profile.id }.toSet() }
    val hasAnyCustom = allCustomIds.isNotEmpty()
    LaunchedEffect(allCustomIds, hasAnyCustom) {
        if (!hasAnyCustom && batchMode) {
            batchMode = false
            selectedCustomIds = emptySet()
        } else if (selectedCustomIds.isNotEmpty()) {
            val pruned = selectedCustomIds.intersect(allCustomIds)
            if (pruned != selectedCustomIds) selectedCustomIds = pruned
        }
    }

    val filtered = remember(rows, query, filter, onlyReachable, sortByPing) {
        val q = query.trim().lowercase()
        val list = rows.filter { row ->
            val matchesQuery = q.isEmpty() || row.searchKey.contains(q)
            val matchesFilter = when (filter) {
                ServerFilter.ALL -> true
                ServerFilter.FAVORITES -> row.profile.favorite
                ServerFilter.TUNNELBEAR -> row.provider == ProfileProvider.TUNNELBEAR
                ServerFilter.PROTON -> row.provider == ProfileProvider.PROTON
                ServerFilter.CUSTOM -> row.profile.isCustom
            }
            val matchesReachable = !onlyReachable || row.profile.probe?.isReachable == true
            matchesQuery && matchesFilter && matchesReachable
        }
        if (sortByPing) {
            list.sortedWith(
                compareByDescending<ServerRowUi> { it.profile.favorite }
                    .thenBy { it.profile.probe?.millis ?: Long.MAX_VALUE }
                    .thenBy { it.displayName }
            )
        } else {
            list.sortedWith(
                compareByDescending<ServerRowUi> { it.profile.favorite }
                    .thenBy { it.displayName }
            )
        }
    }

    val visibleCustomIds = remember(filtered) {
        filtered.filter { it.profile.isCustom }.map { it.profile.id }.toSet()
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 16.dp),
    ) {
        Spacer(Modifier.height(10.dp))

        // Top Bar: Title + Ping All Capsule + Import .ovpn
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween,
        ) {
            Text(
                text = strings.serversTitle,
                style = TextStyle(
                    fontFamily = if (strings.fa) VazirmatnFamily else DotMatrixFamily,
                    fontWeight = FontWeight.Bold,
                    fontSize = 20.sp,
                    color = palette.textPrimary,
                ),
            )

            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Surface(
                    modifier = Modifier
                        .clip(RoundedCornerShape(999.dp))
                        .clickable(onClick = onPingAll),
                    color = if (isBatchProbing) palette.nothingRed else palette.surfaceCard,
                    shape = RoundedCornerShape(999.dp),
                    border = BorderStroke(1.dp, if (isBatchProbing) palette.nothingRed else palette.borderHairline),
                ) {
                    Row(
                        modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Icon(
                            imageVector = if (isBatchProbing) Icons.Rounded.Close else Icons.Rounded.Speed,
                            contentDescription = null,
                            tint = if (isBatchProbing) palette.onAccent else palette.nothingRed,
                            modifier = Modifier.size(16.dp),
                        )
                        Spacer(Modifier.width(6.dp))
                        Text(
                            text = if (isBatchProbing) strings.stopPing else strings.pingAll,
                            color = if (isBatchProbing) palette.onAccent else palette.textPrimary,
                            fontSize = 12.sp,
                            fontWeight = FontWeight.Bold,
                        )
                    }
                }

                Surface(
                    modifier = Modifier
                        .size(36.dp)
                        .clip(CircleShape)
                        .clickable(onClick = onImportOvpn),
                    color = palette.surfaceCard,
                    shape = CircleShape,
                    border = BorderStroke(1.dp, palette.borderHairline),
                ) {
                    Box(contentAlignment = Alignment.Center) {
                        Icon(
                            imageVector = Icons.Rounded.Add,
                            contentDescription = strings.importOvpn,
                            tint = palette.textPrimary,
                            modifier = Modifier.size(18.dp),
                        )
                    }
                }
            }
        }

        // Batch Ping Progress Indicator
        AnimatedVisibility(visible = isBatchProbing) {
            val done = (probeTotal - probingIds.size).coerceIn(0, probeTotal)
            Column(modifier = Modifier.padding(top = 10.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    Text(
                        text = strings.probingNow,
                        color = palette.textSecondary,
                        fontSize = 11.sp,
                    )
                    Text(
                        text = "$done / $probeTotal",
                        style = TextStyle(
                            fontFamily = SpaceMonoFamily,
                            fontSize = 11.sp,
                            color = palette.textPrimary,
                            fontFeatureSettings = "tnum",
                        ),
                    )
                }
                Spacer(Modifier.height(5.dp))
                LinearProgressIndicator(
                    progress = { if (probeTotal > 0) done.toFloat() / probeTotal else 0f },
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(4.dp)
                        .clip(RoundedCornerShape(999.dp)),
                    color = palette.nothingRed,
                    trackColor = palette.surfaceElevated,
                )
            }
        }

        Spacer(Modifier.height(10.dp))

        // Search Box
        OutlinedTextField(
            value = query,
            onValueChange = { query = it },
            placeholder = { Text(strings.searchServersHint, fontSize = 13.sp) },
            leadingIcon = { Icon(Icons.Rounded.Search, contentDescription = null, tint = palette.textSecondary) },
            trailingIcon = {
                if (query.isNotEmpty()) {
                    IconButton(onClick = { query = "" }) {
                        Icon(Icons.Rounded.Close, contentDescription = null, tint = palette.textSecondary)
                    }
                }
            },
            singleLine = true,
            shape = RoundedCornerShape(16.dp),
            colors = OutlinedTextFieldDefaults.colors(
                focusedBorderColor = palette.nothingRed,
                unfocusedBorderColor = palette.borderHairline,
                focusedContainerColor = palette.surfaceCard,
                unfocusedContainerColor = palette.surfaceCard,
                focusedTextColor = palette.textPrimary,
                unfocusedTextColor = palette.textPrimary,
            ),
            modifier = Modifier.fillMaxWidth(),
        )

        Spacer(Modifier.height(10.dp))

        // Primary Provider / Category Cards (Remembered across visits)
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState()),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            FilterChipCapsule(
                label = strings.filterAll,
                selected = filter == ServerFilter.ALL,
                onClick = { onFilterChange(ServerFilter.ALL) },
            )
            FilterChipCapsule(
                label = strings.filterFav,
                selected = filter == ServerFilter.FAVORITES,
                onClick = { onFilterChange(ServerFilter.FAVORITES) },
            )
            FilterChipCapsule(
                label = strings.filterTunnelBear,
                selected = filter == ServerFilter.TUNNELBEAR,
                onClick = { onFilterChange(ServerFilter.TUNNELBEAR) },
            )
            FilterChipCapsule(
                label = strings.filterProton,
                selected = filter == ServerFilter.PROTON,
                onClick = { onFilterChange(ServerFilter.PROTON) },
            )
            FilterChipCapsule(
                label = strings.filterCustom,
                selected = filter == ServerFilter.CUSTOM,
                onClick = { onFilterChange(ServerFilter.CUSTOM) },
            )
        }

        Spacer(Modifier.height(8.dp))

        // Secondary Sort & Health Icon Row (Reachable, Fastest, Batch Custom Select)
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState()),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            SortIconChip(
                icon = Icons.Rounded.CheckCircleOutline,
                label = strings.filterReachable,
                selected = onlyReachable,
                onClick = onToggleOnlyReachable,
            )
            SortIconChip(
                icon = Icons.Rounded.SwapVert,
                label = strings.sortPing,
                selected = sortByPing,
                onClick = onToggleSortFastest,
            )
            if (hasAnyCustom) {
                SortIconChip(
                    icon = Icons.Rounded.Checklist,
                    label = strings.batchSelectAction,
                    selected = batchMode,
                    onClick = {
                        if (batchMode) {
                            batchMode = false
                            selectedCustomIds = emptySet()
                        } else {
                            batchMode = true
                            selectedCustomIds = emptySet()
                            if (filter != ServerFilter.CUSTOM) {
                                onFilterChange(ServerFilter.CUSTOM)
                            }
                        }
                    },
                )
            }
        }

        // Batch Delete Action Bar
        AnimatedVisibility(visible = batchMode) {
            Surface(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 8.dp),
                color = palette.surfaceElevated,
                shape = RoundedCornerShape(16.dp),
                border = BorderStroke(1.dp, palette.borderHairline),
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Surface(
                            modifier = Modifier
                                .clip(RoundedCornerShape(999.dp))
                                .clickable {
                                    selectedCustomIds = if (selectedCustomIds.containsAll(visibleCustomIds) && visibleCustomIds.isNotEmpty()) {
                                        emptySet()
                                    } else {
                                        visibleCustomIds
                                    }
                                },
                            color = palette.surfaceCard,
                            shape = RoundedCornerShape(999.dp),
                            border = BorderStroke(1.dp, palette.borderHairline),
                        ) {
                            Text(
                                text = strings.batchSelectAll,
                                color = palette.textPrimary,
                                fontSize = 11.sp,
                                modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
                            )
                        }

                        val deleteEnabled = selectedCustomIds.isNotEmpty()
                        Surface(
                            modifier = Modifier
                                .clip(RoundedCornerShape(999.dp))
                                .clickable(enabled = deleteEnabled) {
                                    onDeleteCustomBatch(selectedCustomIds)
                                    selectedCustomIds = emptySet()
                                    batchMode = false
                                },
                            color = if (deleteEnabled) palette.nothingRed else palette.disabledSurface,
                            shape = RoundedCornerShape(999.dp),
                        ) {
                            Text(
                                text = "${strings.batchDeleteAction} (${selectedCustomIds.size})",
                                color = if (deleteEnabled) palette.onAccent else palette.disabledText,
                                fontSize = 11.sp,
                                fontWeight = FontWeight.Bold,
                                modifier = Modifier.padding(horizontal = 12.dp, vertical = 6.dp),
                            )
                        }
                    }

                    IconButton(
                        onClick = {
                            batchMode = false
                            selectedCustomIds = emptySet()
                        },
                        modifier = Modifier.size(32.dp),
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.Close,
                            contentDescription = strings.cancelAction,
                            tint = palette.textSecondary,
                            modifier = Modifier.size(18.dp),
                        )
                    }
                }
            }
        }

        Spacer(Modifier.height(10.dp))

        LazyColumn(
            modifier = Modifier.fillMaxSize(),
            contentPadding = PaddingValues(bottom = 96.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            // Selectable Auto-Fastest Server Option (always fresh-pings when connected)
            if (!batchMode) {
                item(key = "__auto_fastest__") {
                    val isAutoSelected = settings.autoFastestSelected
                    val isAutoConnected = isAutoSelected && connection.active
                    val autoBorder = when {
                        isAutoConnected -> palette.statusConnected
                        isAutoSelected -> palette.nothingRed
                        else -> palette.borderHairline
                    }
                    Surface(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(20.dp))
                            .clickable(onClick = onAutoBest),
                        color = palette.surfaceElevated,
                        shape = RoundedCornerShape(20.dp),
                        border = BorderStroke(if (isAutoSelected || isAutoConnected) 1.5.dp else 1.dp, autoBorder),
                    ) {
                        Row(
                            modifier = Modifier.padding(14.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Box(
                                modifier = Modifier
                                    .size(38.dp)
                                    .clip(CircleShape)
                                    .background(
                                        if (isAutoConnected) palette.statusConnected.copy(alpha = 0.16f)
                                        else palette.nothingRed.copy(alpha = 0.16f)
                                    ),
                                contentAlignment = Alignment.Center,
                            ) {
                                Icon(
                                    imageVector = Icons.Rounded.AutoAwesome,
                                    contentDescription = null,
                                    tint = if (isAutoConnected) palette.statusConnected else palette.nothingRed,
                                    modifier = Modifier.size(20.dp),
                                )
                            }
                            Spacer(Modifier.width(12.dp))
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    text = strings.autoConnectCardTitle,
                                    color = palette.textPrimary,
                                    fontSize = 14.sp,
                                    fontWeight = FontWeight.Bold,
                                )
                                Spacer(Modifier.height(2.dp))
                                Text(
                                    text = if (isAutoSelected) strings.autoFastestActiveBadge else strings.autoConnectCardSub,
                                    color = if (isAutoSelected) palette.nothingRed else palette.textSecondary,
                                    fontSize = 11.sp,
                                )
                            }
                            if (isAutoSelected) {
                                Icon(
                                    imageVector = Icons.Rounded.CheckCircle,
                                    contentDescription = strings.selectedText,
                                    tint = if (isAutoConnected) palette.statusConnected else palette.nothingRed,
                                    modifier = Modifier.size(20.dp),
                                )
                            }
                        }
                    }
                }
            }

            items(filtered, key = { it.profile.id }) { row ->
                val profile = row.profile
                val isSelected = !settings.autoFastestSelected && profile.id == catalog.selectedProfileId
                val isConnectedHere = connection.active && connection.profileId == profile.id
                val isProbing = profile.id in probingIds
                val isBatchChecked = profile.id in selectedCustomIds

                val borderColor = when {
                    batchMode && isBatchChecked -> palette.nothingRed
                    isConnectedHere -> palette.statusConnected
                    isSelected -> palette.nothingRed
                    else -> palette.borderHairline
                }

                Surface(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(18.dp))
                        .combinedClickable(
                            onClick = {
                                if (batchMode && profile.isCustom) {
                                    selectedCustomIds = if (isBatchChecked) {
                                        selectedCustomIds - profile.id
                                    } else {
                                        selectedCustomIds + profile.id
                                    }
                                } else if (!batchMode) {
                                    onSelectAndConnect(profile)
                                }
                            },
                            onLongClick = {
                                if (profile.isCustom) {
                                    batchMode = true
                                    selectedCustomIds = selectedCustomIds + profile.id
                                }
                            },
                        ),
                    color = palette.surfaceCard,
                    shape = RoundedCornerShape(18.dp),
                    border = BorderStroke(
                        if (isSelected || isConnectedHere || (batchMode && isBatchChecked)) 1.5.dp else 1.dp,
                        borderColor,
                    ),
                ) {
                    Row(
                        modifier = Modifier.padding(horizontal = 12.dp, vertical = 12.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        if (batchMode && profile.isCustom) {
                            Checkbox(
                                checked = isBatchChecked,
                                onCheckedChange = { checked ->
                                    selectedCustomIds = if (checked) {
                                        selectedCustomIds + profile.id
                                    } else {
                                        selectedCustomIds - profile.id
                                    }
                                },
                                colors = CheckboxDefaults.colors(
                                    checkedColor = palette.nothingRed,
                                    checkmarkColor = palette.onAccent,
                                    uncheckedColor = palette.textSecondary,
                                ),
                            )
                            Spacer(Modifier.width(4.dp))
                        }

                        Text(text = row.flag, fontSize = 26.sp)
                        Spacer(Modifier.width(10.dp))

                        Column(modifier = Modifier.weight(1f)) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(6.dp),
                            ) {
                                Text(
                                    text = row.displayName,
                                    color = palette.textPrimary,
                                    fontSize = 14.sp,
                                    fontWeight = FontWeight.Bold,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                    modifier = Modifier.weight(1f, fill = false),
                                )
                                Surface(
                                    color = palette.surfaceElevated,
                                    shape = RoundedCornerShape(6.dp),
                                ) {
                                    Text(
                                        text = when (row.provider) {
                                            ProfileProvider.TUNNELBEAR -> "TB"
                                            ProfileProvider.PROTON -> "PROTON"
                                            ProfileProvider.CUSTOM -> "CUSTOM"
                                        },
                                        style = TextStyle(
                                            fontFamily = SpaceMonoFamily,
                                            fontSize = 9.sp,
                                            color = palette.textSecondary,
                                        ),
                                        modifier = Modifier.padding(horizontal = 5.dp, vertical = 2.dp),
                                    )
                                }
                            }
                            Spacer(Modifier.height(2.dp))
                            val probe = profile.probe
                            val statusText = when {
                                isProbing -> strings.probingNow
                                probe == null -> strings.notTested
                                probe.millis != null -> "${probe.millis} ms · ${probe.healthy.size.coerceAtLeast(1)} IP"
                                probe.error == "FAKE_PING" -> strings.fakePingBlocked
                                probe.error == "CONTROL_AUTH" -> strings.controlAuthUnprobeable
                                else -> strings.blockedOrTimeout
                            }
                            val statusColor = when {
                                isProbing -> palette.statusWarning
                                probe?.millis != null -> pingColor(
                                    probe.millis,
                                    palette.statusConnected,
                                    palette.statusWarning,
                                    palette.nothingRed,
                                )
                                probe?.error == "CONTROL_AUTH" -> palette.textSecondary
                                probe != null -> palette.nothingRed
                                else -> palette.textSecondary
                            }
                            Text(
                                text = statusText,
                                style = TextStyle(
                                    fontFamily = if (probe?.millis != null) SpaceMonoFamily else VazirmatnFamily,
                                    fontSize = 11.sp,
                                    color = statusColor,
                                    fontFeatureSettings = "tnum",
                                ),
                            )
                        }

                        if (!batchMode) {
                            IconButton(
                                onClick = { onPingSingle(profile) },
                                modifier = Modifier.size(40.dp),
                            ) {
                                if (isProbing) {
                                    CircularProgressIndicator(
                                        modifier = Modifier.size(16.dp),
                                        strokeWidth = 2.dp,
                                        color = palette.nothingRed,
                                    )
                                } else {
                                    Icon(
                                        imageVector = Icons.Rounded.NetworkCheck,
                                        contentDescription = strings.pingSingleHint,
                                        tint = palette.textSecondary,
                                        modifier = Modifier.size(19.dp),
                                    )
                                }
                            }

                            IconButton(
                                onClick = { onToggleFavorite(profile) },
                                modifier = Modifier.size(40.dp),
                            ) {
                                Icon(
                                    imageVector = if (profile.favorite) Icons.Rounded.Star else Icons.Rounded.StarBorder,
                                    contentDescription = null,
                                    tint = if (profile.favorite) palette.statusWarning else palette.textSecondary,
                                    modifier = Modifier.size(20.dp),
                                )
                            }

                            if (profile.isCustom) {
                                IconButton(
                                    onClick = { onDeleteCustom(profile) },
                                    modifier = Modifier.size(36.dp),
                                ) {
                                    Icon(
                                        imageVector = Icons.Rounded.DeleteOutline,
                                        contentDescription = strings.deleteCustomHint,
                                        tint = palette.nothingRed.copy(alpha = 0.85f),
                                        modifier = Modifier.size(19.dp),
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun FilterChipCapsule(
    label: String,
    selected: Boolean,
    onClick: () -> Unit,
) {
    val palette = LocalNothingPalette.current
    Surface(
        modifier = Modifier
            .clip(RoundedCornerShape(999.dp))
            .clickable(onClick = onClick),
        color = if (selected) palette.nothingRed else palette.surfaceCard,
        shape = RoundedCornerShape(999.dp),
        border = BorderStroke(1.dp, if (selected) palette.nothingRed else palette.borderHairline),
    ) {
        Text(
            text = label,
            color = if (selected) palette.onAccent else palette.textPrimary,
            fontSize = 12.sp,
            fontWeight = FontWeight.Medium,
            modifier = Modifier.padding(horizontal = 14.dp, vertical = 8.dp),
        )
    }
}

@Composable
private fun SortIconChip(
    icon: ImageVector,
    label: String,
    selected: Boolean,
    onClick: () -> Unit,
) {
    val palette = LocalNothingPalette.current
    Surface(
        modifier = Modifier
            .clip(RoundedCornerShape(999.dp))
            .clickable(onClick = onClick),
        color = if (selected) palette.surfaceElevated else palette.bgCanvas,
        shape = RoundedCornerShape(999.dp),
        border = BorderStroke(1.dp, if (selected) palette.nothingRed else palette.borderHairline),
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 11.dp, vertical = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(
                imageVector = icon,
                contentDescription = null,
                tint = if (selected) palette.nothingRed else palette.textSecondary,
                modifier = Modifier.size(15.dp),
            )
            Spacer(Modifier.width(5.dp))
            Text(
                text = label,
                color = if (selected) palette.textPrimary else palette.textSecondary,
                fontSize = 11.sp,
                fontWeight = if (selected) FontWeight.Bold else FontWeight.Medium,
            )
        }
    }
}
