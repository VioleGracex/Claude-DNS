package com.aidns.android

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.MedicalServices
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material.icons.rounded.Shield
import androidx.compose.material.icons.rounded.Speed
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.core.content.ContextCompat
import com.aidns.android.ui.AiDnsViewModel
import com.aidns.android.ui.screens.BenchmarkScreen
import com.aidns.android.ui.screens.DoctorScreen
import com.aidns.android.ui.screens.HomeScreen
import com.aidns.android.ui.screens.SettingsScreen
import com.aidns.android.ui.stringsFor
import com.aidns.android.ui.theme.AiDnsTheme
import com.aidns.android.ui.theme.LocalAiDnsPalette
import com.aidns.android.vpn.AiDnsVpnService
import com.aidns.android.vpn.BridgeConnectionState

class MainActivity : ComponentActivity() {
    companion object {
        const val EXTRA_REQUEST_CONNECT = "request_connect"
    }

    private val viewModel: AiDnsViewModel by viewModels()

    private val vpnConsentLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) { result ->
        if (result.resultCode == RESULT_OK) {
            AiDnsVpnService.start(this)
        }
    }

    private val notificationPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { _ -> }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        requestNotificationPermissionIfNeeded()

        if (intent?.getBooleanExtra(EXTRA_REQUEST_CONNECT, false) == true) {
            requestConnect()
        }

        setContent {
            val settings by viewModel.settings.collectAsState()
            AiDnsTheme(themeId = settings.themeId) {
                AiDnsRoot(
                    viewModel = viewModel,
                    onToggleConnect = {
                        val current = viewModel.bridgeStatus.value.state
                        if (current == BridgeConnectionState.CONNECTED || current == BridgeConnectionState.CONNECTING) {
                            AiDnsVpnService.stop(this)
                        } else {
                            requestConnect()
                        }
                    },
                    onOpenNetworkSettings = {
                        runCatching { startActivity(Intent(Settings.ACTION_WIRELESS_SETTINGS)) }
                    }
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.getBooleanExtra(EXTRA_REQUEST_CONNECT, false)) {
            requestConnect()
        }
    }

    private fun requestConnect() {
        val prepareIntent = VpnService.prepare(this)
        if (prepareIntent != null) {
            vpnConsentLauncher.launch(prepareIntent)
        } else {
            AiDnsVpnService.start(this)
        }
    }

    private fun requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED
            ) {
                notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun AiDnsRoot(
    viewModel: AiDnsViewModel,
    onToggleConnect: () -> Unit,
    onOpenNetworkSettings: () -> Unit
) {
    val palette = LocalAiDnsPalette.current
    val settings by viewModel.settings.collectAsState()
    val bridgeStatus by viewModel.bridgeStatus.collectAsState()
    val networkInfo by viewModel.networkInfo.collectAsState()
    val logs by viewModel.queryLogs.collectAsState()
    val benchState by viewModel.benchState.collectAsState()
    val doctorState by viewModel.doctorState.collectAsState()
    val liveCatalog by viewModel.liveCatalog.collectAsState()
    val installedApps by viewModel.installedApps.collectAsState()

    val strings = stringsFor(settings.language)
    var tab by rememberSaveable { mutableIntStateOf(0) }

    Scaffold(
        containerColor = palette.shellBg,
        topBar = {
            TopAppBar(
                title = {
                    Text(
                        "AI DNS",
                        color = palette.textPrimary,
                        fontWeight = FontWeight.Bold
                    )
                },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = palette.shellBg)
            )
        },
        bottomBar = {
            NavigationBar(containerColor = palette.surface1) {
                val navColors = NavigationBarItemDefaults.colors(
                    selectedIconColor = palette.accent,
                    selectedTextColor = palette.textPrimary,
                    indicatorColor = palette.accentSoft,
                    unselectedIconColor = palette.textMuted,
                    unselectedTextColor = palette.textMuted
                )
                NavigationBarItem(
                    selected = tab == 0,
                    onClick = { tab = 0 },
                    icon = { Icon(Icons.Rounded.Shield, null) },
                    label = { Text(strings.navBridge) },
                    colors = navColors
                )
                NavigationBarItem(
                    selected = tab == 1,
                    onClick = { tab = 1 },
                    icon = { Icon(Icons.Rounded.Speed, null) },
                    label = { Text(strings.navBench) },
                    colors = navColors
                )
                NavigationBarItem(
                    selected = tab == 2,
                    onClick = { tab = 2 },
                    icon = { Icon(Icons.Rounded.MedicalServices, null) },
                    label = { Text(strings.navDoctor) },
                    colors = navColors
                )
                NavigationBarItem(
                    selected = tab == 3,
                    onClick = { tab = 3 },
                    icon = { Icon(Icons.Rounded.Settings, null) },
                    label = { Text(strings.navSettings) },
                    colors = navColors
                )
            }
        }
    ) { innerPadding ->
        Box(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
        ) {
            when (tab) {
                0 -> HomeScreen(
                    settings = settings,
                    catalog = viewModel.catalog,
                    bridgeStatus = bridgeStatus,
                    networkInfo = networkInfo,
                    logs = logs,
                    strings = strings,
                    onToggleConnect = onToggleConnect,
                    onOpenNetworkSettings = onOpenNetworkSettings,
                    onSelectProfile = viewModel::selectProfile,
                    onToggleTargets = viewModel::updateTargets,
                    onSetServiceOverride = viewModel::setServiceOverride,
                    onClearLogs = viewModel::clearLogs
                )
                1 -> BenchmarkScreen(
                    settings = settings,
                    catalog = viewModel.catalog,
                    benchState = benchState,
                    liveCatalog = liveCatalog,
                    strings = strings,
                    onRunBenchmark = viewModel::runBenchmark,
                    onStopBenchmark = viewModel::stopBenchmark,
                    onSelectProfile = viewModel::selectProfile,
                    onSaveCustomProfile = viewModel::saveCustomProfile
                )
                2 -> DoctorScreen(
                    doctorState = doctorState,
                    strings = strings,
                    onQueryChange = viewModel::setDoctorQuery,
                    onRunDoctor = viewModel::runDoctor
                )
                3 -> SettingsScreen(
                    settings = settings,
                    catalog = viewModel.catalog,
                    installedApps = installedApps,
                    strings = strings,
                    onOpenAppPicker = viewModel::loadInstalledAppsIfNeeded,
                    onTogglePackage = viewModel::toggleDisallowedPackage,
                    onSetDirectDomains = viewModel::setDirectDomains,
                    onSetCustomRoutedDomains = viewModel::setCustomRoutedDomains,
                    onSetFallbackDns = viewModel::setFallbackDns,
                    onSetTheme = viewModel::setTheme,
                    onSetLanguage = viewModel::setLanguage,
                    onSetAutoStart = viewModel::setAutoStartOnBoot
                )
            }
        }
    }
}
