package com.aidns.android

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.rounded.Dns
import androidx.compose.material.icons.rounded.Home
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LifecycleResumeEffect
import com.aidns.android.ui.AiDnsViewModel
import com.aidns.android.ui.screens.AppsScreen
import com.aidns.android.ui.screens.DoctorScreen
import com.aidns.android.ui.screens.HomeScreen
import com.aidns.android.ui.screens.HomeService
import com.aidns.android.ui.screens.LogScreen
import com.aidns.android.ui.screens.ServersScreen
import com.aidns.android.ui.screens.SettingsScreen
import com.aidns.android.ui.theme.AiDnsTheme
import com.aidns.android.ui.theme.LocalAiDnsPalette
import com.aidns.android.ui.trFor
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
            permissionDenied = false
            AiDnsVpnService.start(this)
        } else {
            permissionDenied = true
        }
    }

    private var permissionDenied by mutableStateOf(false)

    private val notificationPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { _ -> }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Every theme is dark, so the clock and icons above must be light whatever the phone uses.
        val dark = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT)
        enableEdgeToEdge(dark, dark)
        requestNotificationPermissionIfNeeded()

        if (intent?.getBooleanExtra(EXTRA_REQUEST_CONNECT, false) == true) {
            requestConnect()
        }

        setContent {
            val settings by viewModel.settings.collectAsState()
            AiDnsTheme(themeId = settings.themeId) {
                AiDnsRoot(
                    viewModel = viewModel,
                    permissionDenied = permissionDenied,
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

private enum class Page { HOME, SERVERS, SETTINGS, SITE_CHECK, APPS, LOG }

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun AiDnsRoot(
    viewModel: AiDnsViewModel,
    permissionDenied: Boolean,
    onToggleConnect: () -> Unit,
    onOpenNetworkSettings: () -> Unit
) {
    val palette = LocalAiDnsPalette.current
    val settings by viewModel.settings.collectAsState()
    val status by viewModel.bridgeStatus.collectAsState()
    val network by viewModel.networkInfo.collectAsState()
    val check by viewModel.serverCheck.collectAsState()
    val bench by viewModel.benchState.collectAsState()

    val tr = trFor(settings.language)
    var page by rememberSaveable { mutableStateOf(Page.HOME) }
    val parent = when (page) {
        Page.APPS, Page.LOG -> Page.SETTINGS
        Page.SITE_CHECK -> Page.HOME
        else -> null
    }
    BackHandler(enabled = page != Page.HOME) { page = parent ?: Page.HOME }

    // The state can be old when the app comes back to the screen.
    LifecycleResumeEffect(Unit) {
        viewModel.recheckIfBad()
        onPauseOrDispose { }
    }

    Scaffold(
        containerColor = palette.shellBg,
        topBar = {
            TopAppBar(
                title = {
                    Text(
                        when (page) {
                            Page.HOME -> "AI DNS"
                            Page.SERVERS -> tr("Servers", "Серверы")
                            Page.SETTINGS -> tr("Settings", "Настройки")
                            Page.SITE_CHECK -> tr("Check a site", "Проверка сайта")
                            Page.APPS -> tr("Apps without AI DNS", "Приложения без AI DNS")
                            Page.LOG -> tr("Request log", "Журнал запросов")
                        },
                        color = palette.textPrimary,
                        fontWeight = FontWeight.Bold
                    )
                },
                navigationIcon = {
                    if (parent != null) IconButton(onClick = { page = parent }) {
                        Icon(Icons.AutoMirrored.Rounded.ArrowBack, tr("Back", "Назад"), tint = palette.textPrimary)
                    }
                },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = palette.shellBg)
            )
        },
        bottomBar = {
            NavigationBar(containerColor = palette.surface1) {
                val tabs = listOf(
                    Triple(Page.HOME, Icons.Rounded.Home, tr("Home", "Главная")),
                    Triple(Page.SERVERS, Icons.Rounded.Dns, tr("Servers", "Серверы")),
                    Triple(Page.SETTINGS, Icons.Rounded.Settings, tr("Settings", "Настройки"))
                )
                for ((target, icon, label) in tabs) {
                    NavigationBarItem(
                        selected = (parent ?: page) == target,
                        onClick = { page = target },
                        icon = { Icon(icon, null) },
                        label = { Text(label, fontSize = 13.sp) },
                        colors = NavigationBarItemDefaults.colors(
                            selectedIconColor = palette.accent,
                            selectedTextColor = palette.textPrimary,
                            indicatorColor = palette.accentSoft,
                            unselectedIconColor = palette.textSecondary,
                            unselectedTextColor = palette.textSecondary
                        )
                    )
                }
            }
        }
    ) { innerPadding ->
        Box(Modifier.fillMaxSize().padding(innerPadding).consumeWindowInsets(innerPadding).imePadding()) {
            when (page) {
                Page.HOME -> HomeScreen(
                    settings = settings,
                    server = settings.resolveActiveProfile(viewModel.catalog),
                    status = status,
                    network = network,
                    check = check,
                    permissionDenied = permissionDenied,
                    tr = tr,
                    onToggle = onToggleConnect,
                    onOpenNetworkSettings = onOpenNetworkSettings,
                    onOpenServers = { page = Page.SERVERS },
                    onOpenSiteCheck = { page = Page.SITE_CHECK },
                    onService = { service, on ->
                        when (service) {
                            HomeService.CLAUDE -> viewModel.updateTargets(claudeCore = on, claudeDesktop = on)
                            HomeService.GEMINI -> viewModel.updateTargets(geminiCore = on)
                            HomeService.CHATGPT -> viewModel.updateTargets(openaiSuffixes = on)
                            HomeService.DISCORD -> viewModel.updateTargets(discordSuffixes = on)
                        }
                    }
                )
                Page.SERVERS -> ServersScreen(
                    settings = settings,
                    catalog = viewModel.catalog,
                    bench = bench,
                    check = check,
                    tr = tr,
                    onFindFastest = viewModel::runBenchmark,
                    onStop = viewModel::stopBenchmark,
                    onSelect = viewModel::selectProfile,
                    onAddIp = viewModel::addIpServer,
                    onRemoveIp = viewModel::removeIpServer,
                    onSaveDoh = viewModel::saveCustomProfile
                )
                Page.SETTINGS -> SettingsScreen(
                    settings = settings,
                    tr = tr,
                    onOpenApps = { page = Page.APPS },
                    onOpenLog = { page = Page.LOG },
                    onSetDirectDomains = viewModel::setDirectDomains,
                    onSetCustomRoutedDomains = viewModel::setCustomRoutedDomains,
                    onSetFallbackDns = viewModel::setFallbackDns,
                    onSetServiceOverride = viewModel::setServiceOverride,
                    onSetAllGoogle = { viewModel.updateTargets(browserSuffixes = it) },
                    onSetTheme = viewModel::setTheme,
                    onSetLanguage = viewModel::setLanguage,
                    onSetAutoStart = viewModel::setAutoStartOnBoot
                )
                Page.SITE_CHECK -> {
                    val doctor by viewModel.doctorState.collectAsState()
                    DoctorScreen(doctor, tr, viewModel::setDoctorQuery, viewModel::runDoctor)
                }
                Page.APPS -> {
                    LaunchedEffect(Unit) { viewModel.loadInstalledAppsIfNeeded() }
                    val apps by viewModel.installedApps.collectAsState()
                    AppsScreen(settings, apps, tr, viewModel::toggleDisallowedPackage)
                }
                Page.LOG -> {
                    val logs by viewModel.queryLogs.collectAsState()
                    LogScreen(logs, status, tr, viewModel::clearLogs)
                }
            }
        }
    }
}
