package com.qorvhex.qobearvpn.desktop

import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.graphics.painter.BitmapPainter
import androidx.compose.ui.res.loadImageBitmap
import androidx.compose.ui.res.useResource
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Tray
import androidx.compose.ui.window.Window
import androidx.compose.ui.window.WindowPosition
import androidx.compose.ui.window.application
import androidx.compose.ui.window.rememberTrayState
import androidx.compose.ui.window.rememberWindowState
import com.qorvhex.qobearvpn.model.AppLanguage
import com.qorvhex.qobearvpn.model.ConnectionPhase
import com.qorvhex.qobearvpn.service.OpenVpnRuntime
import com.qorvhex.qobearvpn.ui.QobearApp
import com.qorvhex.qobearvpn.ui.QobearViewModel
import java.awt.Dimension

fun main() {
    Runtime.getRuntime().addShutdownHook(
        Thread({
            OpenVpnRuntime.shutdown()
        }, "qobear-shutdown")
    )

    application {
        val vm = remember { QobearViewModel() }
        val settings by vm.settings.collectAsState()
        val connection by vm.connection.collectAsState()
        var isWindowVisible by remember { mutableStateOf(true) }

        val iconPainter = remember {
            useResource("qobear.png") { stream ->
                BitmapPainter(loadImageBitmap(stream))
            }
        }
        val trayState = rememberTrayState()
        val windowState = rememberWindowState(
            size = DpSize(440.dp, 820.dp),
            position = WindowPosition(Alignment.Center),
        )
        val fa = settings.language == AppLanguage.FA

        Tray(
            state = trayState,
            icon = iconPainter,
            tooltip = when (connection.phase) {
                ConnectionPhase.CONNECTED -> "QobearVPN · Connected"
                ConnectionPhase.CONNECTING, ConnectionPhase.RECONNECTING -> "QobearVPN · Connecting..."
                else -> "QobearVPN"
            },
            onAction = { isWindowVisible = true },
            menu = {
                Item(if (fa) "نمایش QobearVPN" else "Open QobearVPN") {
                    isWindowVisible = true
                }
                if (connection.active) {
                    Item(if (fa) "قطع اتصال" else "Disconnect") {
                        OpenVpnRuntime.disconnect()
                    }
                } else {
                    Item(if (fa) "اتصال سریع" else "Quick Connect") {
                        isWindowVisible = true
                        OpenVpnRuntime.switchToFastest()
                    }
                }
                Separator()
                Item(if (fa) "خروج" else "Exit") {
                    OpenVpnRuntime.shutdown()
                    exitApplication()
                }
            },
        )

        if (isWindowVisible) {
            Window(
                onCloseRequest = {
                    if (settings.minimizeToTray && connection.active) {
                        isWindowVisible = false
                    } else {
                        OpenVpnRuntime.shutdown()
                        exitApplication()
                    }
                },
                state = windowState,
                title = "QobearVPN",
                icon = iconPainter,
            ) {
                window.minimumSize = Dimension(380, 680)
                QobearApp(vm)
            }
        }
    }
}
