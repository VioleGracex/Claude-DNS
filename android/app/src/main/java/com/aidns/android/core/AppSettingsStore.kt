package com.aidns.android.core

import android.content.Context
import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.core.stringSetPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json

enum class AiThemeId(val key: String) {
    OBSIDIAN("obsidian"),
    NORDIC("nordic"),
    TACTICAL("tactical"),
    MICA("mica");

    companion object {
        fun fromKey(k: String?): AiThemeId =
            entries.firstOrNull { it.key.equals(k, ignoreCase = true) } ?: OBSIDIAN
    }
}

enum class AppLang(val key: String) {
    EN("en"),
    RU("ru");

    companion object {
        /** Without a saved choice the app speaks the language of the phone. */
        fun fromKey(k: String?): AppLang =
            entries.firstOrNull { it.key.equals(k, ignoreCase = true) }
                ?: if (java.util.Locale.getDefault().language == "ru") RU else EN
    }
}

enum class FallbackDnsPreset(val id: String, val servers: List<String>) {
    SYSTEM("system", emptyList()),
    CLOUDFLARE("cloudflare", listOf("1.1.1.1", "1.0.0.1")),
    GOOGLE("google", listOf("8.8.8.8", "8.8.4.4")),
    YANDEX("yandex", listOf("77.88.8.8", "77.88.8.1")),
    ADGUARD("adguard", listOf("94.140.14.14", "94.140.15.15")),
    CUSTOM("custom", emptyList());

    companion object {
        fun fromId(id: String?): FallbackDnsPreset =
            entries.firstOrNull { it.id.equals(id, ignoreCase = true) } ?: SYSTEM
    }
}

@Serializable
data class CustomProfileConfig(
    val name: String = "",
    val template: String = "",
    val servers: List<String> = emptyList()
) {
    fun isValid(): Boolean {
        if (template.isBlank() || servers.isEmpty()) return false
        val uri = runCatching { java.net.URI(template.trim()) }.getOrNull() ?: return false
        if (!uri.scheme.equals("https", ignoreCase = true) || uri.host.isNullOrBlank()) return false
        if (AddressPolicy.isIpLiteral(uri.host)) return false
        return servers.size in 1..4 && servers.all { AddressPolicy.isProviderAddress(it) }
    }

    fun toProfileSpec(): ProfileSpec? {
        if (!isValid()) return null
        return ProfileSpec(
            id = CatalogRepository.CUSTOM_PROFILE_ID,
            slot = "CUSTOM",
            template = template.trim(),
            servers = servers.map { it.trim() },
            custom = true,
            note = name.ifBlank { template.trim() }
        )
    }
}

data class AppSettings(
    val selectedProfileId: String = "luma.dagami.ru",
    val customProfile: CustomProfileConfig = CustomProfileConfig(),
    val ipServers: List<String> = IpServers.DEFAULT,
    val claudeCore: Boolean = true,
    val claudeDesktop: Boolean = true,
    val geminiCore: Boolean = true,
    val openaiSuffixes: Boolean = false,
    val browserSuffixes: Boolean = false,
    val discordSuffixes: Boolean = false,
    val customRoutedDomains: Set<String> = emptySet(),
    val directDomains: Set<String> = emptySet(),
    val disallowedPackages: Set<String> = emptySet(),
    val serviceOverrides: List<ServiceDnsOverride> = emptyList(),
    val fallbackDnsPreset: FallbackDnsPreset = FallbackDnsPreset.SYSTEM,
    val customFallbackDns: String = "",
    val autoStartOnBoot: Boolean = false,
    val themeId: AiThemeId = AiThemeId.OBSIDIAN,
    val language: AppLang = AppLang.EN
) {
    val claudeOn: Boolean get() = claudeCore || claudeDesktop

    fun resolveActiveProfile(catalog: ProfileCatalog): ProfileSpec {
        if (selectedProfileId == CatalogRepository.CUSTOM_PROFILE_ID) {
            customProfile.toProfileSpec()?.let { return it }
        }
        IpServers.specFor(selectedProfileId)?.let { return it }
        return catalog.find(selectedProfileId)
            ?: catalog.defaultProfile
            ?: catalog.profiles.first()
    }

    fun resolveFallbackServers(underlyingDns: List<String>): List<String> {
        return when (fallbackDnsPreset) {
            FallbackDnsPreset.SYSTEM -> underlyingDns.ifEmpty { listOf("1.1.1.1", "8.8.8.8") }
            FallbackDnsPreset.CUSTOM -> {
                val parsed = customFallbackDns.split(',', ' ', ';')
                    .map { it.trim() }
                    .filter { AddressPolicy.isIpLiteral(it) }
                    .take(2)
                parsed.ifEmpty { underlyingDns.ifEmpty { listOf("1.1.1.1") } }
            }
            else -> fallbackDnsPreset.servers
        }
    }
}

private val Context.dataStore: DataStore<Preferences> by preferencesDataStore(name = "aidns_settings")

class AppSettingsRepository(private val context: Context) {
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }

    private object Keys {
        val selectedProfile = stringPreferencesKey("selected_profile_id")
        val customProfileJson = stringPreferencesKey("custom_profile_json")
        val ipServers = stringPreferencesKey("ip_servers")
        val claudeCore = booleanPreferencesKey("claude_core")
        val claudeDesktop = booleanPreferencesKey("claude_desktop")
        val geminiCore = booleanPreferencesKey("gemini_core")
        val openaiSuffixes = booleanPreferencesKey("openai_suffixes")
        val browserSuffixes = booleanPreferencesKey("browser_suffixes")
        val discordSuffixes = booleanPreferencesKey("discord_suffixes")
        val customRoutedDomains = stringSetPreferencesKey("custom_routed_domains")
        val directDomains = stringSetPreferencesKey("direct_domains")
        val disallowedPackages = stringSetPreferencesKey("disallowed_packages")
        val serviceOverrides = stringSetPreferencesKey("service_overrides")
        val fallbackPreset = stringPreferencesKey("fallback_dns_preset")
        val customFallbackDns = stringPreferencesKey("custom_fallback_dns")
        val autoStartOnBoot = booleanPreferencesKey("auto_start_on_boot")
        val themeId = stringPreferencesKey("theme_id")
        val language = stringPreferencesKey("language")
    }

    val settingsFlow: Flow<AppSettings> = context.dataStore.data.map { prefs ->
        val custom = prefs[Keys.customProfileJson]?.let { raw ->
            runCatching { json.decodeFromString<CustomProfileConfig>(raw) }.getOrNull()
        } ?: CustomProfileConfig()

        val overrides = (prefs[Keys.serviceOverrides] ?: emptySet()).mapNotNull { line ->
            val parts = line.split('|')
            if (parts.size < 2) return@mapNotNull null
            val svc = ServiceId.entries.firstOrNull { it.id == parts[0] } ?: return@mapNotNull null
            val mode = ServiceDnsMode.fromKey(parts[1])
            val srvs = if (parts.size > 2) {
                parts[2].split(',').map { it.trim() }.filter { AddressPolicy.isIpLiteral(it) }.take(2)
            } else emptyList()
            ServiceDnsOverride(svc, mode, srvs)
        }

        AppSettings(
            selectedProfileId = prefs[Keys.selectedProfile] ?: "luma.dagami.ru",
            customProfile = custom,
            ipServers = parseIpServers(prefs[Keys.ipServers]),
            claudeCore = prefs[Keys.claudeCore] ?: true,
            claudeDesktop = prefs[Keys.claudeDesktop] ?: true,
            geminiCore = prefs[Keys.geminiCore] ?: true,
            openaiSuffixes = prefs[Keys.openaiSuffixes] ?: false,
            browserSuffixes = prefs[Keys.browserSuffixes] ?: false,
            discordSuffixes = prefs[Keys.discordSuffixes] ?: false,
            customRoutedDomains = prefs[Keys.customRoutedDomains] ?: emptySet(),
            directDomains = prefs[Keys.directDomains] ?: emptySet(),
            disallowedPackages = prefs[Keys.disallowedPackages] ?: emptySet(),
            serviceOverrides = overrides,
            fallbackDnsPreset = FallbackDnsPreset.fromId(prefs[Keys.fallbackPreset]),
            customFallbackDns = prefs[Keys.customFallbackDns] ?: "",
            autoStartOnBoot = prefs[Keys.autoStartOnBoot] ?: false,
            themeId = AiThemeId.fromKey(prefs[Keys.themeId]),
            language = AppLang.fromKey(prefs[Keys.language])
        )
    }

    suspend fun current(): AppSettings = settingsFlow.first()

    suspend fun selectProfile(profileId: String) {
        context.dataStore.edit { it[Keys.selectedProfile] = profileId }
    }

    private fun parseIpServers(raw: String?): List<String> =
        raw?.split(',')?.mapNotNull { AddressPolicy.publicIpv4OrNull(it) }?.distinct() ?: IpServers.DEFAULT

    /** Adds the server on top of the list and starts using it. */
    suspend fun addIpServer(ip: String) {
        context.dataStore.edit {
            it[Keys.ipServers] = (listOf(ip) + parseIpServers(it[Keys.ipServers])).distinct().joinToString(",")
            it[Keys.selectedProfile] = IpServers.idFor(ip)
        }
    }

    suspend fun removeIpServer(ip: String) {
        context.dataStore.edit {
            it[Keys.ipServers] = (parseIpServers(it[Keys.ipServers]) - ip).joinToString(",")
            if (it[Keys.selectedProfile] == IpServers.idFor(ip)) it.remove(Keys.selectedProfile)
        }
    }

    suspend fun saveCustomProfile(config: CustomProfileConfig, selectImmediately: Boolean = true) {
        context.dataStore.edit {
            it[Keys.customProfileJson] = json.encodeToString(config)
            if (selectImmediately && config.isValid()) {
                it[Keys.selectedProfile] = CatalogRepository.CUSTOM_PROFILE_ID
            }
        }
    }

    suspend fun updateTargets(
        claudeCore: Boolean? = null,
        claudeDesktop: Boolean? = null,
        geminiCore: Boolean? = null,
        openaiSuffixes: Boolean? = null,
        browserSuffixes: Boolean? = null,
        discordSuffixes: Boolean? = null
    ) {
        context.dataStore.edit { prefs ->
            claudeCore?.let { prefs[Keys.claudeCore] = it }
            claudeDesktop?.let { prefs[Keys.claudeDesktop] = it }
            geminiCore?.let { prefs[Keys.geminiCore] = it }
            openaiSuffixes?.let { prefs[Keys.openaiSuffixes] = it }
            browserSuffixes?.let { prefs[Keys.browserSuffixes] = it }
            discordSuffixes?.let { prefs[Keys.discordSuffixes] = it }
        }
    }

    suspend fun setServiceOverride(override: ServiceDnsOverride) {
        context.dataStore.edit { prefs ->
            val current = (prefs[Keys.serviceOverrides] ?: emptySet())
                .filterNot { it.startsWith("${override.serviceId.id}|") }
                .toMutableSet()
            if (override.mode != ServiceDnsMode.BRIDGE || override.customServers.isNotEmpty()) {
                current.add("${override.serviceId.id}|${override.mode.key}|${override.customServers.joinToString(",")}")
            }
            prefs[Keys.serviceOverrides] = current
        }
    }

    suspend fun toggleDisallowedPackage(packageName: String) {
        context.dataStore.edit { prefs ->
            val set = (prefs[Keys.disallowedPackages] ?: emptySet()).toMutableSet()
            if (!set.add(packageName)) set.remove(packageName)
            prefs[Keys.disallowedPackages] = set
        }
    }

    suspend fun setDirectDomains(domains: Set<String>) {
        context.dataStore.edit { it[Keys.directDomains] = domains }
    }

    suspend fun setCustomRoutedDomains(domains: Set<String>) {
        context.dataStore.edit { it[Keys.customRoutedDomains] = domains }
    }

    suspend fun setFallbackDns(preset: FallbackDnsPreset, customCsv: String? = null) {
        context.dataStore.edit { prefs ->
            prefs[Keys.fallbackPreset] = preset.id
            customCsv?.let { prefs[Keys.customFallbackDns] = it }
        }
    }

    suspend fun setAutoStartOnBoot(enabled: Boolean) {
        context.dataStore.edit { it[Keys.autoStartOnBoot] = enabled }
    }

    suspend fun setTheme(theme: AiThemeId) {
        context.dataStore.edit { it[Keys.themeId] = theme.key }
    }

    suspend fun setLanguage(lang: AppLang) {
        context.dataStore.edit { it[Keys.language] = lang.key }
    }
}
