package com.aidns.android.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.ExpandLess
import androidx.compose.material.icons.rounded.ExpandMore
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Speed
import androidx.compose.material.icons.rounded.Stop
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aidns.android.core.AppLang
import com.aidns.android.core.AppSettings
import com.aidns.android.core.CatalogRepository
import com.aidns.android.core.ProfileCatalog
import com.aidns.android.core.ProfileSpec
import com.aidns.android.net.LiveCatalogSnapshot
import com.aidns.android.net.ProfileBenchResult
import com.aidns.android.ui.BenchmarkUiState
import com.aidns.android.ui.UiStrings
import com.aidns.android.ui.theme.LocalAiDnsPalette
import kotlin.math.roundToInt

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BenchmarkScreen(
    settings: AppSettings,
    catalog: ProfileCatalog,
    benchState: BenchmarkUiState,
    liveCatalog: LiveCatalogSnapshot?,
    strings: UiStrings,
    onRunBenchmark: () -> Unit,
    onStopBenchmark: () -> Unit,
    onSelectProfile: (String) -> Unit,
    onSaveCustomProfile: (name: String, template: String, serversCsv: String) -> Unit
) {
    val palette = LocalAiDnsPalette.current
    var showReserve by remember { mutableStateOf(false) }
    var inspectProfile by remember { mutableStateOf<ProfileSpec?>(null) }
    var showCustomDialog by remember { mutableStateOf(false) }

    val mainProfiles = remember(catalog, benchState.lastSummary) {
        val rankedIds = benchState.lastSummary?.results?.mapIndexed { idx, r -> r.id to idx }?.toMap()
        catalog.profiles.filter { !it.reserve }.sortedBy { rankedIds?.get(it.id) ?: Int.MAX_VALUE }
    }
    val reserveProfiles = remember(catalog, benchState.lastSummary) {
        val rankedIds = benchState.lastSummary?.results?.mapIndexed { idx, r -> r.id to idx }?.toMap()
        catalog.profiles.filter { it.reserve }.sortedBy { rankedIds?.get(it.id) ?: Int.MAX_VALUE }
    }
    val winnerId = benchState.lastSummary?.winnerId

    LazyColumn(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 16.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        item { Spacer(Modifier.height(6.dp)) }

        // Action Header Card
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
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        Button(
                            onClick = if (benchState.running) onStopBenchmark else onRunBenchmark,
                            colors = ButtonDefaults.buttonColors(
                                containerColor = if (benchState.running) palette.surface2 else palette.accent,
                                contentColor = Color.White
                            ),
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier
                                .weight(1f)
                                .height(44.dp)
                        ) {
                            Icon(
                                if (benchState.running) Icons.Rounded.Stop else Icons.Rounded.PlayArrow,
                                null,
                                modifier = Modifier.size(18.dp)
                            )
                            Spacer(Modifier.width(6.dp))
                            Text(
                                if (benchState.running) strings.stopBench else strings.runBench,
                                fontWeight = FontWeight.SemiBold
                            )
                        }

                        if (winnerId != null && !benchState.running) {
                            OutlinedButton(
                                onClick = { onSelectProfile(winnerId) },
                                border = BorderStroke(1.dp, palette.good),
                                shape = RoundedCornerShape(10.dp),
                                modifier = Modifier.height(44.dp)
                            ) {
                                Icon(Icons.Rounded.Speed, null, tint = palette.good, modifier = Modifier.size(16.dp))
                                Spacer(Modifier.width(6.dp))
                                Text(strings.useBest, color = palette.good, fontSize = 12.sp)
                            }
                        }

                        OutlinedButton(
                            onClick = { showCustomDialog = true },
                            border = BorderStroke(1.dp, palette.borderSubtle),
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier.height(44.dp)
                        ) {
                            Icon(Icons.Rounded.Add, null, tint = palette.textPrimary, modifier = Modifier.size(18.dp))
                        }
                    }

                    if (benchState.running && benchState.total > 0) {
                        val progress = benchState.done.toFloat() / benchState.total.toFloat()
                        LinearProgressIndicator(
                            progress = { progress },
                            color = palette.accent,
                            trackColor = palette.surface2,
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(5.dp)
                        )
                        Text(
                            "${benchState.done} / ${benchState.total}",
                            color = palette.textSecondary,
                            fontSize = 11.sp,
                            fontFamily = FontFamily.Monospace
                        )
                    }
                }
            }
        }

        // Custom DoH profile if configured
        settings.customProfile.toProfileSpec()?.let { customSpec ->
            item {
                ProfileBenchCard(
                    profile = customSpec,
                    result = benchState.liveResults[customSpec.id],
                    liveEntry = null,
                    isSelected = settings.selectedProfileId == CatalogRepository.CUSTOM_PROFILE_ID,
                    isWinner = winnerId == customSpec.id,
                    strings = strings,
                    onSelect = { onSelectProfile(CatalogRepository.CUSTOM_PROFILE_ID) },
                    onInspect = { inspectProfile = customSpec }
                )
            }
        }

        // Main Pool
        item {
            Text(
                "${strings.mainPool} (${mainProfiles.size})",
                color = palette.textSecondary,
                fontWeight = FontWeight.SemiBold,
                fontSize = 12.sp,
                modifier = Modifier.padding(top = 4.dp)
            )
        }

        items(mainProfiles, key = { it.id }) { profile ->
            val liveEntry = liveCatalog?.entries?.firstOrNull {
                it.matchingProfileId.equals(profile.id, ignoreCase = true)
            }
            ProfileBenchCard(
                profile = profile,
                result = benchState.liveResults[profile.id],
                liveEntry = liveEntry,
                isSelected = settings.selectedProfileId.equals(profile.id, ignoreCase = true),
                isWinner = winnerId == profile.id,
                strings = strings,
                onSelect = { onSelectProfile(profile.id) },
                onInspect = { inspectProfile = profile }
            )
        }

        // Reserve Pool Toggle
        item {
            Surface(
                shape = RoundedCornerShape(10.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier
                    .fillMaxWidth()
                    .clickable { showReserve = !showReserve }
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 14.dp, vertical = 10.dp),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        "${strings.reservePool} (${reserveProfiles.size})",
                        color = palette.textSecondary,
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 13.sp
                    )
                    Icon(
                        if (showReserve) Icons.Rounded.ExpandLess else Icons.Rounded.ExpandMore,
                        null,
                        tint = palette.textSecondary
                    )
                }
            }
        }

        if (showReserve) {
            items(reserveProfiles, key = { it.id }) { profile ->
                val liveEntry = liveCatalog?.entries?.firstOrNull {
                    it.matchingProfileId.equals(profile.id, ignoreCase = true)
                }
                ProfileBenchCard(
                    profile = profile,
                    result = benchState.liveResults[profile.id],
                    liveEntry = liveEntry,
                    isSelected = settings.selectedProfileId.equals(profile.id, ignoreCase = true),
                    isWinner = winnerId == profile.id,
                    strings = strings,
                    onSelect = { onSelectProfile(profile.id) },
                    onInspect = { inspectProfile = profile }
                )
            }
        }

        item { Spacer(Modifier.height(16.dp)) }
    }

    // Profile Inspection Sheet
    inspectProfile?.let { p ->
        val res = benchState.liveResults[p.id]
        val english = settings.language == AppLang.EN
        ModalBottomSheet(
            onDismissRequest = { inspectProfile = null },
            containerColor = palette.surface1
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 18.dp, vertical = 10.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Text(p.id, color = palette.textPrimary, fontWeight = FontWeight.Bold, fontSize = 17.sp)
                Text(p.template, color = palette.info, fontSize = 12.sp, fontFamily = FontFamily.Monospace)
                Text("Pins: ${p.servers.joinToString(", ")}", color = palette.textSecondary, fontSize = 12.sp)
                if (p.note.isNotBlank()) {
                    Text(p.note, color = palette.textSecondary, fontSize = 12.sp, lineHeight = 17.sp)
                }
                p.evidence?.let { ev ->
                    Text(ev.summary(english), color = palette.textMuted, fontSize = 11.sp, lineHeight = 16.sp)
                }
                if (res != null && res.domains.isNotEmpty()) {
                    Text("Domains", color = palette.textPrimary, fontWeight = FontWeight.SemiBold, fontSize = 13.sp)
                    for (d in res.domains) {
                        val ok = d.resolved && d.tlsOk
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween
                        ) {
                            Text(d.host, color = palette.textSecondary, fontSize = 12.sp, fontFamily = FontFamily.Monospace)
                            Text(
                                if (ok) "OK (${d.reachable}/${d.answers})" else d.error.ifBlank { "FAIL" },
                                color = if (ok) palette.good else palette.danger,
                                fontSize = 12.sp,
                                fontFamily = FontFamily.Monospace
                            )
                        }
                    }
                }
                Spacer(Modifier.height(16.dp))
            }
        }
    }

    // Custom DoH Profile Dialog
    if (showCustomDialog) {
        var name by remember { mutableStateOf(settings.customProfile.name) }
        var template by remember { mutableStateOf(settings.customProfile.template.ifBlank { "https://" }) }
        var servers by remember { mutableStateOf(settings.customProfile.servers.joinToString(", ")) }
        AlertDialog(
            onDismissRequest = { showCustomDialog = false },
            containerColor = palette.surface1,
            title = { Text(strings.customDoh, color = palette.textPrimary) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(value = name, onValueChange = { name = it }, label = { Text("Name") }, singleLine = true)
                    OutlinedTextField(value = template, onValueChange = { template = it }, label = { Text("https://host/dns-query") }, singleLine = true)
                    OutlinedTextField(value = servers, onValueChange = { servers = it }, label = { Text("Pinned IPv4s (comma separated)") }, singleLine = true)
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    onSaveCustomProfile(name, template, servers)
                    showCustomDialog = false
                }) { Text("Save", color = palette.accent) }
            },
            dismissButton = {
                TextButton(onClick = { showCustomDialog = false }) { Text("Cancel", color = palette.textSecondary) }
            }
        )
    }
}

@Composable
private fun ProfileBenchCard(
    profile: ProfileSpec,
    result: ProfileBenchResult?,
    liveEntry: com.aidns.android.net.LiveCatalogEntry?,
    isSelected: Boolean,
    isWinner: Boolean,
    strings: UiStrings,
    onSelect: () -> Unit,
    onInspect: () -> Unit
) {
    val palette = LocalAiDnsPalette.current
    val verdictColor = when (result?.verdict) {
        "Good" -> palette.good
        "Slow", "Flaky", "Partial" -> palette.warn
        "Dead", "Incompatible" -> palette.danger
        else -> palette.textMuted
    }

    Surface(
        shape = RoundedCornerShape(12.dp),
        color = palette.surface1,
        border = BorderStroke(
            1.dp,
            when {
                isSelected -> palette.accent
                isWinner -> palette.good.copy(alpha = 0.6f)
                else -> palette.borderSubtle
            }
        ),
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onInspect)
    ) {
        Column(
            modifier = Modifier.padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        if (profile.custom) profile.note.ifBlank { profile.host } else profile.id,
                        color = palette.textPrimary,
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 14.sp,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                    Text(
                        profile.servers.joinToString(", "),
                        color = palette.textMuted,
                        fontSize = 11.sp,
                        fontFamily = FontFamily.Monospace,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }

                Spacer(Modifier.width(8.dp))

                OutlinedButton(
                    onClick = onSelect,
                    border = BorderStroke(1.dp, if (isSelected) palette.accent else palette.borderStrong),
                    colors = ButtonDefaults.outlinedButtonColors(
                        containerColor = if (isSelected) palette.accentSoft else Color.Transparent,
                        contentColor = if (isSelected) palette.accent else palette.textPrimary
                    ),
                    shape = RoundedCornerShape(8.dp),
                    modifier = Modifier.height(32.dp)
                ) {
                    Text(if (isSelected) strings.usingProfile else strings.useProfile, fontSize = 11.sp)
                }
            }

            // Badges + Metrics
            Row(
                horizontalArrangement = Arrangement.spacedBy(6.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                if (isWinner) {
                    SmallPill("BEST", palette.good, palette.goodSoft)
                }
                if (profile.experimental) {
                    SmallPill("EXP", palette.warn, palette.warnSoft)
                }
                if (liveEntry != null && liveEntry.reach.isNotBlank()) {
                    val liveColor = if (liveEntry.reach == "reachable") palette.info else palette.textMuted
                    SmallPill("Live: ${liveEntry.reach}", liveColor, palette.surface2)
                }
                if (result != null) {
                    SmallPill(result.verdict, verdictColor, verdictColor.copy(alpha = 0.14f))
                    if (result.medianMs >= 0) {
                        Text(
                            "${result.medianMs}ms · p95 ${result.p95Ms}ms · ${(result.availability * 100).roundToInt()}%",
                            color = palette.textSecondary,
                            fontSize = 11.sp,
                            fontFamily = FontFamily.Monospace
                        )
                    } else if (result.detail.isNotBlank()) {
                        Text(
                            result.detail,
                            color = palette.textMuted,
                            fontSize = 11.sp,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun SmallPill(text: String, fg: Color, bg: Color) {
    Surface(shape = RoundedCornerShape(5.dp), color = bg) {
        Text(
            text,
            color = fg,
            fontSize = 10.sp,
            fontWeight = FontWeight.SemiBold,
            modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
        )
    }
}
