package com.qorvhex.qobearvpn.ui.screens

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
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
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
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.qorvhex.qobearvpn.model.AppLanguage
import com.qorvhex.qobearvpn.model.BypassRegion
import com.qorvhex.qobearvpn.ui.theme.DotMatrixFamily
import com.qorvhex.qobearvpn.ui.theme.LocalNothingPalette
import com.qorvhex.qobearvpn.ui.theme.QobearStrings

@Composable
fun OnboardingScreen(
    initialRegion: BypassRegion,
    initialDpiBypass: Boolean,
    initialLanguage: AppLanguage,
    onLanguageChange: (AppLanguage) -> Unit,
    onComplete: (region: BypassRegion, dpiBypassEnabled: Boolean, language: AppLanguage) -> Unit,
) {
    val palette = LocalNothingPalette.current
    val strings = remember(initialLanguage) { QobearStrings.of(initialLanguage) }

    var selectedRegion by rememberSaveable { mutableStateOf(initialRegion) }
    var dpiBypassEnabled by rememberSaveable { mutableStateOf(initialDpiBypass) }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(palette.bgCanvas)
            .statusBarsPadding()
            .navigationBarsPadding()
            .padding(horizontal = 20.dp, vertical = 16.dp),
    ) {
        // Top header: QOBEAR dot-matrix mark
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(
                    modifier = Modifier
                        .size(10.dp)
                        .clip(CircleShape)
                        .background(palette.nothingRed),
                )
                Spacer(Modifier.width(8.dp))
                Text(
                    text = "QOBEAR VPN",
                    style = TextStyle(
                        fontFamily = DotMatrixFamily,
                        fontSize = 18.sp,
                        letterSpacing = 2.sp,
                        color = palette.textPrimary,
                    ),
                )
            }
        }

        Spacer(Modifier.height(18.dp))

        Column(
            modifier = Modifier
                .weight(1f)
                .verticalScroll(rememberScrollState()),
        ) {
            Text(
                text = strings.onboardWelcomeTitle,
                fontSize = 24.sp,
                fontWeight = FontWeight.Bold,
                color = palette.textPrimary,
            )
            Spacer(Modifier.height(6.dp))
            Text(
                text = strings.onboardWelcomeSub,
                fontSize = 13.sp,
                color = palette.textSecondary,
            )

            Spacer(Modifier.height(20.dp))

            // Language selection pills
            Text(
                text = strings.languageLabel,
                fontSize = 14.sp,
                fontWeight = FontWeight.Bold,
                color = palette.textPrimary,
            )
            Spacer(Modifier.height(8.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                listOf(AppLanguage.FA to "🇮🇷 فارسی", AppLanguage.EN to "🌐 English").forEach { (lang, label) ->
                    val active = initialLanguage == lang
                    Surface(
                        modifier = Modifier
                            .weight(1f)
                            .clip(RoundedCornerShape(16.dp))
                            .clickable { onLanguageChange(lang) },
                        color = if (active) palette.nothingRed else palette.surfaceCard,
                        shape = RoundedCornerShape(16.dp),
                        border = BorderStroke(1.dp, if (active) palette.nothingRed else palette.borderHairline),
                    ) {
                        Box(
                            modifier = Modifier.padding(vertical = 12.dp),
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(
                                text = label,
                                color = if (active) palette.onAccent else palette.textPrimary,
                                fontSize = 14.sp,
                                fontWeight = FontWeight.Bold,
                            )
                        }
                    }
                }
            }

            Spacer(Modifier.height(22.dp))

            Text(
                text = strings.chooseBypassTitle,
                fontSize = 16.sp,
                fontWeight = FontWeight.Bold,
                color = palette.textPrimary,
            )
            Spacer(Modifier.height(4.dp))
            Text(
                text = strings.chooseBypassSub,
                fontSize = 12.sp,
                color = palette.textSecondary,
            )
            Spacer(Modifier.height(12.dp))

            BypassRegion.entries.forEach { region ->
                val isSelected = selectedRegion == region
                Surface(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(vertical = 5.dp)
                        .clip(RoundedCornerShape(20.dp))
                        .clickable { selectedRegion = region },
                    color = if (isSelected) palette.surfaceElevated else palette.surfaceCard,
                    shape = RoundedCornerShape(20.dp),
                    border = BorderStroke(
                        width = if (isSelected) 1.5.dp else 1.dp,
                        color = if (isSelected) palette.nothingRed else palette.borderHairline,
                    ),
                ) {
                    Row(
                        modifier = Modifier.padding(16.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text(text = region.flag, fontSize = 26.sp)
                        Spacer(Modifier.width(14.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = strings.regionTitle(region),
                                fontSize = 16.sp,
                                fontWeight = FontWeight.Bold,
                                color = palette.textPrimary,
                            )
                            Spacer(Modifier.height(3.dp))
                            Text(
                                text = strings.regionDesc(region),
                                fontSize = 12.sp,
                                color = palette.textSecondary,
                            )
                        }
                        if (isSelected) {
                            Icon(
                                imageVector = Icons.Rounded.CheckCircle,
                                contentDescription = null,
                                tint = palette.nothingRed,
                                modifier = Modifier.size(22.dp),
                            )
                        }
                    }
                }
            }

            Spacer(Modifier.height(10.dp))
            Surface(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(18.dp))
                    .clickable { dpiBypassEnabled = !dpiBypassEnabled },
                color = palette.surfaceCard,
                shape = RoundedCornerShape(18.dp),
                border = BorderStroke(
                    1.dp,
                    if (dpiBypassEnabled) palette.nothingRed else palette.borderHairline,
                ),
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = strings.dpiBypassLabel,
                            fontSize = 14.sp,
                            fontWeight = FontWeight.Bold,
                            color = palette.textPrimary,
                        )
                        Spacer(Modifier.height(2.dp))
                        Text(
                            text = strings.dpiBypassSub,
                            fontSize = 11.sp,
                            color = palette.textSecondary,
                        )
                    }
                    Spacer(Modifier.width(10.dp))
                    Switch(
                        checked = dpiBypassEnabled,
                        onCheckedChange = { dpiBypassEnabled = it },
                        colors = SwitchDefaults.colors(
                            checkedThumbColor = palette.onAccent,
                            checkedTrackColor = palette.nothingRed,
                        ),
                    )
                }
            }

            Spacer(Modifier.height(16.dp))
        }

        Spacer(Modifier.height(10.dp))

        Button(
            onClick = { onComplete(selectedRegion, dpiBypassEnabled, initialLanguage) },
            modifier = Modifier
                .fillMaxWidth()
                .height(54.dp),
            shape = RoundedCornerShape(999.dp),
            colors = ButtonDefaults.buttonColors(
                containerColor = palette.nothingRed,
                contentColor = palette.onAccent,
            ),
        ) {
            Text(text = strings.next, fontSize = 16.sp, fontWeight = FontWeight.Bold)
        }
    }
}
