package com.aidns.android.ui.screens

import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.border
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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material.icons.rounded.PowerSettingsNew
import androidx.compose.material.icons.rounded.TravelExplore
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aidns.android.core.AppSettings
import com.aidns.android.core.ProfileSpec
import com.aidns.android.ui.ServerCheck
import com.aidns.android.ui.ServerHealth
import com.aidns.android.ui.Tr
import com.aidns.android.ui.theme.LocalAiDnsPalette
import com.aidns.android.vpn.BridgeConnectionState
import com.aidns.android.vpn.BridgeRuntimeStatus
import com.aidns.android.vpn.UnderlyingNetworkInfo

enum class HomeService { CLAUDE, GEMINI, CHATGPT, DISCORD }

@Composable
fun HomeScreen(
    settings: AppSettings,
    server: ProfileSpec,
    status: BridgeRuntimeStatus,
    network: UnderlyingNetworkInfo,
    check: ServerCheck,
    permissionDenied: Boolean,
    tr: Tr,
    onToggle: () -> Unit,
    onOpenNetworkSettings: () -> Unit,
    onOpenServers: () -> Unit,
    onOpenSiteCheck: () -> Unit,
    onService: (HomeService, Boolean) -> Unit
) {
    val palette = LocalAiDnsPalette.current
    val on = status.state == BridgeConnectionState.CONNECTED
    val connecting = status.state == BridgeConnectionState.CONNECTING
    val serverBad = check.health == ServerHealth.NO_ANSWER || check.health == ServerHealth.NOT_UNBLOCKING

    val services = listOf(
        settings.claudeOn to "Claude",
        settings.geminiCore to "Gemini",
        settings.openaiSuffixes to "ChatGPT",
        settings.discordSuffixes to "Discord"
    ).filter { it.first }.map { it.second }

    val headline = when {
        connecting -> tr("Turning on…", "Включение…")
        on && check.health == ServerHealth.OFFLINE -> tr("No internet", "Нет интернета")
        on && serverBad -> tr("On, but the server does not work", "Включено, но сервер не работает")
        on -> tr("On", "Включено")
        status.state == BridgeConnectionState.ERROR -> tr("Could not turn on", "Не удалось включить")
        else -> tr("Off", "Выключено")
    }
    val explain = when {
        connecting -> ""
        on && check.health == ServerHealth.OFFLINE -> tr("Connect to Wi-Fi or mobile data.", "Подключитесь к Wi-Fi или мобильной сети.")
        on && serverBad -> tr("Choose another server below.", "Выберите другой сервер ниже.")
        on && services.isEmpty() -> tr("Choose below what to unblock.", "Выберите ниже, что открывать.")
        on -> tr("Working: ", "Работает: ") + services.joinToString(", ")
        permissionDenied -> tr(
            "Android asks for VPN permission. Tap the button again and choose OK.",
            "Android просит разрешение на VPN. Нажмите кнопку ещё раз и выберите «ОК»."
        )
        status.state == BridgeConnectionState.ERROR -> status.lastError
        else -> tr("Tap the button to turn on", "Нажмите кнопку, чтобы включить")
    }
    val color by animateColorAsState(
        when {
            on && (serverBad || check.health == ServerHealth.OFFLINE) -> palette.warn
            on -> palette.good
            connecting -> palette.warn
            status.state == BridgeConnectionState.ERROR -> palette.danger
            else -> palette.textSecondary
        },
        label = "power"
    )

    LazyColumn(
        modifier = Modifier.fillMaxSize().padding(horizontal = 16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        item {
            Column(
                Modifier.fillMaxWidth().padding(top = 20.dp, bottom = 8.dp),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                val action = if (on || connecting) tr("Turn off", "Выключить") else tr("Turn on", "Включить")
                Box(
                    Modifier
                        .size(156.dp)
                        .clip(CircleShape)
                        .background(color.copy(alpha = 0.14f))
                        .border(3.dp, color, CircleShape)
                        .clickable(role = Role.Button, onClick = onToggle)
                        .semantics { contentDescription = action },
                    contentAlignment = Alignment.Center
                ) {
                    if (connecting) CircularProgressIndicator(color = color, modifier = Modifier.size(60.dp))
                    else Icon(Icons.Rounded.PowerSettingsNew, null, tint = color, modifier = Modifier.size(72.dp))
                }
                Spacer(Modifier.height(16.dp))
                Text(
                    headline,
                    color = palette.textPrimary,
                    fontWeight = FontWeight.Bold,
                    fontSize = 24.sp,
                    lineHeight = 30.sp,
                    textAlign = TextAlign.Center
                )
                if (explain.isNotBlank()) {
                    Spacer(Modifier.height(4.dp))
                    Text(explain, color = palette.textSecondary, fontSize = 15.sp, lineHeight = 21.sp, textAlign = TextAlign.Center)
                }
            }
        }

        if (network.isStrictPrivateDns) {
            item {
                Card(border = palette.warn) {
                    Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        Text(
                            tr("Private DNS is getting in the way", "Мешает «Частный DNS»"),
                            color = palette.warn, fontWeight = FontWeight.SemiBold, fontSize = 16.sp
                        )
                        Text(
                            tr(
                                "Your phone sends DNS to ${network.privateDnsServerName}, past this app. Set Private DNS to Automatic or Off.",
                                "Телефон отправляет DNS на ${network.privateDnsServerName} в обход приложения. Переключите «Частный DNS» на «Авто» или «Выкл.»."
                            ),
                            color = palette.textPrimary, fontSize = 14.sp, lineHeight = 20.sp
                        )
                        Button(
                            onClick = onOpenNetworkSettings,
                            colors = ButtonDefaults.buttonColors(containerColor = palette.warn, contentColor = Color.Black)
                        ) { Text(tr("Open network settings", "Открыть настройки сети")) }
                    }
                }
            }
        }

        item { SectionTitle(tr("Server", "Сервер")) }
        item {
            Card(border = if (serverBad) palette.warn else null) {
                Row(
                    Modifier
                        .fillMaxWidth()
                        .clickable(role = Role.Button, onClick = onOpenServers)
                        .padding(16.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                        Text(
                            server.title,
                            color = palette.textPrimary, fontWeight = FontWeight.SemiBold, fontSize = 17.sp,
                            maxLines = 1, overflow = TextOverflow.Ellipsis
                        )
                        val (text, tone) = checkText(check, tr)
                        Text(
                            text,
                            color = when (tone) { 1 -> palette.good; 2 -> palette.warn; else -> palette.textSecondary },
                            fontSize = 14.sp
                        )
                    }
                    Text(tr("Change", "Сменить"), color = palette.accent, fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                    Spacer(Modifier.width(2.dp))
                    Icon(Icons.Rounded.ChevronRight, null, tint = palette.accent)
                }
            }
        }

        item { SectionTitle(tr("What to unblock", "Что открывать")) }
        item {
            Card {
                SwitchRow("Claude", tr("App and website", "Приложение и сайт"), settings.claudeOn) { onService(HomeService.CLAUDE, it) }
                RowDivider()
                SwitchRow("Gemini", tr("App, website, AI Studio, NotebookLM", "Приложение, сайт, AI Studio, NotebookLM"), settings.geminiCore) { onService(HomeService.GEMINI, it) }
                RowDivider()
                SwitchRow("ChatGPT", tr("App and website", "Приложение и сайт"), settings.openaiSuffixes) { onService(HomeService.CHATGPT, it) }
                RowDivider()
                SwitchRow("Discord", tr("Only if your server supports it", "Только если сервер его поддерживает"), settings.discordSuffixes) { onService(HomeService.DISCORD, it) }
            }
        }

        item {
            Card {
                LinkRow(
                    tr("A site does not open?", "Сайт не открывается?"),
                    tr("Check it and see what is wrong", "Проверьте, в чём причина"),
                    Icons.Rounded.TravelExplore,
                    onOpenSiteCheck
                )
            }
        }
        item { Spacer(Modifier.height(12.dp)) }
    }
}

/** Text and tone: 0 neutral, 1 good, 2 warning. */
fun checkText(check: ServerCheck, tr: Tr): Pair<String, Int> = when (check.health) {
    ServerHealth.CHECKING -> tr("Checking…", "Проверка…") to 0
    ServerHealth.OK -> tr("Works · ${check.ms} ms", "Работает · ${check.ms} мс") to 1
    ServerHealth.NO_ANSWER -> tr("Does not answer", "Не отвечает") to 2
    ServerHealth.NOT_UNBLOCKING -> tr("Does not unblock the chosen services", "Не открывает выбранные сервисы") to 2
    ServerHealth.OFFLINE -> tr("No internet", "Нет интернета") to 0
}
