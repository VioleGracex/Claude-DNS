package com.aidns.android.core

enum class ServiceId(val id: String) {
    CLAUDE("claude"),
    GEMINI("gemini"),
    OPENAI("openai"),
    DISCORD("discord");

    companion object {
        fun ofNamespace(ns: String): ServiceId {
            val n = ns.trim().trimStart('.').lowercase()
            return when {
                "anthropic" in n || "claude" in n -> CLAUDE
                "openai" in n || "chatgpt" in n || n.startsWith("oai") || ".oai" in n -> OPENAI
                "discord" in n -> DISCORD
                else -> GEMINI
            }
        }
    }
}

enum class ServiceDnsMode(val key: String) {
    BRIDGE("bridge"),
    CUSTOM("custom"),
    SYSTEM("system");

    companion object {
        fun fromKey(key: String?): ServiceDnsMode =
            entries.firstOrNull { it.key.equals(key, ignoreCase = true) } ?: BRIDGE
    }
}

data class ServiceDnsOverride(
    val serviceId: ServiceId,
    val mode: ServiceDnsMode = ServiceDnsMode.BRIDGE,
    val customServers: List<String> = emptyList()
)

sealed interface RouteDecision {
    data class UseBridgeDoH(val service: ServiceId, val matchedRule: String) : RouteDecision
    data class UseCustomDns(val service: ServiceId, val servers: List<String>, val matchedRule: String) : RouteDecision
    data class UseSystemDns(val reason: String) : RouteDecision
}

/**
 * Evaluates whether a queried domain should be routed via the active Smart DNS DoH Bridge,
 * overridden by a per-service custom DNS, or passed through to the system/direct resolver.
 */
class DomainRuleEngine(
    private val catalog: ProfileCatalog,
    settings: AppSettings
) {
    private val exactRules = HashMap<String, Pair<ServiceId, String>>()
    private val suffixRules = ArrayList<Triple<String, ServiceId, String>>()
    private val bridgeOwnedExactAndSuffixes: Set<String>
    private val directDomains: Set<String>
    private val serviceOverrides: Map<ServiceId, ServiceDnsOverride>

    init {
        val owned = HashSet<String>()
        val allCatalogTargets = catalog.targets + catalog.geminiTargets + catalog.googleTargets + catalog.discordTargets
        for (raw in allCatalogTargets) {
            val cleaned = raw.trim().trimStart('.').lowercase()
            if (cleaned.isNotEmpty()) owned.add(cleaned)
        }
        bridgeOwnedExactAndSuffixes = owned

        val activeTargets = LinkedHashSet<String>()
        if (settings.claudeCore || settings.claudeDesktop || settings.geminiCore || settings.browserSuffixes) {
            // Core targets contain both Claude core and Antigravity/Gemini core in profiles.json
            for (t in catalog.targets) {
                val svc = ServiceId.ofNamespace(t)
                if ((svc == ServiceId.CLAUDE && settings.claudeCore) ||
                    (svc == ServiceId.GEMINI && settings.geminiCore)
                ) {
                    activeTargets.add(t)
                }
            }
        }
        if (settings.claudeDesktop || settings.geminiCore) {
            for (t in catalog.geminiTargets) {
                val svc = ServiceId.ofNamespace(t)
                if ((svc == ServiceId.CLAUDE && settings.claudeDesktop) ||
                    (svc == ServiceId.GEMINI && settings.geminiCore)
                ) {
                    activeTargets.add(t)
                }
            }
        }
        if (settings.claudeOn) {
            // Every Claude address goes through the server: one left out would show Anthropic the real location.
            activeTargets.addAll(catalog.googleTargets.filter { ServiceId.ofNamespace(it) == ServiceId.CLAUDE })
        }
        if (settings.geminiCore) activeTargets.addAll(GEMINI_SITES)
        if (settings.browserSuffixes) {
            for (t in catalog.googleTargets) {
                val svc = ServiceId.ofNamespace(t)
                if (svc != ServiceId.OPENAI || settings.openaiSuffixes) {
                    activeTargets.add(t)
                }
            }
        } else if (settings.openaiSuffixes) {
            for (t in catalog.googleTargets) {
                if (ServiceId.ofNamespace(t) == ServiceId.OPENAI) {
                    activeTargets.add(t)
                }
            }
        }
        if (settings.discordSuffixes) {
            activeTargets.addAll(catalog.discordTargets)
        }
        for (custom in settings.customRoutedDomains) {
            val norm = normalizeDomainInput(custom)
            if (norm != null) activeTargets.add(norm)
        }

        for (rule in activeTargets) {
            val trimmed = rule.trim().lowercase()
            if (trimmed.isEmpty()) continue
            val svc = ServiceId.ofNamespace(trimmed)
            if (trimmed.startsWith(".")) {
                val suffix = trimmed.removePrefix(".")
                suffixRules.add(Triple(suffix, svc, trimmed))
            } else {
                exactRules[trimmed] = svc to trimmed
            }
        }
        // Longer suffixes take precedence over shorter ones
        suffixRules.sortByDescending { it.first.length }

        directDomains = settings.directDomains
            .mapNotNull(::normalizeDomainInput)
            .filterNot(::isBridgeOwned)
            .toSet()

        serviceOverrides = settings.serviceOverrides.associateBy { it.serviceId }
    }

    fun isBridgeOwned(domain: String): Boolean {
        val d = domain.trim().trim('.').lowercase()
        return bridgeOwnedExactAndSuffixes.any { owned ->
            d == owned || d.endsWith(".$owned")
        }
    }

    fun activeExactAndSuffixTargets(): List<String> =
        exactRules.keys.sorted() + suffixRules.map { ".${it.first}" }

    fun benchmarkTargetHosts(): List<String> {
        val exact = exactRules.keys.toMutableList()
        if (exact.isEmpty()) {
            exact.addAll(catalog.targets)
        }
        return exact.distinct().take(8)
    }

    fun decide(queryName: String): RouteDecision {
        val host = queryName.trim().trimEnd('.').lowercase()
        if (host.isEmpty()) return RouteDecision.UseSystemDns("empty")

        // Direct domain bypass (never overrides Bridge-owned AI domains)
        if (directDomains.any { d -> host == d || host.endsWith(".$d") }) {
            return RouteDecision.UseSystemDns("direct-domain")
        }

        val match = exactRules[host] ?: suffixRules.firstOrNull { (suffix, _, _) ->
            host == suffix || host.endsWith(".$suffix")
        }?.let { it.second to it.third }

        if (match == null) {
            return RouteDecision.UseSystemDns("not-targeted")
        }

        val (service, matchedRule) = match
        val ov = serviceOverrides[service]
        return when (ov?.mode) {
            ServiceDnsMode.SYSTEM -> RouteDecision.UseSystemDns("service-system:${service.id}")
            ServiceDnsMode.CUSTOM -> {
                val valid = ov.customServers.filter { AddressPolicy.isIpLiteral(it) }
                if (valid.isNotEmpty()) {
                    RouteDecision.UseCustomDns(service, valid, matchedRule)
                } else {
                    RouteDecision.UseBridgeDoH(service, matchedRule)
                }
            }
            else -> RouteDecision.UseBridgeDoH(service, matchedRule)
        }
    }

    companion object {
        /** Gemini website and phone app; the shared catalog lists only the addresses used by desktop tools. */
        private val GEMINI_SITES = listOf(
            ".gemini.google.com", ".aistudio.google.com", ".notebooklm.google.com",
            ".robinfrontend-pa.googleapis.com", ".alkalimakersuite-pa.clients6.google.com"
        )

        private val domainRegex =
            Regex("""^(?=.{3,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{0,62}$""")

        fun normalizeDomainInput(input: String?): String? {
            if (input.isNullOrBlank()) return null
            var s = input.trim().lowercase()
            val schemeIdx = s.indexOf("://")
            if (schemeIdx >= 0) s = s.substring(schemeIdx + 3)
            val cut = s.indexOfAny(charArrayOf('/', ':', '?', '#'))
            if (cut >= 0) s = s.substring(0, cut)
            val keepLeadingDot = s.startsWith(".")
            s = s.trimStart('*').trim('.')
            if (!domainRegex.matches(s)) return null
            return if (keepLeadingDot) ".$s" else s
        }
    }
}
