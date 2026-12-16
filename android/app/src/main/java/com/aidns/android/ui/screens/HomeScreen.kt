package com.aidns.android.ui.screens

import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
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
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ListAlt
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.PowerSettingsNew
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material.icons.rounded.Shield
import androidx.compose.material.icons.rounded.SwapHoriz
import androidx.compose.material.icons.rounded.WarningAmber
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aidns.android.core.AppSettings
import com.aidns.android.core.CatalogRepository
import com.aidns.android.core.ProfileCatalog
import com.aidns.android.core.ServiceDnsMode
import com.aidns.android.core.ServiceDnsOverride
import com.aidns.android.core.ServiceId
import com.aidns.android.ui.UiStrings
import com.aidns.android.ui.theme.LocalAiDnsPalette
import com.aidns.android.vpn.BridgeConnectionState
import com.aidns.android.vpn.BridgeRuntimeStatus
import com.aidns.android.vpn.DnsQueryLogEntry
import com.aidns.android.vpn.QueryRouteKind
import com.aidns.android.vpn.UnderlyingNetworkInfo

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun HomeScreen(
    settings: AppSettings,
    catalog: ProfileCatalog,
    bridgeStatus: BridgeRuntimeStatus,
    networkInfo: UnderlyingNetworkInfo,
    logs: List<DnsQueryLogEntry>,
    strings: UiStrings,
    onToggleConnect: () -> Unit,
    onOpenNetworkSettings: () -> Unit,
    onSelectProfile: (String) -> Unit,
    onToggleTargets: (
        claudeCore: Boolean?,
        claudeDesktop: Boolean?,
        geminiCore: Boolean?,
        openaiSuffixes: Boolean?,
        browserSuffixes: Boolean?,
        discordSuffixes: Boolean?
    ) -> Unit,
    onSetServiceOverride: (ServiceDnsOverride) -> Unit,
    onClearLogs: () -> Unit
) {
    val palette = LocalAiDnsPalette.current
    val activeProfile = remember(settings, catalog) { settings.resolveActiveProfile(catalog) }
    var showProfileSheet by remember { mutableStateOf(false) }
    var showLogSheet by remember { mutableStateOf(false) }
    var overrideService by remember { mutableStateOf<ServiceId?>(null) }

    val isConnected = bridgeStatus.state == BridgeConnectionState.CONNECTED
    val isConnecting = bridgeStatus.state == BridgeConnectionState.CONNECTING
    val statusColor by animateColorAsState(
        targetValue = when (bridgeStatus.state) {
            BridgeConnectionState.CONNECTED -> palette.good
            BridgeConnectionState.CONNECTING -> palette.warn
            BridgeConnectionState.ERROR -> palette.danger
            BridgeConnectionState.DISCONNECTED -> palette.textMuted
        },
        label = "statusColor"
    )

    LazyColumn(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 16.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp)
    ) {
        item { Spacer(Modifier.height(6.dp)) }

        if (networkInfo.isStrictPrivateDns) {
            item {
                Surface(
                    shape = RoundedCornerShape(12.dp),
                    color = palette.warnSoft,
                    border = BorderStroke(1.dp, palette.warn.copy(alpha = 0.45f)),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(
                        modifier = Modifier.padding(14.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Icon(
                                Icons.Rounded.WarningAmber,
                                contentDescription = null,
                                tint = palette.warn,
                                modifier = Modifier.size(20.dp)
                            )
                            Spacer(Modifier.width(8.dp))
                            Text(
                                strings.privateDnsTitle,
                                color = palette.textPrimary,
                                fontWeight = FontWeight.SemiBold,
                                fontSize = 14.sp
                            )
                        }
                        Text(
                            "${strings.privateDnsDesc} (${networkInfo.privateDnsServerName})",
                            color = palette.textSecondary,
                            fontSize = 12.sp,
                            lineHeight = 17.sp
                        )
                        OutlinedButton(
                            onClick = onOpenNetworkSettings,
                            border = BorderStroke(1.dp, palette.warn),
                            colors = ButtonDefaults.outlinedButtonColors(contentColor = palette.warn)
                        ) {
                            Icon(Icons.Rounded.Settings, null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(strings.openSettings, fontSize = 12.sp)
                        }
                    }
                }
            }
        }

        // Hero Card
        item {
            Surface(
                shape = RoundedCornerShape(16.dp),
                color = palette.surface1,
                border = BorderStroke(
                    1.dp,
                    if (isConnected) palette.good.copy(alpha = 0.4f) else palette.borderSubtle
                ),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(
                    modifier = Modifier.padding(18.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Box(
                                modifier = Modifier
                                    .size(40.dp)
                                    .clip(RoundedCornerShape(10.dp))
                                    .background(statusColor.copy(alpha = 0.16f))
                                    .border(1.dp, statusColor.copy(alpha = 0.4f), RoundedCornerShape(10.dp)),
                                contentAlignment = Alignment.Center
                            ) {
                                Icon(Icons.Rounded.Shield, null, tint = statusColor)
                            }
                            Spacer(Modifier.width(12.dp))
                            Column {
                                Text(
                                    when (bridgeStatus.state) {
                                        BridgeConnectionState.CONNECTED -> strings.statusConnected
                                        BridgeConnectionState.CONNECTING -> strings.statusConnecting
                                        BridgeConnectionState.ERROR -> strings.statusError
                                        BridgeConnectionState.DISCONNECTED -> strings.statusDisconnected
                                    },
                                    color = palette.textPrimary,
                                    fontWeight = FontWeight.Bold,
                                    fontSize = 17.sp
                                )
                                Text(
                                    buildString {
                                        append(networkInfo.transportLabel.ifBlank { "Offline" })
                                        if (bridgeStatus.lastError.isNotBlank()) {
                                            append(" · ")
                                            append(bridgeStatus.lastError)
                                        }
                                    },
                                    color = if (bridgeStatus.lastError.isNotBlank()) palette.danger else palette.textSecondary,
                                    fontSize = 12.sp,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                                )
                            }
                        }
                    }

                    // Active Profile Pill Row
                    Surface(
                        shape = RoundedCornerShape(10.dp),
                        color = palette.surface2,
                        border = BorderStroke(1.dp, palette.borderSubtle),
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable { showProfileSheet = true }
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(strings.activeProfile, color = palette.textMuted, fontSize = 11.sp)
                                Text(
                                    if (activeProfile.custom) activeProfile.note.ifBlank { activeProfile.host }
                                    else activeProfile.id,
                                    color = palette.textPrimary,
                                    fontWeight = FontWeight.SemiBold,
                                    fontSize = 14.sp
                                )
                                Text(
                                    activeProfile.servers.joinToString(", "),
                                    color = palette.textSecondary,
                                    fontSize = 11.sp,
                                    fontFamily = FontFamily.Monospace
                                )
                            }
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Text(strings.changeProfile, color = palette.accent, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                                Spacer(Modifier.width(4.dp))
                                Icon(Icons.Rounded.SwapHoriz, null, tint = palette.accent, modifier = Modifier.size(18.dp))
                            }
                        }
                    }

                    // Metrics Strip
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        StatTile(strings.routedLabel, bridgeStatus.routedQueries.toString(), palette.good, Modifier.weight(1f))
                        StatTile(strings.directLabel, bridgeStatus.bypassedQueries.toString(), palette.info, Modifier.weight(1f))
                        StatTile(strings.cacheLabel, bridgeStatus.cacheHits.toString(), palette.textSecondary, Modifier.weight(1f))
                    }

                    // Primary Connect + Log buttons
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        Button(
                            onClick = onToggleConnect,
                            enabled = !isConnecting,
                            colors = ButtonDefaults.buttonColors(
                                containerColor = if (isConnected) palette.surface2 else palette.accent,
                                contentColor = Color.White
                            ),
                            border = if (isConnected) BorderStroke(1.dp, palette.borderStrong) else null,
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier
                                .weight(1f)
                                .height(48.dp)
                        ) {
                            Icon(Icons.Rounded.PowerSettingsNew, null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(8.dp))
                            Text(
                                if (isConnected) strings.disconnectBtn else strings.connectBtn,
                                fontWeight = FontWeight.Bold,
                                fontSize = 15.sp
                            )
                        }

                        OutlinedButton(
                            onClick = { showLogSheet = true },
                            border = BorderStroke(1.dp, palette.borderSubtle),
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier.height(48.dp)
                        ) {
                            Icon(Icons.AutoMirrored.Rounded.ListAlt, null, tint = palette.textPrimary, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(strings.liveLogBtn, color = palette.textPrimary, fontSize = 13.sp)
                        }
                    }
                }
            }
        }

        // Target Services Section
        item {
            Text(
                strings.targetServices,
                color = palette.textPrimary,
                fontWeight = FontWeight.Bold,
                fontSize = 15.sp,
                modifier = Modifier.padding(top = 4.dp)
            )
        }

        item {
            Surface(
                shape = RoundedCornerShape(14.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp)) {
                    ServiceToggleRow(
                        title = strings.targetClaudeCli,
                        subtitle = "api.anthropic.com, claude.ai, platform.claude.com",
                        checked = settings.claudeCore,
                        onCheckedChange = { onToggleTargets(it, null, null, null, null, null) }
                    )
                    HorizontalDivider(color = palette.borderSubtle, modifier = Modifier.padding(vertical = 8.dp))
                    ServiceToggleRow(
                        title = strings.targetClaudeDesktop,
                        subtitle = "claude.com, sso.claude.com, assets-proxy.anthropic.com",
                        checked = settings.claudeDesktop,
                        onCheckedChange = { onToggleTargets(null, it, null, null, null, null) }
                    )
                    HorizontalDivider(color = palette.borderSubtle, modifier = Modifier.padding(vertical = 8.dp))
                    ServiceToggleRow(
                        title = strings.targetGemini,
                        subtitle = "generativelanguage.googleapis.com, daily-cloudcode-pa",
                        checked = settings.geminiCore,
                        onCheckedChange = { onToggleTargets(null, null, it, null, null, null) }
                    )
                    HorizontalDivider(color = palette.borderSubtle, modifier = Modifier.padding(vertical = 8.dp))
                    ServiceToggleRow(
                        title = strings.targetOpenAi,
                        subtitle = ".openai.com, .chatgpt.com, .oaistatic.com",
                        checked = settings.openaiSuffixes,
                        onCheckedChange = { onToggleTargets(null, null, null, it, null, null) }
                    )
                    HorizontalDivider(color = palette.borderSubtle, modifier = Modifier.padding(vertical = 8.dp))
                    ServiceToggleRow(
                        title = strings.targetBrowser,
                        subtitle = ".anthropic.com, .claude.ai, .google.com, .googleapis.com",
                        checked = settings.browserSuffixes,
                        onCheckedChange = { onToggleTargets(null, null, null, null, it, null) }
                    )
                    HorizontalDivider(color = palette.borderSubtle, modifier = Modifier.padding(vertical = 8.dp))
                    ServiceToggleRow(
                        title = strings.targetDiscord,
                        subtitle = ".discord.com, .discord.gg, .discordapp.com",
                        checked = settings.discordSuffixes,
                        onCheckedChange = { onToggleTargets(null, null, null, null, null, it) }
                    )
                }
            }
        }

        // Per-service DNS Overrides
        item {
            Surface(
                shape = RoundedCornerShape(14.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(
                    modifier = Modifier.padding(14.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    Text(
                        strings.perServiceOverride,
                        color = palette.textPrimary,
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 14.sp
                    )
                    FlowRow(
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        for (svc in ServiceId.entries) {
                            val ov = settings.serviceOverrides.firstOrNull { it.serviceId == svc }
                            val modeText = when (ov?.mode) {
                                ServiceDnsMode.CUSTOM -> ov.customServers.firstOrNull() ?: strings.modeCustom
                                ServiceDnsMode.SYSTEM -> strings.modeSystem
                                else -> strings.modeBridge
                            }
                            FilterChip(
                                selected = ov != null && ov.mode != ServiceDnsMode.BRIDGE,
                                onClick = { overrideService = svc },
                                label = {
                                    Text("${svc.id.replaceFirstChar { it.uppercase() }}: $modeText", fontSize = 12.sp)
                                },
                                colors = FilterChipDefaults.filterChipColors(
                                    selectedContainerColor = palette.accentSoft,
                                    selectedLabelColor = palette.textPrimary
                                )
                            )
                        }
                    }
                }
            }
        }

        item { Spacer(Modifier.height(16.dp)) }
    }

    // Quick Profile Switcher Sheet
    if (showProfileSheet) {
        ModalBottomSheet(
            onDismissRequest = { showProfileSheet = false },
            containerColor = palette.surface1
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp, vertical = 8.dp)
            ) {
                Text(
                    strings.activeProfile,
                    color = palette.textPrimary,
                    fontWeight = FontWeight.Bold,
                    fontSize = 16.sp,
                    modifier = Modifier.padding(bottom = 10.dp)
                )
                LazyColumn(
                    modifier = Modifier.height(360.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    if (settings.customProfile.isValid()) {
                        item {
                            val selected = settings.selectedProfileId == CatalogRepository.CUSTOM_PROFILE_ID
                            ProfileQuickRow(
                                title = settings.customProfile.name.ifBlank { strings.customDoh },
                                subtitle = settings.customProfile.servers.joinToString(", "),
                                badge = "CUSTOM",
                                selected = selected,
                                onClick = {
                                    onSelectProfile(CatalogRepository.CUSTOM_PROFILE_ID)
                                    showProfileSheet = false
                                }
                            )
                        }
                    }
                    items(catalog.profiles, key = { it.id }) { p ->
                        val selected = settings.selectedProfileId.equals(p.id, ignoreCase = true)
                        ProfileQuickRow(
                            title = p.id,
                            subtitle = p.servers.joinToString(", "),
                            badge = if (p.reserve) "RES" else if (p.experimental) "EXP" else p.slot,
                            selected = selected,
                            onClick = {
                                onSelectProfile(p.id)
                                showProfileSheet = false
                            }
                        )
                    }
                }
                Spacer(Modifier.height(16.dp))
            }
        }
    }

    // Live DNS Log Sheet
    if (showLogSheet) {
        ModalBottomSheet(
            onDismissRequest = { showLogSheet = false },
            containerColor = palette.surface1
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp, vertical = 8.dp)
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        "${strings.liveLogBtn} (${logs.size})",
                        color = palette.textPrimary,
                        fontWeight = FontWeight.Bold,
                        fontSize = 16.sp
                    )
                    Row {
                        IconButton(onClick = onClearLogs) {
                            Icon(Icons.Rounded.DeleteOutline, null, tint = palette.textSecondary)
                        }
                        IconButton(onClick = { showLogSheet = false }) {
                            Icon(Icons.Rounded.Close, null, tint = palette.textSecondary)
                        }
                    }
                }
                HorizontalDivider(color = palette.borderSubtle)
                LazyColumn(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(380.dp)
                        .padding(top = 8.dp),
                    verticalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    items(logs, key = { it.id }) { entry ->
                        val tagColor = when (entry.route) {
                            QueryRouteKind.BRIDGE_DOH -> palette.good
                            QueryRouteKind.CUSTOM_DNS -> palette.info
                            QueryRouteKind.CACHE_HIT -> palette.textMuted
                            QueryRouteKind.BLOCKED_BOGUS -> palette.danger
                            QueryRouteKind.SYSTEM_DNS -> palette.textSecondary
                        }
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(8.dp))
                                .background(palette.surface2)
                                .padding(horizontal = 10.dp, vertical = 7.dp),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    "${entry.domain} (${entry.qtype})",
                                    color = palette.textPrimary,
                                    fontSize = 12.sp,
                                    fontFamily = FontFamily.Monospace,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                                )
                                Text(
                                    "${entry.timeText} · ${entry.resolverLabel} → ${entry.answerSummary}",
                                    color = palette.textSecondary,
                                    fontSize = 11.sp,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                                )
                            }
                            Spacer(Modifier.width(8.dp))
                            Text(
                                "${entry.latencyMs}ms",
                                color = tagColor,
                                fontSize = 11.sp,
                                fontFamily = FontFamily.Monospace,
                                fontWeight = FontWeight.SemiBold
                            )
                        }
                    }
                }
                Spacer(Modifier.height(14.dp))
            }
        }
    }

    // Per-Service DNS Dialog
    overrideService?.let { svc ->
        val existing = settings.serviceOverrides.firstOrNull { it.serviceId == svc }
        var mode by remember(svc) { mutableStateOf(existing?.mode ?: ServiceDnsMode.BRIDGE) }
        var ipText by remember(svc) { mutableStateOf(existing?.customServers?.joinToString(", ") ?: "") }
        AlertDialog(
            onDismissRequest = { overrideService = null },
            containerColor = palette.surface1,
            title = { Text("${svc.id.replaceFirstChar { it.uppercase() }} — ${strings.perServiceOverride}", color = palette.textPrimary) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        listOf(
                            ServiceDnsMode.BRIDGE to strings.modeBridge,
                            ServiceDnsMode.CUSTOM to strings.modeCustom,
                            ServiceDnsMode.SYSTEM to strings.modeSystem
                        ).forEach { (m, label) ->
                            FilterChip(
                                selected = mode == m,
                                onClick = { mode = m },
                                label = { Text(label, fontSize = 12.sp) }
                            )
                        }
                    }
                    if (mode == ServiceDnsMode.CUSTOM) {
                        OutlinedTextField(
                            value = ipText,
                            onValueChange = { ipText = it },
                            label = { Text("DNS IPv4 (e.g. 1.1.1.1)") },
                            singleLine = true,
                            modifier = Modifier.fillMaxWidth()
                        )
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    val servers = ipText.split(',', ' ').map { it.trim() }.filter { it.isNotEmpty() }
                    onSetServiceOverride(ServiceDnsOverride(svc, mode, servers))
                    overrideService = null
                }) {
                    Text("OK", color = palette.accent)
                }
            },
            dismissButton = {
                TextButton(onClick = { overrideService = null }) {
                    Text("Cancel", color = palette.textSecondary)
                }
            }
        )
    }
}

@Composable
private fun StatTile(label: String, value: String, color: Color, modifier: Modifier = Modifier) {
    val palette = LocalAiDnsPalette.current
    Surface(
        shape = RoundedCornerShape(10.dp),
        color = palette.surface2,
        border = BorderStroke(1.dp, palette.borderSubtle),
        modifier = modifier
    ) {
        Column(modifier = Modifier.padding(horizontal = 10.dp, vertical = 8.dp)) {
            Text(label, color = palette.textMuted, fontSize = 11.sp, maxLines = 1)
            Text(
                value,
                color = color,
                fontWeight = FontWeight.Bold,
                fontSize = 15.sp,
                fontFamily = FontFamily.Monospace
            )
        }
    }
}

@Composable
private fun ServiceToggleRow(
    title: String,
    subtitle: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit
) {
    val palette = LocalAiDnsPalette.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable { onCheckedChange(!checked) },
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column(modifier = Modifier.weight(1f).padding(end = 12.dp)) {
            Text(title, color = palette.textPrimary, fontWeight = FontWeight.Medium, fontSize = 14.sp)
            Text(subtitle, color = palette.textMuted, fontSize = 11.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Switch(
            checked = checked,
            onCheckedChange = onCheckedChange,
            colors = SwitchDefaults.colors(
                checkedThumbColor = Color.White,
                checkedTrackColor = palette.accent,
                uncheckedTrackColor = palette.surface2
            )
        )
    }
}

@Composable
private fun ProfileQuickRow(
    title: String,
    subtitle: String,
    badge: String,
    selected: Boolean,
    onClick: () -> Unit
) {
    val palette = LocalAiDnsPalette.current
    Surface(
        shape = RoundedCornerShape(10.dp),
        color = if (selected) palette.accentSoft else palette.surface2,
        border = BorderStroke(1.dp, if (selected) palette.accent else palette.borderSubtle),
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
    ) {
        Row(
            modifier = Modifier.padding(12.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text(title, color = palette.textPrimary, fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                Text(subtitle, color = palette.textSecondary, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
            }
            Surface(
                shape = RoundedCornerShape(6.dp),
                color = palette.surface1
            ) {
                Text(
                    badge,
                    color = if (selected) palette.accent else palette.textMuted,
                    fontSize = 10.sp,
                    fontFamily = FontFamily.Monospace,
                    modifier = Modifier.padding(horizontal = 7.dp, vertical = 3.dp)
                )
            }
        }
    }
}
