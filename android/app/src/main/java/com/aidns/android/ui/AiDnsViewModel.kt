package com.aidns.android.ui

import android.app.Application
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.drawable.Drawable
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.aidns.android.AiDnsApplication
import com.aidns.android.core.AiThemeId
import com.aidns.android.core.AppLang
import com.aidns.android.core.AppSettings
import com.aidns.android.core.AppSettingsRepository
import com.aidns.android.core.CatalogRepository
import com.aidns.android.core.CustomProfileConfig
import com.aidns.android.core.DomainRuleEngine
import com.aidns.android.core.FallbackDnsPreset
import com.aidns.android.core.ProfileCatalog
import com.aidns.android.core.ProfileSpec
import com.aidns.android.core.ServiceDnsOverride
import com.aidns.android.net.BenchRunSummary
import com.aidns.android.net.BenchmarkEngine
import com.aidns.android.net.LiveCatalogClient
import com.aidns.android.net.LiveCatalogSnapshot
import com.aidns.android.net.OkHttpDohClient
import com.aidns.android.net.ProfileBenchResult
import com.aidns.android.net.SiteDoctorEngine
import com.aidns.android.net.SiteDoctorResult
import com.aidns.android.vpn.AiDnsVpnService
import com.aidns.android.vpn.BridgeConnectionState
import com.aidns.android.vpn.BridgeRuntimeState
import com.aidns.android.vpn.BridgeRuntimeStatus
import com.aidns.android.vpn.DnsQueryLogEntry
import com.aidns.android.vpn.UnderlyingNetworkInfo
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

data class InstalledAppInfo(
    val label: String,
    val packageName: String,
    val icon: Drawable?
)

data class BenchmarkUiState(
    val running: Boolean = false,
    val done: Int = 0,
    val total: Int = 0,
    val liveResults: Map<String, ProfileBenchResult> = emptyMap(),
    val lastSummary: BenchRunSummary? = null
)

data class DoctorUiState(
    val running: Boolean = false,
    val query: String = "claude.ai",
    val result: SiteDoctorResult? = null
)

class AiDnsViewModel(application: Application) : AndroidViewModel(application) {
    private val app = application as AiDnsApplication
    private val settingsRepo = AppSettingsRepository(application)
    val catalog: ProfileCatalog = CatalogRepository.get(application)

    private val dohClient = OkHttpDohClient()
    private val benchmarkEngine = BenchmarkEngine(dohClient)
    private val doctorEngine = SiteDoctorEngine(dohClient)

    val settings: StateFlow<AppSettings> = settingsRepo.settingsFlow
        .stateIn(viewModelScope, SharingStarted.Eagerly, AppSettings())

    val bridgeStatus: StateFlow<BridgeRuntimeStatus> = BridgeRuntimeState.status
    val queryLogs: StateFlow<List<DnsQueryLogEntry>> = BridgeRuntimeState.logs
    val networkInfo: StateFlow<UnderlyingNetworkInfo> = app.networkMonitor.state

    private val _benchState = MutableStateFlow(BenchmarkUiState())
    val benchState: StateFlow<BenchmarkUiState> = _benchState.asStateFlow()

    private val _doctorState = MutableStateFlow(DoctorUiState())
    val doctorState: StateFlow<DoctorUiState> = _doctorState.asStateFlow()

    private val _liveCatalog = MutableStateFlow<LiveCatalogSnapshot?>(null)
    val liveCatalog: StateFlow<LiveCatalogSnapshot?> = _liveCatalog.asStateFlow()

    private val _installedApps = MutableStateFlow<List<InstalledAppInfo>>(emptyList())
    val installedApps: StateFlow<List<InstalledAppInfo>> = _installedApps.asStateFlow()

    private var benchJob: Job? = null

    init {
        viewModelScope.launch {
            val cached = withContext(Dispatchers.IO) { LiveCatalogClient.loadCached(app) }
            _liveCatalog.value = cached
            if (LiveCatalogClient.isStale(cached)) {
                _liveCatalog.value = LiveCatalogClient.refresh(app, catalog)
            }
        }
    }

    fun refreshLiveCatalog() {
        viewModelScope.launch {
            _liveCatalog.value = LiveCatalogClient.refresh(app, catalog)
        }
    }

    fun loadInstalledAppsIfNeeded() {
        if (_installedApps.value.isNotEmpty()) return
        viewModelScope.launch(Dispatchers.IO) {
            val pm = app.packageManager
            val intent = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)
            val resolved = pm.queryIntentActivities(intent, PackageManager.MATCH_ALL)
            val list = resolved
                .map { it.activityInfo.applicationInfo }
                .distinctBy { it.packageName }
                .filter { it.packageName != app.packageName }
                .map { ai ->
                    InstalledAppInfo(
                        label = pm.getApplicationLabel(ai).toString(),
                        packageName = ai.packageName,
                        icon = runCatching { pm.getApplicationIcon(ai) }.getOrNull()
                    )
                }
                .sortedBy { it.label.lowercase() }
            _installedApps.value = list
        }
    }

    fun selectProfile(profileId: String) {
        viewModelScope.launch {
            settingsRepo.selectProfile(profileId)
            AiDnsVpnService.reload(app)
        }
    }

    fun saveCustomProfile(name: String, template: String, serversCsv: String) {
        val servers = serversCsv.split(',', ' ', ';').map { it.trim() }.filter { it.isNotEmpty() }
        val cfg = CustomProfileConfig(name = name.trim(), template = template.trim(), servers = servers)
        if (!cfg.isValid()) return
        viewModelScope.launch {
            settingsRepo.saveCustomProfile(cfg, selectImmediately = true)
            AiDnsVpnService.reload(app)
        }
    }

    fun updateTargets(
        claudeCore: Boolean? = null,
        claudeDesktop: Boolean? = null,
        geminiCore: Boolean? = null,
        openaiSuffixes: Boolean? = null,
        browserSuffixes: Boolean? = null,
        discordSuffixes: Boolean? = null
    ) {
        viewModelScope.launch {
            settingsRepo.updateTargets(
                claudeCore, claudeDesktop, geminiCore, openaiSuffixes, browserSuffixes, discordSuffixes
            )
            AiDnsVpnService.reload(app)
        }
    }

    fun setServiceOverride(override: ServiceDnsOverride) {
        viewModelScope.launch {
            settingsRepo.setServiceOverride(override)
            AiDnsVpnService.reload(app)
        }
    }

    fun toggleDisallowedPackage(pkg: String) {
        viewModelScope.launch {
            settingsRepo.toggleDisallowedPackage(pkg)
            AiDnsVpnService.reload(app)
        }
    }

    fun setDirectDomains(domains: Set<String>) {
        viewModelScope.launch {
            settingsRepo.setDirectDomains(domains)
            AiDnsVpnService.reload(app)
        }
    }

    fun setCustomRoutedDomains(domains: Set<String>) {
        viewModelScope.launch {
            settingsRepo.setCustomRoutedDomains(domains)
            AiDnsVpnService.reload(app)
        }
    }

    fun setFallbackDns(preset: FallbackDnsPreset, customCsv: String? = null) {
        viewModelScope.launch {
            settingsRepo.setFallbackDns(preset, customCsv)
            AiDnsVpnService.reload(app)
        }
    }

    fun setAutoStartOnBoot(enabled: Boolean) {
        viewModelScope.launch { settingsRepo.setAutoStartOnBoot(enabled) }
    }

    fun setTheme(theme: AiThemeId) {
        viewModelScope.launch { settingsRepo.setTheme(theme) }
    }

    fun setLanguage(lang: AppLang) {
        viewModelScope.launch { settingsRepo.setLanguage(lang) }
    }

    fun clearLogs() = BridgeRuntimeState.clearLogs()

    fun runBenchmark() {
        if (_benchState.value.running) return
        val s = settings.value
        val engine = DomainRuleEngine(catalog, s)
        val targets = engine.benchmarkTargetHosts()
        val specs = buildList<ProfileSpec> {
            addAll(catalog.profiles)
            s.customProfile.toProfileSpec()?.let { add(it) }
        }
        benchJob = viewModelScope.launch {
            _benchState.value = BenchmarkUiState(running = true, done = 0, total = specs.size)
            try {
                benchmarkEngine.runBenchmark(specs, targets, catalog.version).collect { ev ->
                    _benchState.update { cur ->
                        val updatedMap = cur.liveResults.toMutableMap()
                        ev.latestResult?.let { updatedMap[it.id] = it }
                        ev.completedRun?.results?.forEach { updatedMap[it.id] = it }
                        cur.copy(
                            running = ev.completedRun == null,
                            done = ev.doneProfiles,
                            total = ev.totalProfiles,
                            liveResults = updatedMap,
                            lastSummary = ev.completedRun ?: cur.lastSummary
                        )
                    }
                }
            } finally {
                _benchState.update { it.copy(running = false) }
            }
        }
    }

    fun stopBenchmark() {
        benchJob?.cancel()
        benchJob = null
        _benchState.update { it.copy(running = false) }
    }

    fun setDoctorQuery(q: String) {
        _doctorState.update { it.copy(query = q) }
    }

    fun runDoctor(input: String = _doctorState.value.query) {
        if (_doctorState.value.running) return
        val s = settings.value
        val engine = DomainRuleEngine(catalog, s)
        val profile = s.resolveActiveProfile(catalog)
        val active = bridgeStatus.value.state == BridgeConnectionState.CONNECTED
        val english = s.language == AppLang.EN

        viewModelScope.launch {
            _doctorState.update { it.copy(running = true, query = input) }
            val res = doctorEngine.checkSite(input, engine, profile, active, english)
            _doctorState.update { it.copy(running = false, result = res) }
        }
    }
}
