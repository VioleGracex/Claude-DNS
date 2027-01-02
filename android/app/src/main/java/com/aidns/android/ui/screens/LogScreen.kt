package com.aidns.android.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aidns.android.ui.Tr
import com.aidns.android.ui.theme.LocalAiDnsPalette
import com.aidns.android.vpn.BridgeRuntimeStatus
import com.aidns.android.vpn.DnsQueryLogEntry
import com.aidns.android.vpn.QueryRouteKind

@Composable
fun LogScreen(logs: List<DnsQueryLogEntry>, status: BridgeRuntimeStatus, tr: Tr, onClear: () -> Unit) {
    val palette = LocalAiDnsPalette.current
    if (logs.isEmpty()) {
        Box(Modifier.fillMaxSize().padding(32.dp), contentAlignment = Alignment.Center) {
            Text(
                tr("Nothing yet. Turn AI DNS on and open a site.", "Пока пусто. Включите AI DNS и откройте сайт."),
                color = palette.textSecondary, fontSize = 15.sp, textAlign = TextAlign.Center
            )
        }
        return
    }
    LazyColumn(Modifier.fillMaxSize().padding(horizontal = 16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        item {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    tr("Through the server: ", "Через сервер: ") + status.routedQueries +
                        tr(" · directly: ", " · напрямую: ") + status.bypassedQueries,
                    color = palette.textSecondary, fontSize = 14.sp, modifier = Modifier.weight(1f)
                )
                TextButton(onClick = onClear) { Text(tr("Clear", "Очистить"), color = palette.accent) }
            }
        }
        items(logs, key = { it.id }) { e ->
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(e.domain, color = palette.textPrimary, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(
                        "${e.timeText} · ${e.qtype} · ${e.resolverLabel} → ${e.answerSummary}",
                        color = palette.textSecondary, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis
                    )
                }
                Text(
                    when (e.route) {
                        QueryRouteKind.BLOCKED_BOGUS -> tr("blocked", "блок")
                        QueryRouteKind.CACHE_HIT -> tr("saved", "из памяти")
                        else -> tr("${e.latencyMs} ms", "${e.latencyMs} мс")
                    },
                    color = when (e.route) {
                        QueryRouteKind.BRIDGE_DOH, QueryRouteKind.CUSTOM_DNS -> palette.good
                        QueryRouteKind.BLOCKED_BOGUS -> palette.danger
                        else -> palette.textSecondary
                    },
                    fontSize = 13.sp, modifier = Modifier.padding(start = 8.dp)
                )
            }
        }
    }
}
