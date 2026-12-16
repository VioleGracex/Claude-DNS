package com.aidns.android.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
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
import androidx.compose.material.icons.rounded.Apps
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.ModalBottomSheet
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
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.graphics.drawable.toBitmap
import com.aidns.android.BuildConfig
import com.aidns.android.core.AiThemeId
import com.aidns.android.core.AppLang
import com.aidns.android.core.AppSettings
import com.aidns.android.core.DomainRuleEngine
import com.aidns.android.core.FallbackDnsPreset
import com.aidns.android.core.ProfileCatalog
import com.aidns.android.ui.InstalledAppInfo
import com.aidns.android.ui.UiStrings
import com.aidns.android.ui.theme.LocalAiDnsPalette
import com.aidns.android.ui.theme.paletteFor

@OptIn(ExperimentalLayoutApi::class, ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(
    settings: AppSettings,
    catalog: ProfileCatalog,
    installedApps: List<InstalledAppInfo>,
    strings: UiStrings,
    onOpenAppPicker: () -> Unit,
    onTogglePackage: (String) -> Unit,
    onSetDirectDomains: (Set<String>) -> Unit,
    onSetCustomRoutedDomains: (Set<String>) -> Unit,
    onSetFallbackDns: (FallbackDnsPreset, String?) -> Unit,
    onSetTheme: (AiThemeId) -> Unit,
    onSetLanguage: (AppLang) -> Unit,
    onSetAutoStart: (Boolean) -> Unit
) {
    val palette = LocalAiDnsPalette.current
    var showAppBypassSheet by remember { mutableStateOf(false) }
    var showDirectDomainsDialog by remember { mutableStateOf(false) }
    var showCustomDomainsDialog by remember { mutableStateOf(false) }
    var showCustomFallbackDialog by remember { mutableStateOf(false) }

    LazyColumn(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        item { Spacer(Modifier.height(6.dp)) }

        // Per-App Bypass
        item {
            Surface(
                shape = RoundedCornerShape(14.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier
                    .fillMaxWidth()
                    .clickable {
                        onOpenAppPicker()
                        showAppBypassSheet = true
                    }
            ) {
                Row(
                    modifier = Modifier.padding(14.dp),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.weight(1f)) {
                        Icon(Icons.Rounded.Apps, null, tint = palette.accent)
                        Spacer(Modifier.width(12.dp))
                        Column {
                            Text(
                                "${strings.appBypassTitle} (${settings.disallowedPackages.size})",
                                color = palette.textPrimary,
                                fontWeight = FontWeight.SemiBold,
                                fontSize = 14.sp
                            )
                            Text(strings.appBypassSub, color = palette.textMuted, fontSize = 11.sp)
                        }
                    }
                    Icon(Icons.Rounded.ChevronRight, null, tint = palette.textSecondary)
                }
            }
        }

        // Direct Domains & Extra Routed Domains
        item {
            Surface(
                shape = RoundedCornerShape(14.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable { showDirectDomainsDialog = true },
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                "${strings.directDomainsTitle} (${settings.directDomains.size})",
                                color = palette.textPrimary,
                                fontWeight = FontWeight.SemiBold,
                                fontSize = 14.sp
                            )
                            Text(
                                settings.directDomains.take(3).joinToString(", ").ifBlank { "github.com, steampowered.com" },
                                color = palette.textMuted,
                                fontSize = 11.sp,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                        }
                        Icon(Icons.Rounded.ChevronRight, null, tint = palette.textSecondary)
                    }

                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable { showCustomDomainsDialog = true },
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                "${strings.customDomainsTitle} (${settings.customRoutedDomains.size})",
                                color = palette.textPrimary,
                                fontWeight = FontWeight.SemiBold,
                                fontSize = 14.sp
                            )
                            Text(
                                settings.customRoutedDomains.take(3).joinToString(", ").ifBlank { ".example.com" },
                                color = palette.textMuted,
                                fontSize = 11.sp,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                        }
                        Icon(Icons.Rounded.ChevronRight, null, tint = palette.textSecondary)
                    }
                }
            }
        }

        // Fallback DNS
        item {
            Surface(
                shape = RoundedCornerShape(14.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(strings.fallbackDnsTitle, color = palette.textPrimary, fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        for (preset in FallbackDnsPreset.entries) {
                            FilterChip(
                                selected = settings.fallbackDnsPreset == preset,
                                onClick = {
                                    if (preset == FallbackDnsPreset.CUSTOM) {
                                        showCustomFallbackDialog = true
                                    } else {
                                        onSetFallbackDns(preset, null)
                                    }
                                },
                                label = { Text(preset.id.replaceFirstChar { it.uppercase() }, fontSize = 12.sp) },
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

        // Themes & Language
        item {
            Surface(
                shape = RoundedCornerShape(14.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text(strings.themeTitle, color = palette.textPrimary, fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                        for (t in AiThemeId.entries) {
                            val p = paletteFor(t)
                            val selected = settings.themeId == t
                            Surface(
                                shape = RoundedCornerShape(10.dp),
                                color = p.surface2,
                                border = BorderStroke(1.5.dp, if (selected) p.accent else palette.borderSubtle),
                                modifier = Modifier
                                    .weight(1f)
                                    .clickable { onSetTheme(t) }
                            ) {
                                Column(
                                    modifier = Modifier.padding(vertical = 10.dp),
                                    horizontalAlignment = Alignment.CenterHorizontally,
                                    verticalArrangement = Arrangement.spacedBy(6.dp)
                                ) {
                                    Box(
                                        modifier = Modifier
                                            .size(16.dp)
                                            .clip(CircleShape)
                                            .background(p.accent)
                                    )
                                    Text(
                                        t.key.replaceFirstChar { it.uppercase() },
                                        color = p.textPrimary,
                                        fontSize = 11.sp,
                                        fontWeight = FontWeight.Medium
                                    )
                                }
                            }
                        }
                    }

                    Text(strings.langTitle, color = palette.textPrimary, fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        for (l in AppLang.entries) {
                            FilterChip(
                                selected = settings.language == l,
                                onClick = { onSetLanguage(l) },
                                label = { Text(if (l == AppLang.EN) "English" else "Русский") },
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

        // Autostart
        item {
            Surface(
                shape = RoundedCornerShape(14.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier.fillMaxWidth()
            ) {
                Row(
                    modifier = Modifier.padding(14.dp),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(modifier = Modifier.weight(1f).padding(end = 12.dp)) {
                        Text(strings.autostartTitle, color = palette.textPrimary, fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                        Text(strings.autostartSub, color = palette.textMuted, fontSize = 11.sp)
                    }
                    Switch(
                        checked = settings.autoStartOnBoot,
                        onCheckedChange = onSetAutoStart,
                        colors = SwitchDefaults.colors(
                            checkedThumbColor = Color.White,
                            checkedTrackColor = palette.accent
                        )
                    )
                }
            }
        }

        // About
        item {
            Surface(
                shape = RoundedCornerShape(14.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(strings.aboutTitle, color = palette.textPrimary, fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                    Text(
                        "AI DNS Android v${BuildConfig.VERSION_NAME}",
                        color = palette.textSecondary,
                        fontSize = 12.sp,
                        fontFamily = FontFamily.Monospace
                    )
                    Text(
                        "Catalog ${catalog.version} · ${catalog.profiles.size} DoH profiles",
                        color = palette.textMuted,
                        fontSize = 11.sp
                    )
                }
            }
        }

        item { Spacer(Modifier.height(16.dp)) }
    }

    // Per-App Bypass Picker Sheet
    if (showAppBypassSheet) {
        var search by remember { mutableStateOf("") }
        val filtered = remember(installedApps, search) {
            val q = search.trim().lowercase()
            if (q.isEmpty()) installedApps
            else installedApps.filter { it.label.lowercase().contains(q) || it.packageName.lowercase().contains(q) }
        }
        ModalBottomSheet(
            onDismissRequest = { showAppBypassSheet = false },
            containerColor = palette.surface1
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp, vertical = 8.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Text(strings.appBypassTitle, color = palette.textPrimary, fontWeight = FontWeight.Bold, fontSize = 16.sp)
                OutlinedTextField(
                    value = search,
                    onValueChange = { search = it },
                    placeholder = { Text("Search apps…") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                LazyColumn(modifier = Modifier.height(380.dp)) {
                    items(filtered, key = { it.packageName }) { app ->
                        val excluded = app.packageName in settings.disallowedPackages
                        val bmp = remember(app.packageName) {
                            runCatching { app.icon?.toBitmap(64, 64)?.asImageBitmap() }.getOrNull()
                        }
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable { onTogglePackage(app.packageName) }
                                .padding(vertical = 8.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            if (bmp != null) {
                                Image(bmp, contentDescription = null, modifier = Modifier.size(32.dp))
                                Spacer(Modifier.width(10.dp))
                            }
                            Column(modifier = Modifier.weight(1f)) {
                                Text(app.label, color = palette.textPrimary, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Text(app.packageName, color = palette.textMuted, fontSize = 11.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            }
                            Checkbox(checked = excluded, onCheckedChange = { onTogglePackage(app.packageName) })
                        }
                    }
                }
                Spacer(Modifier.height(14.dp))
            }
        }
    }

    if (showDirectDomainsDialog) {
        DomainListEditorDialog(
            title = strings.directDomainsTitle,
            initial = settings.directDomains,
            onDismiss = { showDirectDomainsDialog = false },
            onSave = {
                onSetDirectDomains(it)
                showDirectDomainsDialog = false
            }
        )
    }

    if (showCustomDomainsDialog) {
        DomainListEditorDialog(
            title = strings.customDomainsTitle,
            initial = settings.customRoutedDomains,
            onDismiss = { showCustomDomainsDialog = false },
            onSave = {
                onSetCustomRoutedDomains(it)
                showCustomDomainsDialog = false
            }
        )
    }

    if (showCustomFallbackDialog) {
        var csv by remember { mutableStateOf(settings.customFallbackDns) }
        AlertDialog(
            onDismissRequest = { showCustomFallbackDialog = false },
            containerColor = palette.surface1,
            title = { Text(strings.fallbackDnsTitle, color = palette.textPrimary) },
            text = {
                OutlinedTextField(
                    value = csv,
                    onValueChange = { csv = it },
                    label = { Text("IPv4 (e.g. 1.1.1.1, 8.8.8.8)") },
                    singleLine = true
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    onSetFallbackDns(FallbackDnsPreset.CUSTOM, csv)
                    showCustomFallbackDialog = false
                }) { Text("Save", color = palette.accent) }
            },
            dismissButton = {
                TextButton(onClick = { showCustomFallbackDialog = false }) { Text("Cancel", color = palette.textSecondary) }
            }
        )
    }
}

@Composable
private fun DomainListEditorDialog(
    title: String,
    initial: Set<String>,
    onDismiss: () -> Unit,
    onSave: (Set<String>) -> Unit
) {
    val palette = LocalAiDnsPalette.current
    var text by remember { mutableStateOf(initial.sorted().joinToString("\n")) }
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = palette.surface1,
        title = { Text(title, color = palette.textPrimary) },
        text = {
            OutlinedTextField(
                value = text,
                onValueChange = { text = it },
                label = { Text("One domain per line") },
                minLines = 4,
                maxLines = 8,
                modifier = Modifier.fillMaxWidth()
            )
        },
        confirmButton = {
            TextButton(onClick = {
                val parsed = text.lines()
                    .flatMap { it.split(',', ' ') }
                    .mapNotNull { DomainRuleEngine.normalizeDomainInput(it) }
                    .toSet()
                onSave(parsed)
            }) { Text("Save", color = palette.accent) }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("Cancel", color = palette.textSecondary) }
        }
    )
}
