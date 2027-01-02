package com.aidns.android.ui.screens

import androidx.compose.foundation.layout.Arrangement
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
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Bolt
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.Stop
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.RadioButtonDefaults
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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aidns.android.core.AppSettings
import com.aidns.android.core.CustomProfileConfig
import com.aidns.android.core.IpServers
import com.aidns.android.core.ProfileCatalog
import com.aidns.android.core.ProfileSpec
import com.aidns.android.net.ProfileBenchResult
import com.aidns.android.ui.BenchmarkUiState
import com.aidns.android.ui.ServerCheck
import com.aidns.android.ui.Tr
import com.aidns.android.ui.theme.LocalAiDnsPalette

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ServersScreen(
    settings: AppSettings,
    catalog: ProfileCatalog,
    bench: BenchmarkUiState,
    check: ServerCheck,
    tr: Tr,
    onFindFastest: () -> Unit,
    onStop: () -> Unit,
    onSelect: (String) -> Unit,
    onAddIp: (String) -> Boolean,
    onRemoveIp: (String) -> Unit,
    onSaveDoh: (name: String, template: String, servers: String) -> Unit
) {
    val palette = LocalAiDnsPalette.current
    val keyboard = LocalSoftwareKeyboardController.current
    var ip by rememberSaveable { mutableStateOf("") }
    var ipError by rememberSaveable { mutableStateOf(false) }
    var showMore by rememberSaveable { mutableStateOf(false) }
    var showDoh by rememberSaveable { mutableStateOf(false) }
    var details by remember { mutableStateOf<ProfileSpec?>(null) }

    val active = settings.resolveActiveProfile(catalog)
    val rank = remember(bench.lastSummary) {
        bench.lastSummary?.results?.withIndex()?.associate { (i, r) -> r.id to i }.orEmpty()
    }
    // The server in use at opening comes first; rows do not jump when another one is tapped.
    val firstId = rememberSaveable(bench.lastSummary?.winnerId) { active.id }
    fun ordered(list: List<ProfileSpec>) =
        list.sortedWith(compareBy({ it.id != firstId }, { rank[it.id] ?: Int.MAX_VALUE }))
    val mine = settings.ipServers.mapNotNull { IpServers.specFor(IpServers.idFor(it)) } +
        listOfNotNull(settings.customProfile.toProfileSpec())
    // The server in use is always visible, even when it belongs to the folded list.
    val (extra, main) = catalog.profiles.partition { it.reserve && it.id != active.id }

    val add: () -> Unit = {
        if (onAddIp(ip)) {
            ip = ""
            ipError = false
            keyboard?.hide()
        } else ipError = true
    }

    @Composable
    fun row(p: ProfileSpec, onDelete: (() -> Unit)? = null) = ServerRow(
        profile = p,
        selected = p.id == active.id,
        result = bench.liveResults[p.id],
        check = check,
        tr = tr,
        onSelect = { onSelect(p.id) },
        onDetails = { details = p },
        onDelete = onDelete
    )

    LazyColumn(
        modifier = Modifier.fillMaxSize().padding(horizontal = 16.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        item {
            Column(Modifier.padding(top = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(
                    onClick = if (bench.running) onStop else onFindFastest,
                    colors = ButtonDefaults.buttonColors(
                        containerColor = if (bench.running) palette.surface2 else palette.accent,
                        contentColor = Color.White
                    ),
                    shape = RoundedCornerShape(16.dp),
                    modifier = Modifier.fillMaxWidth().heightIn(min = 56.dp)
                ) {
                    Icon(if (bench.running) Icons.Rounded.Stop else Icons.Rounded.Bolt, null)
                    Spacer(Modifier.width(8.dp))
                    Text(
                        if (bench.running) tr("Stop", "Остановить") else tr("Pick the fastest for me", "Подобрать самый быстрый"),
                        fontSize = 16.sp, fontWeight = FontWeight.SemiBold
                    )
                }
                if (bench.running) {
                    LinearProgressIndicator(
                        progress = { if (bench.total > 0) bench.done.toFloat() / bench.total else 0f },
                        color = palette.accent,
                        trackColor = palette.surface2,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
                val summary = bench.lastSummary
                val note = when {
                    bench.running -> tr("Checked ${bench.done} of ${bench.total}", "Проверено ${bench.done} из ${bench.total}")
                    summary == null -> tr("Tests all servers, takes less than a minute", "Проверит все серверы, это меньше минуты")
                    summary.winnerId == null -> tr("No server passed the test. The old one is kept.", "Ни один сервер не прошёл проверку. Оставлен прежний.")
                    else -> tr("Done. Now using: ", "Готово. Теперь используется: ") +
                        ((mine + catalog.profiles).firstOrNull { it.id == summary.winnerId }?.title ?: summary.winnerId)
                }
                Text(note, color = palette.textSecondary, fontSize = 14.sp, modifier = Modifier.padding(horizontal = 4.dp))
            }
        }

        item { SectionTitle(tr("Your servers", "Свои серверы")) }
        item {
            Card {
                Column(Modifier.padding(16.dp)) {
                    Row(verticalAlignment = Alignment.Top) {
                        OutlinedTextField(
                            value = ip,
                            onValueChange = { ip = it; ipError = false },
                            label = { Text(tr("Server IP", "IP сервера")) },
                            placeholder = { Text("85.209.148.147", color = palette.textMuted) },
                            isError = ipError,
                            supportingText = if (ipError) {
                                { Text(tr("Enter an address like 85.209.148.147", "Введите адрес вида 85.209.148.147")) }
                            } else null,
                            singleLine = true,
                            colors = fieldColors(),
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal, imeAction = ImeAction.Done),
                            keyboardActions = KeyboardActions(onDone = { add() }),
                            modifier = Modifier.weight(1f)
                        )
                        Spacer(Modifier.width(10.dp))
                        Button(
                            onClick = add,
                            enabled = ip.isNotBlank(),
                            shape = RoundedCornerShape(12.dp),
                            colors = ButtonDefaults.buttonColors(containerColor = palette.accent, contentColor = Color.White),
                            modifier = Modifier.padding(top = 8.dp).heightIn(min = 56.dp)
                        ) { Text(tr("Add", "Добавить")) }
                    }
                }
                mine.forEach { p ->
                    RowDivider()
                    row(p, onDelete = if (p.plain) ({ onRemoveIp(p.servers.first()) }) else null)
                }
                RowDivider()
                TextButton(onClick = { showDoh = true }, modifier = Modifier.padding(horizontal = 6.dp, vertical = 4.dp)) {
                    Text(
                        if (settings.customProfile.isValid()) tr("Change the https:// server", "Изменить сервер https://")
                        else tr("Add a server with an https:// address", "Добавить сервер с адресом https://"),
                        color = palette.accent, fontSize = 14.sp
                    )
                }
            }
        }

        item { SectionTitle(tr("Ready servers", "Готовые серверы")) }
        items(ordered(main), key = { it.id }) { p -> Card(border = if (p.id == active.id) palette.good else null) { row(p) } }

        item {
            TextButton(onClick = { showMore = !showMore }, modifier = Modifier.fillMaxWidth()) {
                Text(
                    if (showMore) tr("Hide spare servers", "Скрыть запасные серверы")
                    else tr("Show ${extra.size} spare servers", "Показать запасные серверы (${extra.size})"),
                    color = palette.accent, fontSize = 15.sp
                )
            }
        }
        if (showMore) items(ordered(extra), key = { it.id }) { p -> Card { row(p) } }
        item { Spacer(Modifier.height(12.dp)) }
    }

    details?.let { p ->
        ModalBottomSheet(onDismissRequest = { details = null }, containerColor = palette.surface1) {
            LazyColumn(
                Modifier.fillMaxWidth().padding(horizontal = 20.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                item { Text(p.title, color = palette.textPrimary, fontWeight = FontWeight.Bold, fontSize = 20.sp) }
                item {
                    Text(
                        if (p.plain) tr(
                            "Ordinary DNS by IP address. It is not encrypted: your provider can see which of the chosen services you open. If the provider replaces the answer with Claude's real address, the app blocks it.",
                            "Обычный DNS по IP-адресу. Он не шифруется: провайдер видит, какие из выбранных сервисов вы открываете. Если провайдер подменит ответ настоящим адресом Claude, приложение его заблокирует."
                        ) else p.template,
                        color = palette.textSecondary, fontSize = 14.sp, lineHeight = 20.sp
                    )
                }
                if (!p.plain) item { Text("IP: " + p.servers.joinToString(", "), color = palette.textSecondary, fontSize = 14.sp) }
                // Catalog notes are written in Russian only.
                if (tr.ru && !p.plain && !p.custom && p.note.isNotBlank()) {
                    item { Text(p.note, color = palette.textSecondary, fontSize = 14.sp, lineHeight = 20.sp) }
                }
                p.evidence?.let { ev -> item { Text(ev.summary(!tr.ru), color = palette.textMuted, fontSize = 13.sp, lineHeight = 18.sp) } }
                items(bench.liveResults[p.id]?.domains.orEmpty()) { d ->
                    val ok = d.resolved && d.tlsOk
                    Row(Modifier.fillMaxWidth()) {
                        Text(d.host, color = palette.textPrimary, fontSize = 13.sp, modifier = Modifier.weight(1f))
                        Text(
                            when {
                                ok -> "OK"
                                d.error == "NOT_UNBLOCKED" -> tr("not unblocked", "не открывает")
                                else -> tr("no", "нет")
                            },
                            color = if (ok) palette.good else palette.warn, fontSize = 13.sp
                        )
                    }
                }
                item { Spacer(Modifier.height(28.dp)) }
            }
        }
    }

    if (showDoh) {
        var name by rememberSaveable { mutableStateOf(settings.customProfile.name) }
        var url by rememberSaveable { mutableStateOf(settings.customProfile.template) }
        var ips by rememberSaveable { mutableStateOf(settings.customProfile.servers.joinToString(", ")) }
        var bad by rememberSaveable { mutableStateOf(false) }
        AlertDialog(
            onDismissRequest = { showDoh = false },
            containerColor = palette.surface1,
            title = { Text(tr("Server with https://", "Сервер с https://"), color = palette.textPrimary) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(name, { name = it }, label = { Text(tr("Name (any)", "Название (любое)")) }, singleLine = true, colors = fieldColors())
                    OutlinedTextField(
                        url, { url = it; bad = false }, label = { Text(tr("Address", "Адрес")) },
                        placeholder = { Text("https://example.com/dns-query", color = palette.textMuted) },
                        singleLine = true, colors = fieldColors(),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri)
                    )
                    OutlinedTextField(
                        ips, { ips = it; bad = false }, label = { Text(tr("Its IP addresses, up to 4", "Его IP-адреса, до 4")) },
                        singleLine = true, colors = fieldColors()
                    )
                    if (bad) Text(
                        tr("The address must start with https:// and have at least one public IP.", "Адрес должен начинаться с https://, и нужен хотя бы один публичный IP."),
                        color = palette.danger, fontSize = 13.sp
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    val servers = ips.split(',', ' ', ';').map { it.trim() }.filter { it.isNotEmpty() }
                    if (CustomProfileConfig(name, url, servers).isValid()) {
                        onSaveDoh(name, url, ips)
                        showDoh = false
                    } else bad = true
                }) { Text(tr("Save and use", "Сохранить и включить"), color = palette.accent) }
            },
            dismissButton = {
                TextButton(onClick = { showDoh = false }) { Text(tr("Cancel", "Отмена"), color = palette.textSecondary) }
            }
        )
    }
}

@Composable
private fun ServerRow(
    profile: ProfileSpec,
    selected: Boolean,
    result: ProfileBenchResult?,
    check: ServerCheck,
    tr: Tr,
    onSelect: () -> Unit,
    onDetails: () -> Unit,
    onDelete: (() -> Unit)?
) {
    val palette = LocalAiDnsPalette.current
    val (text, tone) = when {
        selected -> checkText(check, tr)
        result != null -> resultText(result, tr)
        profile.plain -> listOf(profile.note, tr("not encrypted", "без шифрования")).filter { it.isNotBlank() }.joinToString(" · ") to 0
        else -> tr("Tap to use", "Нажмите, чтобы выбрать") to 0
    }
    Row(
        Modifier
            .fillMaxWidth()
            .selectable(selected = selected, role = Role.RadioButton, onClick = onSelect)
            .heightIn(min = 64.dp)
            .padding(start = 14.dp, end = 4.dp, top = 8.dp, bottom = 8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        RadioButton(
            selected = selected, onClick = null,
            colors = RadioButtonDefaults.colors(selectedColor = palette.good, unselectedColor = palette.textMuted)
        )
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(
                profile.title, color = palette.textPrimary, fontSize = 16.sp,
                fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium,
                maxLines = 1, overflow = TextOverflow.Ellipsis
            )
            Text(
                text, fontSize = 14.sp,
                color = when (tone) { 1 -> palette.good; 2 -> palette.warn; else -> palette.textSecondary }
            )
        }
        IconButton(onClick = onDetails) {
            Icon(Icons.Rounded.Info, tr("Details", "Подробнее"), tint = palette.textMuted, modifier = Modifier.size(22.dp))
        }
        if (onDelete != null) IconButton(onClick = onDelete) {
            Icon(Icons.Rounded.DeleteOutline, tr("Remove", "Удалить"), tint = palette.textMuted, modifier = Modifier.size(22.dp))
        }
    }
}

private fun resultText(r: ProfileBenchResult, tr: Tr): Pair<String, Int> {
    val ms = if (r.medianMs >= 0) tr(" · ${r.medianMs} ms", " · ${r.medianMs} мс") else ""
    return when (r.verdict) {
        "Good" -> tr("Works", "Работает") + ms to 1
        "Slow" -> tr("Works slowly", "Работает медленно") + ms to 2
        "Flaky" -> tr("Unstable", "Нестабильно") + ms to 2
        "Partial" -> tr("Opens only some services", "Открывает не всё") + ms to 2
        "Dead" -> tr("Does not answer", "Не отвечает") to 2
        "Incompatible" -> tr("Does not unblock", "Не открывает") to 2
        else -> tr("Not tested", "Не проверен") to 0
    }
}
