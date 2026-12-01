package com.qorvhex.qobearvpn.ui.screens

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.Language
import androidx.compose.material.icons.rounded.Router
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.qorvhex.qobearvpn.core.CidrPrefix
import com.qorvhex.qobearvpn.data.SplitTunnelConfig
import com.qorvhex.qobearvpn.model.SplitTunnelMode
import com.qorvhex.qobearvpn.ui.theme.DotMatrixFamily
import com.qorvhex.qobearvpn.ui.theme.LocalNothingPalette
import com.qorvhex.qobearvpn.ui.theme.QobearStrings
import com.qorvhex.qobearvpn.ui.theme.SpaceMonoFamily
import com.qorvhex.qobearvpn.ui.theme.VazirmatnFamily

@Composable
fun SplitTunnelScreen(
    config: SplitTunnelConfig,
    connectionActive: Boolean,
    strings: QobearStrings,
    onSave: (SplitTunnelMode, Set<String>) -> Unit,
) {
    val palette = LocalNothingPalette.current
    var newRule by rememberSaveable { mutableStateOf("") }
    var draftMode by remember(config.mode) { mutableStateOf(config.mode) }
    var draftRules by remember(config.rules) { mutableStateOf(config.rules) }
    var inputError by remember { mutableStateOf(false) }

    val hasPendingChanges = draftMode != config.mode || draftRules != config.rules
    val sortedRules = remember(draftRules) { draftRules.sorted() }

    val quickPresets = remember(strings.fa) {
        listOf(
            "*.ir" to (if (strings.fa) "دامنه‌های .ir" else ".ir domains"),
            "1.1.1.0/24" to "Cloudflare 1.1.1.0/24",
            "8.8.8.0/24" to "Google DNS 8.8.8.0/24",
            "192.168.0.0/16" to "LAN 192.168.0.0/16",
        )
    }

    fun addRule(raw: String) {
        val trimmed = raw.trim().lowercase()
        val validCidr = CidrPrefix.parse(trimmed) != null
        val validDomain = !trimmed.contains(' ') && trimmed.contains('.') && trimmed.length in 3..253
        if (!validCidr && !validDomain) {
            inputError = true
            return
        }
        inputError = false
        draftRules = draftRules + trimmed
        newRule = ""
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 16.dp),
    ) {
        Spacer(Modifier.height(10.dp))

        Text(
            text = strings.splitTitle,
            style = TextStyle(
                fontFamily = if (strings.fa) VazirmatnFamily else DotMatrixFamily,
                fontWeight = FontWeight.Bold,
                fontSize = 20.sp,
                color = palette.textPrimary,
            ),
        )

        Spacer(Modifier.height(10.dp))

        // Segmented Mode Capsule
        Surface(
            color = palette.surfaceCard,
            shape = RoundedCornerShape(999.dp),
            border = BorderStroke(1.dp, palette.borderHairline),
            modifier = Modifier.fillMaxWidth(),
        ) {
            Row(modifier = Modifier.padding(4.dp)) {
                listOf(
                    SplitTunnelMode.ALL to (if (strings.fa) "همه ترافیک" else "All Traffic"),
                    SplitTunnelMode.INCLUDE to strings.splitInclude,
                    SplitTunnelMode.EXCLUDE to strings.splitExclude,
                ).forEach { (mode, label) ->
                    val active = draftMode == mode
                    Box(
                        modifier = Modifier
                            .weight(1f)
                            .height(40.dp)
                            .clip(RoundedCornerShape(999.dp))
                            .background(if (active) palette.nothingRed else palette.surfaceCard)
                            .clickable { draftMode = mode },
                        contentAlignment = Alignment.Center,
                    ) {
                        Text(
                            text = label,
                            color = if (active) palette.onAccent else palette.textSecondary,
                            fontSize = 11.sp,
                            fontWeight = if (active) FontWeight.Bold else FontWeight.Medium,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.padding(horizontal = 6.dp),
                        )
                    }
                }
            }
        }

        Spacer(Modifier.height(8.dp))

        Text(
            text = when (draftMode) {
                SplitTunnelMode.ALL -> if (strings.fa) {
                    "تمام ترافیک سیستم از تانل VPN عبور می‌کند (به‌جز کشور بایپس)."
                } else {
                    "All system traffic routes through the VPN tunnel (excluding Geo-Bypass)."
                }
                SplitTunnelMode.INCLUDE -> if (strings.fa) {
                    "تنها IP، رنج CIDR یا دامنه‌های زیر از VPN عبور می‌کنند."
                } else {
                    "Only the listed IPs, CIDRs, or domains route through VPN."
                }
                SplitTunnelMode.EXCLUDE -> if (strings.fa) {
                    "IP، رنج CIDR و دامنه‌های زیر مستقیم (بدون VPN) عبور می‌کنند."
                } else {
                    "Listed IPs, CIDRs, and domains bypass the VPN directly."
                }
            },
            color = palette.textSecondary,
            fontSize = 12.sp,
        )

        AnimatedVisibility(
            visible = hasPendingChanges,
            enter = fadeIn() + expandVertically(),
            exit = fadeOut() + shrinkVertically(),
        ) {
            Button(
                onClick = { onSave(draftMode, draftRules) },
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 10.dp)
                    .height(48.dp),
                shape = RoundedCornerShape(999.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = palette.nothingRed,
                    contentColor = palette.onAccent,
                ),
            ) {
                Icon(
                    imageVector = Icons.Rounded.Check,
                    contentDescription = null,
                    modifier = Modifier.size(18.dp),
                )
                Spacer(Modifier.width(8.dp))
                Text(
                    text = if (connectionActive) strings.splitSaveReconnect else strings.splitSave,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.Bold,
                )
            }
        }

        if (draftMode != SplitTunnelMode.ALL) {
            Spacer(Modifier.height(10.dp))

            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                OutlinedTextField(
                    value = newRule,
                    onValueChange = {
                        newRule = it
                        inputError = false
                    },
                    placeholder = {
                        Text(
                            text = if (strings.fa) "مثال: 185.143.232.0/22 یا *.ir" else "e.g. 185.143.232.0/22 or *.ir",
                            fontSize = 12.sp,
                        )
                    },
                    isError = inputError,
                    singleLine = true,
                    shape = RoundedCornerShape(16.dp),
                    trailingIcon = {
                        if (newRule.isNotEmpty()) {
                            IconButton(onClick = { newRule = "" }) {
                                Icon(Icons.Rounded.Close, contentDescription = null, tint = palette.textSecondary)
                            }
                        }
                    },
                    colors = OutlinedTextFieldDefaults.colors(
                        focusedBorderColor = palette.nothingRed,
                        unfocusedBorderColor = palette.borderHairline,
                        focusedContainerColor = palette.surfaceCard,
                        unfocusedContainerColor = palette.surfaceCard,
                        focusedTextColor = palette.textPrimary,
                        unfocusedTextColor = palette.textPrimary,
                    ),
                    modifier = Modifier.weight(1f),
                )
                Surface(
                    modifier = Modifier
                        .size(52.dp)
                        .clip(RoundedCornerShape(16.dp))
                        .clickable { addRule(newRule) },
                    color = palette.nothingRed,
                    shape = RoundedCornerShape(16.dp),
                ) {
                    Box(contentAlignment = Alignment.Center) {
                        Icon(
                            imageVector = Icons.Rounded.Add,
                            contentDescription = if (strings.fa) "افزودن" else "Add",
                            tint = palette.onAccent,
                        )
                    }
                }
            }

            Spacer(Modifier.height(8.dp))

            // Quick presets
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                quickPresets.take(2).forEach { (value, label) ->
                    val added = value in draftRules
                    Surface(
                        modifier = Modifier
                            .weight(1f)
                            .clip(RoundedCornerShape(999.dp))
                            .clickable(enabled = !added) { draftRules = draftRules + value },
                        color = if (added) palette.disabledSurface else palette.surfaceCard,
                        shape = RoundedCornerShape(999.dp),
                        border = BorderStroke(1.dp, palette.borderHairline),
                    ) {
                        Text(
                            text = "+ $label",
                            color = if (added) palette.disabledText else palette.textPrimary,
                            fontSize = 11.sp,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.padding(horizontal = 10.dp, vertical = 7.dp),
                        )
                    }
                }
            }

            Spacer(Modifier.height(10.dp))

            if (sortedRules.isEmpty()) {
                Surface(
                    color = palette.surfaceCard,
                    shape = RoundedCornerShape(18.dp),
                    border = BorderStroke(1.dp, palette.borderHairline),
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Text(
                        text = if (strings.fa) {
                            "هنوز قانونی ثبت نشده است. آی‌پی، رنج CIDR یا دامنه اضافه کنید."
                        } else {
                            "No rules configured yet. Add an IP, CIDR block, or domain above."
                        },
                        color = palette.textSecondary,
                        fontSize = 12.sp,
                        modifier = Modifier.padding(16.dp),
                    )
                }
            } else {
                LazyColumn(
                    modifier = Modifier
                        .fillMaxWidth()
                        .weight(1f),
                    contentPadding = PaddingValues(bottom = 96.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    items(sortedRules, key = { it }) { rule ->
                        val isCidr = CidrPrefix.parse(rule) != null
                        Surface(
                            color = palette.surfaceCard,
                            shape = RoundedCornerShape(16.dp),
                            border = BorderStroke(1.dp, palette.borderHairline),
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Row(
                                modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Icon(
                                    imageVector = if (isCidr) Icons.Rounded.Router else Icons.Rounded.Language,
                                    contentDescription = null,
                                    tint = palette.nothingRed,
                                    modifier = Modifier.size(18.dp),
                                )
                                Spacer(Modifier.width(10.dp))
                                Text(
                                    text = rule,
                                    style = TextStyle(
                                        fontFamily = SpaceMonoFamily,
                                        fontSize = 12.sp,
                                        color = palette.textPrimary,
                                    ),
                                    modifier = Modifier.weight(1f),
                                )
                                IconButton(
                                    onClick = { draftRules = draftRules - rule },
                                    modifier = Modifier.size(32.dp),
                                ) {
                                    Icon(
                                        imageVector = Icons.Rounded.DeleteOutline,
                                        contentDescription = null,
                                        tint = palette.textSecondary,
                                        modifier = Modifier.size(18.dp),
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
