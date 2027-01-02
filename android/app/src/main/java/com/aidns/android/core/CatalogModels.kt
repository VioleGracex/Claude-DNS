package com.aidns.android.core

import android.content.Context
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.io.InputStream
import java.net.InetAddress
import java.net.URI

@Serializable
data class ProviderSourceEvidence(
    val url: String = "",
    val retrievedOn: String = "",
    val sourceDate: String? = null,
    val sourceDateKind: String = "UNKNOWN",
    val method: String = "",
    val claim: String = "",
    val endpoint: String? = null,
    val pins: List<String> = emptyList()
)

@Serializable
data class ProviderTransportEvidence(
    val observedOn: String = "",
    val networkId: String? = null,
    val method: String = "",
    val outcome: String = "",
    val endpoint: String = "",
    val pins: List<String> = emptyList(),
    val targets: List<String> = emptyList(),
    val rawEvidenceReference: String = "",
    val rawEvidenceHash: String = ""
)

@Serializable
data class ProviderCatalogEvidence(
    val schema: Int = 1,
    val level: String = "UNKNOWN",
    val operatorClaim: String = "",
    val reviewedOn: String = "",
    val endpointPublication: String = "UNKNOWN",
    val pinPublication: String = "UNPUBLISHED",
    val conflict: String? = null,
    val sources: List<ProviderSourceEvidence> = emptyList(),
    val observations: List<ProviderTransportEvidence> = emptyList(),
    val historicalReferences: List<String> = emptyList(),
    val limits: List<String> = emptyList()
) {
    fun summary(english: Boolean): String {
        val lvl = when (level) {
            "VERIFIED" -> if (english) "reviewed technical measurements" else "проверенные технические измерения"
            "LIMITED_EVIDENCE" -> if (english) "limited evidence" else "ограниченные сведения"
            else -> if (english) "unknown" else "недостаточно сведений"
        }
        val base = if (english) {
            "Catalog evidence: $lvl ($reviewedOn). Operator publication, not independent identity verification."
        } else {
            "Сведения каталога: $lvl ($reviewedOn). Публикация оператора, не независимая проверка."
        }
        val retiredNote = if (pinPublication == "OPERATOR_REPORTED_RETIRED_PIN") {
            if (english) " Operator reported decommissioning of the bundled address."
            else " Оператор сообщил об отключении закреплённого адреса."
        } else ""
        val urls = sources.mapNotNull { it.url.takeIf(String::isNotBlank) }.joinToString("; ")
        return "$base$retiredNote${if (urls.isNotBlank()) " $urls" else ""}"
    }
}

@Serializable
data class ProfileSpec(
    val id: String,
    val slot: String = "",
    val aliases: List<String> = emptyList(),
    val template: String,
    val servers: List<String> = emptyList(),
    val reserve: Boolean = false,
    val experimental: Boolean = false,
    val custom: Boolean = false,
    val origin: String = "",
    val note: String = "",
    val knownIssue: String? = null,
    val evidence: ProviderCatalogEvidence? = null,
    /** Plain DNS on port 53, addressed by IP only (no DoH address, not encrypted). */
    val plain: Boolean = false
) {
    val title: String
        get() = when {
            plain -> servers.firstOrNull().orEmpty()
            custom -> note.ifBlank { host }
            else -> id
        }

    val host: String
        get() = runCatching { URI(template).host ?: "" }.getOrDefault("")

    val port: Int
        get() = runCatching {
            val p = URI(template).port
            if (p > 0) p else 443
        }.getOrDefault(443)
}

@Serializable
data class PendingProfile(
    val id: String,
    val template: String,
    val resolved: List<String> = emptyList(),
    val reason: String = ""
)

@Serializable
data class RetiredProfile(
    val id: String,
    val slot: String = "",
    val aliases: List<String> = emptyList(),
    val date: String = "",
    val reason: String = ""
)

@Serializable
data class ProfileCatalog(
    val schema: Int,
    val default: String,
    val targets: List<String> = emptyList(),
    val geminiTargets: List<String> = emptyList(),
    val googleTargets: List<String> = emptyList(),
    val discordTargets: List<String> = emptyList(),
    val version: String,
    val updated: String = "",
    val policy: String = "",
    val profiles: List<ProfileSpec> = emptyList(),
    val pending: List<PendingProfile> = emptyList(),
    val retired: List<RetiredProfile> = emptyList()
) {
    fun find(idOrAlias: String?): ProfileSpec? {
        if (idOrAlias.isNullOrBlank()) return null
        val q = idOrAlias.trim()
        return profiles.firstOrNull { p ->
            p.id.equals(q, ignoreCase = true) ||
                p.aliases.any { it.equals(q, ignoreCase = true) }
        }
    }

    val defaultProfile: ProfileSpec?
        get() = find(default)

    fun validate() {
        require(schema == 1) { "Unsupported profile catalog schema: $schema" }
        require(version.isNotBlank()) { "Catalog version missing" }
        require(profiles.isNotEmpty()) { "Catalog has no profiles" }
        require(targets.isNotEmpty()) { "Catalog has no targets" }

        val seenIds = HashSet<String>()
        for (p in profiles) {
            require(p.id.isNotBlank() && p.id.length <= 40) { "Invalid profile id: ${p.id}" }
            require(seenIds.add(p.id.lowercase())) { "Duplicate profile id: ${p.id}" }
            val uri = runCatching { URI(p.template) }.getOrNull()
                ?: throw IllegalArgumentException("Invalid DoH template for ${p.id}")
            require(uri.scheme.equals("https", ignoreCase = true) && !uri.host.isNullOrBlank()) {
                "Profile ${p.id}: DoH template must be https:// with hostname"
            }
            require(!AddressPolicy.isIpLiteral(uri.host)) {
                "Profile ${p.id}: DoH template host cannot be a raw IP literal"
            }
            require(p.servers.size in 1..4) {
                "Profile ${p.id}: 1..4 pinned server IPs required"
            }
            require(p.servers.distinct().size == p.servers.size) {
                "Profile ${p.id}: duplicate server pins"
            }
            for (srv in p.servers) {
                val addr = runCatching { InetAddress.getByName(srv) }.getOrNull()
                require(addr != null && AddressPolicy.isIpLiteral(srv) && AddressPolicy.isProviderAddress(addr)) {
                    "Profile ${p.id}: pinned IP is not a valid public address: $srv"
                }
            }
        }
        require(defaultProfile != null) { "Default profile '$default' not found in catalog" }
    }
}

/** DNS servers used by IP address. Their profile id is "ip:" followed by the address. */
object IpServers {
    private const val PREFIX = "ip:"

    /** Offered from the first start; the user can remove them. */
    val DEFAULT = listOf("85.209.148.147")
    private val names = mapOf("85.209.148.147" to "Pereval")

    fun nameOf(ip: String): String = names[ip].orEmpty()
    fun idFor(ip: String): String = PREFIX + ip

    fun specFor(id: String?): ProfileSpec? {
        if (id == null || !id.startsWith(PREFIX)) return null
        val ip = AddressPolicy.publicIpv4OrNull(id.removePrefix(PREFIX)) ?: return null
        return ProfileSpec(id = idFor(ip), slot = "IP", template = "", servers = listOf(ip), note = nameOf(ip), plain = true)
    }
}

object CatalogRepository {
    const val CUSTOM_PROFILE_ID = "__custom__"

    private val json = Json {
        ignoreUnknownKeys = true
        isLenient = true
    }

    @Volatile
    private var cached: ProfileCatalog? = null

    fun parse(rawJson: String): ProfileCatalog {
        val catalog = json.decodeFromString<ProfileCatalog>(rawJson)
        catalog.validate()
        return catalog
    }

    fun loadFromStream(stream: InputStream): ProfileCatalog {
        val text = stream.bufferedReader(Charsets.UTF_8).use { it.readText() }
        return parse(text)
    }

    fun get(context: Context): ProfileCatalog {
        cached?.let { return it }
        synchronized(this) {
            cached?.let { return it }
            val loaded = context.assets.open("profiles.json").use { loadFromStream(it) }
            cached = loaded
            return loaded
        }
    }
}
