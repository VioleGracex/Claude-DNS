package com.aidns.android

import com.aidns.android.core.ProfileSpec
import com.aidns.android.net.BenchOptions
import com.aidns.android.net.BenchmarkEngine
import com.aidns.android.net.DohReply
import com.aidns.android.net.DohTransport
import com.aidns.android.net.TlsProbeResult
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.last
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class BenchmarkEngineTest {
    @OptIn(ExperimentalCoroutinesApi::class)
    @Test
    fun ranksGoodProviderFirstAndRejectsBogusAnswers() = runTest {
        val good = ProfileSpec(
            id = "good.dns",
            slot = "P1",
            template = "https://good.dns/dns-query",
            servers = listOf("91.218.247.249")
        )
        val bogus = ProfileSpec(
            id = "bogus.dns",
            slot = "P2",
            template = "https://bogus.dns/dns-query",
            servers = listOf("179.254.166.171")
        )
        val dead = ProfileSpec(
            id = "dead.dns",
            slot = "P3",
            template = "https://dead.dns/dns-query",
            servers = listOf("153.80.200.170")
        )

        val fakeTransport = object : DohTransport {
            override suspend fun queryWire(
                profile: ProfileSpec,
                serverIp: String,
                dnsWireQuery: ByteArray,
                timeoutMs: Int
            ): DohReply = when (profile.id) {
                "good.dns" -> DohReply("DNS_OK", addresses = listOf("91.218.247.249"), elapsedMs = 45)
                "bogus.dns" -> DohReply("DNS_OK", addresses = listOf("198.18.0.10"), elapsedMs = 20)
                else -> DohReply("TIMEOUT", elapsedMs = 2500)
            }

            override suspend fun handshake(profile: ProfileSpec, serverIp: String, timeoutMs: Int): TlsProbeResult =
                if (profile.id == "dead.dns") TlsProbeResult(false, error = "TIMEOUT")
                else TlsProbeResult(true, connectMs = 15, handshakeMs = 30, protocol = "TLSv1.3")

            override suspend fun answerTls(ip: String, sniHost: String, timeoutMs: Int): TlsProbeResult =
                if (ip == "91.218.247.249") TlsProbeResult(true, connectMs = 12, handshakeMs = 25, protocol = "TLSv1.3")
                else TlsProbeResult(false, error = "BOGUS")
        }

        val engine = BenchmarkEngine(fakeTransport, UnconfinedTestDispatcher(testScheduler))
        val event = engine.runBenchmark(
            profiles = listOf(dead, bogus, good),
            targets = listOf("api.anthropic.com", "claude.ai"),
            catalogVersion = "test",
            options = BenchOptions(attempts = 3, attemptGapMs = 0)
        ).last()

        val summary = event.completedRun!!
        assertEquals("good.dns", summary.winnerId)
        val goodRes = summary.results.first { it.id == "good.dns" }
        val bogusRes = summary.results.first { it.id == "bogus.dns" }
        val deadRes = summary.results.first { it.id == "dead.dns" }

        assertEquals("Good", goodRes.verdict)
        assertTrue(goodRes.canSelect)
        assertTrue(goodRes.best)

        assertTrue(bogusRes.bogusAnswer)
        assertFalse(bogusRes.canSelect)

        assertEquals("Dead", deadRes.verdict)
        assertFalse(deadRes.canSelect)
    }
}
