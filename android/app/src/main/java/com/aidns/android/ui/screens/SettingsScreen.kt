package com.aidns.android.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.RadioButtonDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.graphics.drawable.toBitmap
import com.aidns.android.BuildConfig
import com.aidns.android.core.AddressPolicy
import com.aidns.android.core.AiThemeId
import com.aidns.android.core.AppLang
import com.aidns.android.core.AppSettings
import com.aidns.android.core.DomainRuleEngine
import com.aidns.android.core.FallbackDnsPreset
import com.aidns.android.core.ServiceDnsMode
import com.aidns.android.core.ServiceDnsOverride
import com.aidns.android.core.ServiceId
import com.aidns.android.ui.InstalledAppInfo
import com.aidns.android.ui.Tr
import com.aidns.android.ui.theme.LocalAiDnsPalette
import com.aidns.android.ui.theme.paletteFor

private fun serviceName(s: ServiceId) = when (s) {
    ServiceId.CLAUDE -> "Claude"
    ServiceId.GEMINI -> "Gemini / Google"
    ServiceId.OPENAI -> "ChatGPT"
    ServiceId.DISCORD -> "Discord"
}

private fun fallbackName(p: FallbackDnsPreset, s: AppSettings, tr: Tr) = when (p) {
    FallbackDnsPreset.SYSTEM -> tr("From your network (usual)", "Из вашей сети (обычно)")
    FallbackDnsPreset.CLOUDFLARE -> "Cloudflare · 1.1.1.1"
    FallbackDnsPreset.GOOGLE -> "Google · 8.8.8.8"
    FallbackDnsPreset.YANDEX -> "Yandex · 77.88.8.8"
    FallbackDnsPreset.ADGUARD -> tr("AdGuard · 94.140.14.14, fewer ads", "AdGuard · 94.140.14.14, меньше рекламы")
    FallbackDnsPreset.CUSTOM -> tr("Own IP", "Свой IP") + if (s.customFallbackDns.isBlank()) "" else " · ${s.customFallbackDns}"
}

private fun modeName(ov: ServiceDnsOverride?, tr: Tr) = when (ov?.mode) {
    ServiceDnsMode.CUSTOM -> ov.customServers.joinToString(", ").ifBlank { tr("chosen server", "выбранный сервер") }
    ServiceDnsMode.SYSTEM -> tr("directly", "напрямую")
    else -> tr("chosen server", "выбранный сервер")
}

@Composable
fun SettingsScreen(
    settings: AppSettings,
    tr: Tr,
    onOpenApps: () -> Unit,
    onOpenLog: () -> Unit,
    onSetDirectDomains: (Set<String>) -> Unit,
    onSetCustomRoutedDomains: (Set<String>) -> Unit,
    onSetFallbackDns: (FallbackDnsPreset, String?) -> Unit,
    onSetServiceOverride: (ServiceDnsOverride) -> Unit,
    onSetAllGoogle: (Boolean) -> Unit,
    onSetTheme: (AiThemeId) -> Unit,
    onSetLanguage: (AppLang) -> Unit,
    onSetAutoStart: (Boolean) -> Unit
) {
    val palette = LocalAiDnsPalette.current
    var dialog by rememberSaveable { mutableStateOf("") }
    fun count(n: Int, empty: String) = if (n == 0) empty else tr("Chosen: $n", "Выбрано: $n")

    LazyColumn(
        modifier = Modifier.fillMaxSize().padding(horizontal = 16.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        item { SectionTitle(tr("General", "Основное")) }
        item {
            Card {
                SwitchRow(
                    tr("Turn on after restart", "Включать после перезагрузки"),
                    tr("Starts together with the phone", "Запускается вместе с телефоном"),
                    settings.autoStartOnBoot, onSetAutoStart
                )
                RowDivider()
                Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(tr("Language", "Язык"), color = palette.textPrimary, fontSize = 16.sp, fontWeight = FontWeight.Medium, modifier = Modifier.weight(1f))
                    for (l in AppLang.entries) {
                        FilterChip(
                            selected = settings.language == l,
                            onClick = { onSetLanguage(l) },
                            label = { Text(if (l == AppLang.EN) "English" else "Русский", fontSize = 14.sp) },
                            colors = FilterChipDefaults.filterChipColors(
                                selectedContainerColor = palette.accentSoft,
                                selectedLabelColor = palette.textPrimary,
                                labelColor = palette.textSecondary
                            ),
                            modifier = Modifier.padding(start = 8.dp)
                        )
                    }
                }
                RowDivider()
                Row(Modifier.fillMaxWidth().padding(16.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(tr("Colour", "Цвет"), color = palette.textPrimary, fontSize = 16.sp, fontWeight = FontWeight.Medium, modifier = Modifier.weight(1f))
                    for (t in AiThemeId.entries) {
                        val selected = settings.themeId == t
                        Surface(
                            shape = CircleShape,
                            color = palette.surface1,
                            border = BorderStroke(2.dp, if (selected) palette.textPrimary else palette.surface1),
                            modifier = Modifier
                                .size(48.dp)
                                .clip(CircleShape)
                                .selectable(selected, role = Role.RadioButton) { onSetTheme(t) }
                                .semantics { contentDescription = t.key }
                        ) { Box(Modifier.padding(9.dp).clip(CircleShape).background(paletteFor(t).accent)) }
                    }
                }
            }
        }

        item { SectionTitle(tr("Extra (not needed for normal use)", "Дополнительно (обычно не нужно)")) }
        item {
            Card {
                LinkRow(
                    tr("Apps without AI DNS", "Приложения без AI DNS"),
                    count(settings.disallowedPackages.size, tr("Banks or games that dislike a VPN", "Банки или игры, которым мешает VPN")),
                    onClick = onOpenApps
                )
                RowDivider()
                LinkRow(
                    tr("More sites through the server", "Другие сайты через сервер"),
                    count(settings.customRoutedDomains.size, tr("Add your own sites", "Добавьте свои сайты"))
                ) { dialog = "routed" }
                RowDivider()
                LinkRow(
                    tr("Sites always opened directly", "Сайты всегда напрямую"),
                    count(settings.directDomains.size, tr("None", "Нет"))
                ) { dialog = "direct" }
                RowDivider()
                SwitchRow(
                    tr("All Google sites through the server", "Все сайты Google через сервер"),
                    tr("Only if Gemini does not open without it", "Только если без этого Gemini не открывается"),
                    settings.browserSuffixes, onSetAllGoogle
                )
                RowDivider()
                LinkRow(
                    tr("DNS for all other sites", "DNS для остальных сайтов"),
                    fallbackName(settings.fallbackDnsPreset, settings, tr)
                ) { dialog = "fallback" }
                RowDivider()
                LinkRow(
                    tr("Separate DNS for a service", "Отдельный DNS для сервиса"),
                    settings.serviceOverrides.filter { it.mode != ServiceDnsMode.BRIDGE }
                        .joinToString("; ") { "${serviceName(it.serviceId)}: ${modeName(it, tr)}" }
                        .ifBlank { tr("All use the chosen server", "Все через выбранный сервер") }
                ) { dialog = "services" }
                RowDivider()
                LinkRow(tr("Request log", "Журнал запросов"), tr("Which addresses were opened and how", "Какие адреса открывались и как"), onClick = onOpenLog)
            }
        }
        item {
            Text(
                "AI DNS ${BuildConfig.VERSION_NAME}",
                color = palette.textMuted, fontSize = 13.sp,
                modifier = Modifier.padding(start = 4.dp, top = 6.dp, bottom = 16.dp)
            )
        }
    }

    val close = { dialog = "" }
    when (dialog) {
        "routed" -> DomainsDialog(tr("More sites through the server", "Другие сайты через сервер"), settings.customRoutedDomains, tr, close) {
            onSetCustomRoutedDomains(it); close()
        }
        "direct" -> DomainsDialog(tr("Sites always opened directly", "Сайты всегда напрямую"), settings.directDomains, tr, close) {
            onSetDirectDomains(it); close()
        }
        "fallback" -> FallbackDialog(settings, tr, close) { p, csv -> onSetFallbackDns(p, csv); close() }
        "services" -> ServicesDialog(settings, tr, close, onSetServiceOverride)
    }
}

@Composable
private fun OptionRow(text: String, selected: Boolean, onClick: () -> Unit) {
    val palette = LocalAiDnsPalette.current
    Row(
        Modifier.fillMaxWidth().selectable(selected, role = Role.RadioButton, onClick = onClick).heightIn(min = 48.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        RadioButton(selected, onClick = null, colors = RadioButtonDefaults.colors(selectedColor = palette.good, unselectedColor = palette.textMuted))
        Spacer(Modifier.width(12.dp))
        Text(text, color = palette.textPrimary, fontSize = 15.sp)
    }
}

@Composable
private fun IpField(value: String, bad: Boolean, tr: Tr, onChange: (String) -> Unit) = OutlinedTextField(
    value = value, onValueChange = onChange, singleLine = true, isError = bad, colors = fieldColors(),
    label = { Text(tr("DNS server IP", "IP сервера DNS")) },
    supportingText = if (bad) ({ Text(tr("Enter an address like 85.209.148.147", "Введите адрес вида 85.209.148.147")) }) else null,
    modifier = Modifier.fillMaxWidth()
)

/** Up to two addresses separated by commas or spaces; null when any of them is not an IP address. */
private fun parseIps(text: String): List<String>? =
    text.split(',', ' ', ';').map { it.trim() }.filter { it.isNotEmpty() }
        .takeIf { list -> list.size in 1..2 && list.all { AddressPolicy.isIpLiteral(it) } }

@Composable
private fun FallbackDialog(settings: AppSettings, tr: Tr, onClose: () -> Unit, onSave: (FallbackDnsPreset, String?) -> Unit) {
    val palette = LocalAiDnsPalette.current
    var preset by remember { mutableStateOf(settings.fallbackDnsPreset) }
    var csv by remember { mutableStateOf(settings.customFallbackDns) }
    var bad by remember { mutableStateOf(false) }
    AlertDialog(
        onDismissRequest = onClose,
        containerColor = palette.surface1,
        title = { Text(tr("DNS for all other sites", "DNS для остальных сайтов"), color = palette.textPrimary) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                for (p in FallbackDnsPreset.entries) {
                    OptionRow(if (p == FallbackDnsPreset.CUSTOM) tr("Own IP", "Свой IP") else fallbackName(p, settings, tr), preset == p) { preset = p; bad = false }
                }
                if (preset == FallbackDnsPreset.CUSTOM) IpField(csv, bad, tr) { csv = it; bad = false }
            }
        },
        confirmButton = {
            TextButton(onClick = {
                if (preset != FallbackDnsPreset.CUSTOM) onSave(preset, null)
                else parseIps(csv)?.let { onSave(preset, it.joinToString(", ")) } ?: run { bad = true }
            }) { Text(tr("Save", "Сохранить"), color = palette.accent) }
        },
        dismissButton = { TextButton(onClick = onClose) { Text(tr("Cancel", "Отмена"), color = palette.textSecondary) } }
    )
}

@Composable
private fun ServicesDialog(settings: AppSettings, tr: Tr, onClose: () -> Unit, onSet: (ServiceDnsOverride) -> Unit) {
    val palette = LocalAiDnsPalette.current
    var service by remember { mutableStateOf<ServiceId?>(null) }
    val svc = service
    if (svc == null) {
        AlertDialog(
            onDismissRequest = onClose,
            containerColor = palette.surface1,
            title = { Text(tr("Separate DNS for a service", "Отдельный DNS для сервиса"), color = palette.textPrimary) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    for (s in ServiceId.entries) {
                        LinkRow(serviceName(s), modeName(settings.serviceOverrides.firstOrNull { it.serviceId == s }, tr)) { service = s }
                    }
                }
            },
            confirmButton = { TextButton(onClick = onClose) { Text(tr("Close", "Закрыть"), color = palette.accent) } }
        )
        return
    }
    val existing = settings.serviceOverrides.firstOrNull { it.serviceId == svc }
    var mode by remember(svc) { mutableStateOf(existing?.mode ?: ServiceDnsMode.BRIDGE) }
    var ips by remember(svc) { mutableStateOf(existing?.customServers?.joinToString(", ").orEmpty()) }
    var bad by remember(svc) { mutableStateOf(false) }
    AlertDialog(
        onDismissRequest = { service = null },
        containerColor = palette.surface1,
        title = { Text(serviceName(svc), color = palette.textPrimary) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                OptionRow(tr("Chosen server", "Выбранный сервер"), mode == ServiceDnsMode.BRIDGE) { mode = ServiceDnsMode.BRIDGE }
                OptionRow(tr("Own IP", "Свой IP"), mode == ServiceDnsMode.CUSTOM) { mode = ServiceDnsMode.CUSTOM }
                OptionRow(tr("Directly, not unblocked", "Напрямую, без разблокировки"), mode == ServiceDnsMode.SYSTEM) { mode = ServiceDnsMode.SYSTEM }
                if (mode == ServiceDnsMode.CUSTOM) IpField(ips, bad, tr) { ips = it; bad = false }
                if (svc == ServiceId.CLAUDE && mode == ServiceDnsMode.SYSTEM) Text(
                    tr("Claude will see your real location.", "Claude увидит ваше настоящее местоположение."),
                    color = palette.warn, fontSize = 14.sp
                )
            }
        },
        confirmButton = {
            TextButton(onClick = {
                val list = if (mode == ServiceDnsMode.CUSTOM) parseIps(ips) else emptyList()
                if (list == null) bad = true
                else {
                    onSet(ServiceDnsOverride(svc, mode, list))
                    service = null
                }
            }) { Text(tr("Save", "Сохранить"), color = palette.accent) }
        },
        dismissButton = { TextButton(onClick = { service = null }) { Text(tr("Back", "Назад"), color = palette.textSecondary) } }
    )
}

@Composable
private fun DomainsDialog(title: String, initial: Set<String>, tr: Tr, onClose: () -> Unit, onSave: (Set<String>) -> Unit) {
    val palette = LocalAiDnsPalette.current
    var text by rememberSaveable { mutableStateOf(initial.sorted().joinToString("\n")) }
    var wrong by rememberSaveable { mutableStateOf("") }
    AlertDialog(
        onDismissRequest = onClose,
        containerColor = palette.surface1,
        title = { Text(title, color = palette.textPrimary) },
        text = {
            OutlinedTextField(
                value = text,
                onValueChange = { text = it; wrong = "" },
                label = { Text(tr("One site per line", "По одному сайту в строке")) },
                placeholder = { Text("example.com", color = palette.textMuted) },
                isError = wrong.isNotEmpty(),
                supportingText = if (wrong.isNotEmpty()) ({ Text(tr("Not a site: ", "Это не сайт: ") + wrong) }) else null,
                minLines = 4, maxLines = 8, colors = fieldColors(),
                modifier = Modifier.fillMaxWidth()
            )
        },
        confirmButton = {
            TextButton(onClick = {
                val parts = text.split('\n', ',', ' ').map { it.trim() }.filter { it.isNotEmpty() }
                val bad = parts.firstOrNull { DomainRuleEngine.normalizeDomainInput(it) == null }
                if (bad != null) wrong = bad else onSave(parts.mapNotNull { DomainRuleEngine.normalizeDomainInput(it) }.toSet())
            }) { Text(tr("Save", "Сохранить"), color = palette.accent) }
        },
        dismissButton = { TextButton(onClick = onClose) { Text(tr("Cancel", "Отмена"), color = palette.textSecondary) } }
    )
}

@Composable
fun AppsScreen(settings: AppSettings, apps: List<InstalledAppInfo>, tr: Tr, onToggle: (String) -> Unit) {
    val palette = LocalAiDnsPalette.current
    var search by rememberSaveable { mutableStateOf("") }
    val shown = remember(apps, search) {
        val q = search.trim()
        // Chosen apps come first when the screen opens; ticking one does not move it away from the finger.
        apps.sortedByDescending { it.packageName in settings.disallowedPackages }
            .filter { q.isEmpty() || it.label.contains(q, true) || it.packageName.contains(q, true) }
    }
    LazyColumn(Modifier.fillMaxSize().padding(horizontal = 16.dp)) {
        item {
            Column(Modifier.padding(top = 8.dp, bottom = 8.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(
                    tr("Ticked apps work as if AI DNS were off.", "Отмеченные приложения работают так, будто AI DNS выключен."),
                    color = palette.textSecondary, fontSize = 14.sp
                )
                OutlinedTextField(
                    search, { search = it }, label = { Text(tr("Find an app", "Найти приложение")) },
                    singleLine = true, colors = fieldColors(), modifier = Modifier.fillMaxWidth()
                )
            }
        }
        items(shown, key = { it.packageName }) { app ->
            val checked = app.packageName in settings.disallowedPackages
            val bmp = remember(app.packageName) { runCatching { app.icon?.toBitmap(96, 96)?.asImageBitmap() }.getOrNull() }
            Row(
                Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .toggleable(checked, role = Role.Checkbox) { onToggle(app.packageName) }
                    .heightIn(min = 56.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Box(Modifier.size(38.dp)) { if (bmp != null) Image(bmp, null, Modifier.fillMaxSize()) }
                Spacer(Modifier.width(14.dp))
                Text(app.label, color = palette.textPrimary, fontSize = 16.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                Checkbox(checked, onCheckedChange = null, modifier = Modifier.padding(12.dp))
            }
        }
        item { Spacer(Modifier.height(16.dp)) }
    }
}
