package com.aidns.android

import com.aidns.android.core.AddressPolicy
import com.aidns.android.core.AppSettings
import com.aidns.android.core.CatalogRepository
import com.aidns.android.core.DomainRuleEngine
import com.aidns.android.core.IpServers
import com.aidns.android.core.ProfileSpec
import com.aidns.android.core.RouteDecision
import com.aidns.android.core.ServiceId
import com.aidns.android.net.BenchOptions
import com.aidns.android.net.BenchmarkEngine
import com.aidns.android.net.DnsWireCodec
import com.aidns.android.net.DohReply
import com.aidns.android.net.DohTransport
import com.aidns.android.net.PlainDns
import com.aidns.android.net.TlsProbeResult
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.last
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import kotlin.concurrent.thread

class IpServerTest {
    private val catalog = listOf(File("../src/app/profiles.json"), File("../../src/app/profiles.json"))
        .first { it.exists() }.inputStream().use { CatalogRepository.loadFromStream(it) }
    private val query = DnsWireCodec.buildQuery("claude.ai", DnsWireCodec.TYPE_A, 0x1234)

    private fun answer(q: ByteArray, rcode: Int = 0) = q.copyOf().also {
        it[2] = 0x81.toByte()
        it[3] = (0x80 or rcode).toByte()
    }

    @Test
    fun pastedAddressIsOfferedAndCanBeSelected() {
        assertTrue("85.209.148.147" in AppSettings().ipServers)
        val p = AppSettings(selectedProfileId = IpServers.idFor("85.209.148.147")).resolveActiveProfile(catalog)
        assertTrue(p.plain)
        assertEquals(listOf("85.209.148.147"), p.servers)
        assertEquals("85.209.148.147", p.title)
        assertFalse(AppSettings().resolveActiveProfile(catalog).plain)
    }

    @Test
    fun onlyPublicIpv4IsAccepted() {
        assertEquals("85.209.148.147", AddressPolicy.publicIpv4OrNull(" 85.209.148.147 "))
        for (bad in listOf("", "85.209.148", "85.209.148.300", "192.168.0.1", "127.0.0.1", "claude.ai", "::1", null)) {
            assertNull(bad, AddressPolicy.publicIpv4OrNull(bad))
        }
        assertNull(IpServers.specFor("ip:10.0.0.1"))
        assertNull(IpServers.specFor("luma.dagami.ru"))
    }

    @Test
    fun anthropicAddressesAreRecognised() {
        assertTrue(AddressPolicy.isAnthropicOwn("160.79.104.10"))
        assertTrue(AddressPolicy.isAnthropicOwn("160.79.105.1"))
        assertTrue(AddressPolicy.isAnthropicOwn("2607:6bc0::10"))
        assertFalse(AddressPolicy.isAnthropicOwn("160.79.106.1"))
        assertFalse(AddressPolicy.isAnthropicOwn("104.37.186.122"))
        assertFalse(AddressPolicy.isAnthropicOwn(null))
    }

    @Test
    fun ordinaryDnsIsNotTakenForAnUnblockingServer() {
        val gemini = AddressPolicy.GEMINI_HOST
        assertTrue(AddressPolicy.isNotUnblocked(gemini, "172.217.119.4"))
        assertTrue(AddressPolicy.isNotUnblocked(gemini, "142.251.150.4"))
        assertTrue(AddressPolicy.isNotUnblocked("claude.ai", "160.79.104.10"))
        assertFalse(AddressPolicy.isNotUnblocked(gemini, "104.37.186.122"))
        assertFalse(AddressPolicy.isNotUnblocked("www.google.com", "142.251.150.4"))
    }

    @Test
    fun everyClaudeAddressAndGeminiSiteGoesThroughTheServer() {
        val on = DomainRuleEngine(catalog, AppSettings())
        for (h in listOf("claude.ai", "a-api.anthropic.com", "a-cdn.claude.ai", "x.claudeusercontent.com")) {
            assertEquals(h, ServiceId.CLAUDE, (on.decide(h) as RouteDecision.UseBridgeDoH).service)
        }
        assertTrue(on.decide("gemini.google.com") is RouteDecision.UseBridgeDoH)
        assertTrue(on.decide("www.google.com") is RouteDecision.UseSystemDns)

        val geminiOnly = DomainRuleEngine(catalog, AppSettings(claudeCore = false, claudeDesktop = false))
        assertTrue(geminiOnly.decide("generativelanguage.googleapis.com") is RouteDecision.UseBridgeDoH)
        assertTrue(geminiOnly.decide("claude.ai") is RouteDecision.UseSystemDns)
        assertTrue(geminiOnly.benchmarkTargetHosts().none { ServiceId.ofNamespace(it) == ServiceId.CLAUDE })
    }

    @Test
    fun exchangeIgnoresForeignRepliesAndRepeatsALostQuestion() {
        val loop = InetAddress.getLoopbackAddress()
        DatagramSocket(0, loop).use { server ->
            server.soTimeout = 5000
            val t = thread {
                val pkt = DatagramPacket(ByteArray(512), 512)
                server.receive(pkt) // the first question is "lost"
                server.receive(pkt)
                val q = pkt.data.copyOf(pkt.length)
                val wrongId = answer(q).also { it[0] = 0 }
                val wrongName = answer(DnsWireCodec.buildQuery("other.example", DnsWireCodec.TYPE_A, 0x1234))
                for (r in listOf(wrongId, wrongName, q, answer(q))) server.send(DatagramPacket(r, r.size, pkt.socketAddress))
            }
            val reply = DatagramSocket(0, loop).use {
                PlainDns.exchange(it, InetSocketAddress(loop, server.localPort), query, 4000)
            }
            t.join()
            assertArrayEquals(answer(query), reply)
        }
    }

    @Test
    fun silentServerTimesOutAndRefusalIsAnError() {
        val loop = InetAddress.getLoopbackAddress()
        DatagramSocket(0, loop).use { server ->
            assertNull(DatagramSocket(0, loop).use {
                PlainDns.exchange(it, InetSocketAddress(loop, server.localPort), query, 300)
            })
        }
        assertEquals("DNS_RCODE_5", PlainDns.toReply(answer(query, 5), 1).code)
        assertEquals("DNS_OK", PlainDns.toReply(answer(query, 3), 1).code)
    }

    /** ip answers with a proxy, intercepted hands out Claude's real address. */
    private class Fake(val encryptedWorks: Boolean) : DohTransport {
        val probed = ArrayList<String>()
        override suspend fun queryWire(profile: ProfileSpec, serverIp: String, dnsWireQuery: ByteArray, timeoutMs: Int) = when {
            profile.id == "ip:9.9.9.9" -> DohReply("DNS_OK", addresses = listOf("160.79.104.10"), elapsedMs = 5)
            profile.plain || encryptedWorks -> DohReply("DNS_OK", addresses = listOf("104.37.186.122"), elapsedMs = if (profile.plain) 20 else 60)
            else -> DohReply("TIMEOUT")
        }
        override suspend fun handshake(profile: ProfileSpec, serverIp: String, timeoutMs: Int) =
            if (profile.plain || encryptedWorks) TlsProbeResult(true, 10, 10) else TlsProbeResult(false, error = "TIMEOUT")
        override suspend fun answerTls(ip: String, sniHost: String, timeoutMs: Int): TlsProbeResult {
            synchronized(probed) { probed.add(ip) }
            return TlsProbeResult(true, 10, 10)
        }
    }

    @OptIn(ExperimentalCoroutinesApi::class)
    @Test
    fun ipServerWinsOnlyWithoutEncryptedOnesAndRealClaudeIsNeverContacted() = runTest {
        val doh = ProfileSpec(id = "enc", template = "https://enc.example/dns-query", servers = listOf("91.218.247.249"))
        val list = listOf(IpServers.specFor("ip:9.9.9.9")!!, IpServers.specFor("ip:85.209.148.147")!!, doh)
        for ((works, expected) in listOf(true to "enc", false to "ip:85.209.148.147")) {
            val fake = Fake(works)
            val run = BenchmarkEngine(fake, UnconfinedTestDispatcher(testScheduler))
                .runBenchmark(list, listOf("claude.ai"), "t", BenchOptions(attempts = 2, attemptGapMs = 0)).last().completedRun!!
            assertEquals(expected, run.winnerId)
            assertFalse(run.results.first { it.id == "ip:9.9.9.9" }.canSelect)
            assertTrue(fake.probed.isNotEmpty() && fake.probed.none(AddressPolicy::isAnthropicOwn))
        }
    }
}
