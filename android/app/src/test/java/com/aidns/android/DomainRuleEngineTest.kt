package com.aidns.android

import com.aidns.android.core.AppSettings
import com.aidns.android.core.CatalogRepository
import com.aidns.android.core.DomainRuleEngine
import com.aidns.android.core.RouteDecision
import com.aidns.android.core.ServiceDnsMode
import com.aidns.android.core.ServiceDnsOverride
import com.aidns.android.core.ServiceId
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

class DomainRuleEngineTest {
    private fun loadCatalog() =
        listOf(File("../src/app/profiles.json"), File("../../src/app/profiles.json"))
            .first { it.exists() }
            .inputStream()
            .use { CatalogRepository.loadFromStream(it) }

    @Test
    fun routesClaudeAndGeminiByDefaultAndBypassesUnrelated() {
        val engine = DomainRuleEngine(loadCatalog(), AppSettings())

        val claude = engine.decide("api.anthropic.com")
        assertTrue(claude is RouteDecision.UseBridgeDoH)
        assertEquals(ServiceId.CLAUDE, (claude as RouteDecision.UseBridgeDoH).service)

        val gemini = engine.decide("generativelanguage.googleapis.com")
        assertTrue(gemini is RouteDecision.UseBridgeDoH)
        assertEquals(ServiceId.GEMINI, (gemini as RouteDecision.UseBridgeDoH).service)

        val unrelated = engine.decide("example.com")
        assertTrue(unrelated is RouteDecision.UseSystemDns)
    }

    @Test
    fun suffixRulesAndServiceOverridesWork() {
        val settings = AppSettings(
            browserSuffixes = true,
            discordSuffixes = true,
            directDomains = setOf("github.com", "claude.ai"), // claude.ai is bridge-owned so cannot be bypassed
            serviceOverrides = listOf(
                ServiceDnsOverride(ServiceId.DISCORD, ServiceDnsMode.CUSTOM, listOf("1.1.1.1"))
            )
        )
        val engine = DomainRuleEngine(loadCatalog(), settings)

        val artifactSub = engine.decide("abc.claudeusercontent.com")
        assertTrue(artifactSub is RouteDecision.UseBridgeDoH)

        val discord = engine.decide("gateway.discord.gg")
        assertTrue(discord is RouteDecision.UseCustomDns)
        assertEquals(listOf("1.1.1.1"), (discord as RouteDecision.UseCustomDns).servers)

        val directGithub = engine.decide("api.github.com")
        assertTrue(directGithub is RouteDecision.UseSystemDns)

        val protectedClaude = engine.decide("claude.ai")
        assertTrue(protectedClaude is RouteDecision.UseBridgeDoH)
    }
}
