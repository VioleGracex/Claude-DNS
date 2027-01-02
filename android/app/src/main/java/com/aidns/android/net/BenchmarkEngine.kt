package com.aidns.android.net

import com.aidns.android.core.AddressPolicy
import com.aidns.android.core.AnswerSanity
import com.aidns.android.core.ProfileSpec
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.channelFlow
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withTimeoutOrNull
import java.util.concurrent.atomic.AtomicInteger
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.roundToLong

data class BenchOptions(
    val attempts: Int = 5,
    val requestTimeoutMs: Int = 2500,
    val retryTimeoutMs: Int = 1200,
    val totalBudgetMs: Long = 16_000L,
    val maxParallel: Int = 4,
    val attemptGapMs: Long = 80L
)

data class DomainBenchResult(
    val host: String,
    val ok: Int,
    val total: Int,
    val resolved: Boolean,
    val tlsOk: Boolean,
    val answers: Int,
    val reachable: Int,
    val error: String = ""
)

data class ProfileBenchResult(
    val id: String,
    val slot: String,
    val template: String,
    val servers: List<String>,
    val reserve: Boolean,
    val experimental: Boolean,
    val custom: Boolean,
    val attempts: Int,
    val successes: Int,
    val availability: Double,
    val medianMs: Long = -1,
    val p95Ms: Long = -1,
    val iqrMs: Long = -1,
    val tlsMs: Long = -1,
    val stability: Double = 0.0,
    val reach: Double = 0.0,
    val domains: List<DomainBenchResult> = emptyList(),
    val domainsOk: Boolean = false,
    val alive: Boolean = false,
    val selectable: Boolean = false,
    val recommendable: Boolean = false,
    val bogusAnswer: Boolean = false,
    val truncated: Boolean = false,
    val verdict: String = "Pending",
    val score: Int = 0,
    val rank: Int = 0,
    val best: Boolean = false,
    val final: Boolean = false,
    val detail: String = ""
) {
    val canSelect: Boolean
        get() = final && !truncated && !bogusAnswer && selectable && attempts > 0 &&
            successes in 1..attempts && medianMs >= 0 && domainsOk
}

data class BenchRunSummary(
    val catalogVersion: String,
    val targets: List<String>,
    val durationMs: Long,
    val winnerId: String?,
    val results: List<ProfileBenchResult>,
    val truncated: Boolean,
    val cancelled: Boolean
)

data class BenchProgressEvent(
    val doneProfiles: Int,
    val totalProfiles: Int,
    val latestResult: ProfileBenchResult? = null,
    val completedRun: BenchRunSummary? = null
)

/**
 * Port of Windows Benchmark.cs: benchmarks DoH latency, answer sanity (rejects private/bogus IPs),
 * answer stability, and TLS handshake reachability to returned SNI proxy IPs.
 */
class BenchmarkEngine(
    private val transport: DohTransport,
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO
) {

    fun runBenchmark(
        profiles: List<ProfileSpec>,
        targets: List<String>,
        catalogVersion: String,
        options: BenchOptions = BenchOptions()
    ): Flow<BenchProgressEvent> = channelFlow {
        val startMs = System.currentTimeMillis()
        val orderedSpecs = profiles.sortedWith(compareBy<ProfileSpec> { it.custom }.thenBy { it.reserve })
        val total = orderedSpecs.size
        val doneCount = AtomicInteger(0)
        val semaphore = Semaphore(options.maxParallel.coerceAtLeast(1))
        val resultsLock = Any()
        val results = ArrayList<ProfileBenchResult>(total)
        var timedOut = false
        var wasCancelled = false

        try {
            val completed = withTimeoutOrNull(options.totalBudgetMs) {
                coroutineScope {
                    orderedSpecs.map { spec ->
                        async(ioDispatcher) {
                            semaphore.withPermit {
                                val res = measureProfile(spec, targets, options)
                                synchronized(resultsLock) { results.add(res) }
                                val done = doneCount.incrementAndGet()
                                trySend(BenchProgressEvent(done, total, latestResult = res))
                                res
                            }
                        }
                    }.awaitAll()
                }
                true
            }
            if (completed == null) {
                timedOut = true
            }
        } catch (e: CancellationException) {
            wasCancelled = true
            throw e
        }

        // Fill in unmeasured specs if budget expired early
        val measuredIds = synchronized(resultsLock) { results.map { it.id }.toSet() }
        for (spec in orderedSpecs) {
            if (spec.id !in measuredIds) {
                synchronized(resultsLock) {
                    results.add(
                        ProfileBenchResult(
                            id = spec.id,
                            slot = spec.slot,
                            template = spec.template,
                            servers = spec.servers,
                            reserve = spec.reserve,
                            experimental = spec.experimental,
                            custom = spec.custom,
                            attempts = 0,
                            successes = 0,
                            availability = 0.0,
                            truncated = true,
                            verdict = "NotMeasured",
                            final = true,
                            detail = "time budget exhausted"
                        )
                    )
                }
            }
        }

        val ranked = rank(synchronized(resultsLock) { results.toList() })
        // Encrypted servers win; a server used by IP is taken only when none of them works.
        val winner = (ranked.firstOrNull { it.best } ?: ranked.firstOrNull { it.canSelect })?.id
        val summary = BenchRunSummary(
            catalogVersion = catalogVersion,
            targets = targets,
            durationMs = (System.currentTimeMillis() - startMs).coerceAtLeast(1),
            winnerId = winner,
            results = ranked,
            truncated = timedOut,
            cancelled = wasCancelled
        )
        send(BenchProgressEvent(ranked.size, total, completedRun = summary))
    }

    suspend fun measureProfile(
        spec: ProfileSpec,
        targets: List<String>,
        options: BenchOptions
    ): ProfileBenchResult {
        val pins = spec.servers.filter { AddressPolicy.isProviderAddress(it) }.distinct()
        if (pins.isEmpty() || (spec.host.isBlank() && !spec.plain) || targets.isEmpty()) {
            return ProfileBenchResult(
                id = spec.id,
                slot = spec.slot,
                template = spec.template,
                servers = spec.servers,
                reserve = spec.reserve,
                experimental = spec.experimental,
                custom = spec.custom,
                attempts = 0,
                successes = 0,
                availability = 0.0,
                verdict = "NotMeasured",
                final = true,
                detail = "INVALID_CONFIG"
            )
        }

        val latencies = ArrayList<Long>()
        val tlsTimes = ArrayList<Long>()
        val answerSets = targets.associateWith { ArrayList<String>() }
        val domOk = targets.associateWith { 0 }.toMutableMap()
        val domTotal = targets.associateWith { 0 }.toMutableMap()
        val domErrors = HashMap<String, String>()

        var attempts = 0
        var successes = 0
        var queryAttempts = 0
        var querySuccesses = 0
        var anyQuery = false
        var bogus = false
        var lastError = ""
        val rejectedPins = HashSet<String>()

        for (round in 0 until options.attempts) {
            val server = if (round < pins.size) {
                pins[round]
            } else {
                pins.firstOrNull { it !in rejectedPins } ?: break
            }
            if (server in rejectedPins) continue

            val roundTimeout = if (attempts > 0 && !anyQuery && tlsTimes.isEmpty()) {
                min(options.requestTimeoutMs, max(1, options.retryTimeoutMs))
            } else {
                options.requestTimeoutMs
            }

            var roundOk = true
            var roundAny = false
            var endpointDown = false

            coroutineScope {
                val hsDeferred = async { transport.handshake(spec, server, roundTimeout) }

                for ((idx, host) in targets.withIndex()) {
                    domTotal[host] = (domTotal[host] ?: 0) + 1
                    queryAttempts++

                    if (idx > 0 && endpointDown) {
                        roundOk = false
                        domErrors[host] = "SKIPPED_ENDPOINT_DOWN"
                        continue
                    }

                    val wireQuery = DnsWireCodec.buildQuery(host, DnsWireCodec.TYPE_A, (round + 1) * 100 + idx)
                    val reply = transport.queryWire(spec, server, wireQuery, roundTimeout)
                    val validPublic = reply.code == "DNS_OK" &&
                        reply.addresses.isNotEmpty() &&
                        reply.addresses.all { AddressPolicy.isProtectedDestination(it) }

                    if (validPublic) {
                        roundAny = true
                        anyQuery = true
                        querySuccesses++
                        domOk[host] = (domOk[host] ?: 0) + 1
                        latencies.add(reply.elapsedMs)
                        answerSets[host]?.add(reply.addresses.sorted().joinToString(","))
                    } else {
                        roundOk = false
                        val hasBogus = reply.code == "DNS_OK" && reply.addresses.any {
                            AnswerSanity.isBogus(it) || !AddressPolicy.isProtectedDestination(it)
                        }
                        val why = if (hasBogus) AnswerSanity.CODE else reply.code
                        if (hasBogus) bogus = true
                        lastError = why
                        domErrors[host] = why
                        if (why == "DOH_TLS_FAILURE" || why.startsWith("DOH_INVALID_HTTP_RESPONSE_")) {
                            rejectedPins.add(server)
                        }
                        if (idx == 0) {
                            val hsEarly = hsDeferred.await()
                            if (!hsEarly.ok) endpointDown = true
                        }
                    }
                }

                val hs = hsDeferred.await()
                if (hs.ok && hs.connectMs >= 0 && hs.handshakeMs >= 0) {
                    tlsTimes.add(hs.connectMs + hs.handshakeMs)
                } else if (lastError.isBlank()) {
                    lastError = hs.error.ifBlank { "TLS" }
                }
            }

            attempts++
            if (roundOk) successes++
            if (roundAny) anyQuery = true

            // Circuit breaker if every pin tried and nothing answered
            if (!anyQuery && tlsTimes.isEmpty() && round + 1 >= pins.size) break
            if (round < options.attempts - 1 && options.attemptGapMs > 0) {
                delay(options.attemptGapMs)
            }
        }

        // Probe TLS on modal proxy IP for each resolved target in parallel
        val domainResults = coroutineScope {
            targets.map { host ->
                async {
                    val okCount = domOk[host] ?: 0
                    val totCount = domTotal[host] ?: 0
                    val sets = answerSets[host].orEmpty()
                    if (sets.any { set -> set.split(',').any { AddressPolicy.isNotUnblocked(host, it) } }) {
                        // The server gave the service's own address: it is not unblocked, and nothing is sent there.
                        DomainBenchResult(
                            host = host,
                            ok = okCount,
                            total = totCount,
                            resolved = true,
                            tlsOk = false,
                            answers = 1,
                            reachable = 0,
                            error = "NOT_UNBLOCKED"
                        )
                    } else if (okCount > 0 && sets.isNotEmpty()) {
                        val modal = sets.groupingBy { it }.eachCount().maxByOrNull { it.value }?.key
                            ?.split(',')?.filter { it.isNotBlank() }?.take(4).orEmpty()
                        val checks = modal.map { ip ->
                            async { transport.answerTls(ip, host, options.requestTimeoutMs) }
                        }.awaitAll()
                        val reachable = checks.count { it.ok }
                        val err = if (reachable > 0) "" else checks.firstOrNull { it.error.isNotBlank() }?.error ?: "TLS"
                        DomainBenchResult(
                            host = host,
                            ok = okCount,
                            total = totCount,
                            resolved = true,
                            tlsOk = reachable > 0,
                            answers = modal.size,
                            reachable = reachable,
                            error = err
                        )
                    } else {
                        DomainBenchResult(
                            host = host,
                            ok = okCount,
                            total = totCount,
                            resolved = false,
                            tlsOk = false,
                            answers = 0,
                            reachable = 0,
                            error = domErrors[host] ?: "NO_ANSWER"
                        )
                    }
                }
            }.awaitAll()
        }

        return buildResult(
            spec = spec,
            pins = pins,
            attempts = attempts,
            successes = successes,
            queryAttempts = queryAttempts,
            querySuccesses = querySuccesses,
            latencies = latencies,
            tlsTimes = tlsTimes,
            answerSets = answerSets,
            domainResults = domainResults,
            anyQuery = anyQuery,
            bogus = bogus,
            lastError = lastError
        )
    }

    private fun buildResult(
        spec: ProfileSpec,
        pins: List<String>,
        attempts: Int,
        successes: Int,
        queryAttempts: Int,
        querySuccesses: Int,
        latencies: List<Long>,
        tlsTimes: List<Long>,
        answerSets: Map<String, List<String>>,
        domainResults: List<DomainBenchResult>,
        anyQuery: Boolean,
        bogus: Boolean,
        lastError: String
    ): ProfileBenchResult {
        if (attempts == 0) {
            return ProfileBenchResult(
                id = spec.id,
                slot = spec.slot,
                template = spec.template,
                servers = pins,
                reserve = spec.reserve,
                experimental = spec.experimental,
                custom = spec.custom,
                attempts = 0,
                successes = 0,
                availability = 0.0,
                verdict = "NotMeasured",
                final = true,
                detail = lastError.ifBlank { "not measured" }
            )
        }

        val availability = if (queryAttempts > 0) {
            ((querySuccesses.toDouble() / queryAttempts) * 1000.0).roundToInt() / 1000.0
        } else {
            ((successes.toDouble() / attempts) * 1000.0).roundToInt() / 1000.0
        }

        val sortedLat = latencies.sorted()
        val medianMs = percentile(sortedLat, 0.5)
        val p95Ms = percentile(sortedLat, 0.95)
        val iqrMs = if (sortedLat.size >= 8) {
            percentile(sortedLat, 0.75) - percentile(sortedLat, 0.25)
        } else -1L
        val tlsMs = percentile(tlsTimes.sorted(), 0.5)

        val stabilities = answerSets.values.filter { it.isNotEmpty() }.map { list ->
            val maxFreq = list.groupingBy { it }.eachCount().values.maxOrNull() ?: 0
            maxFreq.toDouble() / list.size
        }
        val stability = if (stabilities.isEmpty()) 0.0 else ((stabilities.average() * 1000.0).roundToInt() / 1000.0)

        val totalAnswers = domainResults.sumOf { it.answers }
        val totalReachable = domainResults.sumOf { it.reachable }
        val reach = if (totalAnswers == 0) 0.0 else ((totalReachable.toDouble() / totalAnswers) * 1000.0).roundToInt() / 1000.0
        val domainsOk = domainResults.isNotEmpty() && domainResults.all { it.resolved && it.tlsOk } && !bogus
        val passedDomains = domainResults.count { it.resolved && it.tlsOk }

        val blended = if (tlsMs >= 0) {
            0.45 * (if (medianMs < 0) 5000L else medianMs) +
                0.25 * (if (p95Ms < 0) 5000L else p95Ms) +
                0.30 * tlsMs
        } else {
            0.60 * (if (medianMs < 0) 5000L else medianMs) +
                0.40 * (if (p95Ms < 0) 5000L else p95Ms)
        }
        val latScore = (1.0 - (blended - 100.0) / 1400.0).coerceIn(0.0, 1.0)
        var rawScore = 55.0 * availability + 20.0 * stability + 25.0 * latScore

        val verdict = when {
            bogus -> "Incompatible"
            !anyQuery -> "Dead"
            domainResults.isNotEmpty() && passedDomains == 0 -> "Incompatible"
            !domainsOk -> "Partial"
            availability < 0.8 || stability < 0.7 || reach < REACH_THRESHOLD -> "Flaky"
            medianMs > 700 -> "Slow"
            else -> "Good"
        }

        if (!domainsOk) rawScore *= 0.4
        if (!anyQuery || bogus) rawScore = 0.0

        val selectable = !bogus && anyQuery && domainsOk &&
            availability >= 0.6 && stability >= 0.6 && reach >= REACH_THRESHOLD
        val recommendable = selectable && !spec.custom && !spec.plain && (!spec.experimental || verdict == "Good")

        val notes = ArrayList<String>()
        if (bogus) notes.add(AnswerSanity.CODE)
        for (d in domainResults) {
            if (!d.resolved || !d.tlsOk) {
                notes.add("${d.host.substringBefore('.')}: ${d.error.ifBlank { if (d.resolved) "TLS" else "no answer" }}")
            }
        }
        if (reach in 0.001..0.999) notes.add("reach ${(reach * 100).roundToInt()}%")
        if (lastError.isNotBlank() && availability < 1.0 && notes.none { lastError in it }) {
            notes.add(lastError)
        }

        return ProfileBenchResult(
            id = spec.id,
            slot = spec.slot,
            template = spec.template,
            servers = pins,
            reserve = spec.reserve,
            experimental = spec.experimental,
            custom = spec.custom,
            attempts = attempts,
            successes = successes,
            availability = availability,
            medianMs = medianMs,
            p95Ms = p95Ms,
            iqrMs = iqrMs,
            tlsMs = tlsMs,
            stability = stability,
            reach = reach,
            domains = domainResults,
            domainsOk = domainsOk,
            alive = anyQuery,
            selectable = selectable,
            recommendable = recommendable,
            bogusAnswer = bogus,
            verdict = verdict,
            score = rawScore.roundToInt(),
            final = true,
            detail = notes.joinToString("; ")
        )
    }

    companion object {
        const val REACH_THRESHOLD = 0.75

        fun percentile(sorted: List<Long>, p: Double): Long {
            if (sorted.isEmpty()) return -1L
            val idx = (ceil(p * sorted.size).toInt() - 1).coerceIn(0, sorted.lastIndex)
            return sorted[idx]
        }

        fun rank(results: List<ProfileBenchResult>): List<ProfileBenchResult> {
            fun domainFraction(r: ProfileBenchResult): Double =
                if (r.domains.isEmpty()) (if (r.domainsOk) 1.0 else 0.0)
                else r.domains.count { it.resolved && it.tlsOk }.toDouble() / r.domains.size

            fun effectiveLatency(r: ProfileBenchResult): Long = when {
                r.medianMs < 0 -> Long.MAX_VALUE
                r.tlsMs >= 0 -> (0.55 * r.medianMs + 0.45 * r.tlsMs).roundToLong()
                else -> r.medianMs
            }

            val ordered = results.sortedWith(
                compareByDescending<ProfileBenchResult> { it.canSelect && it.recommendable }
                    .thenByDescending { it.canSelect }
                    .thenByDescending { !it.custom && !it.experimental }
                    .thenByDescending { it.tlsMs >= 0 }
                    .thenByDescending { it.domainsOk }
                    .thenByDescending { domainFraction(it) }
                    .thenByDescending { it.reach }
                    .thenByDescending { it.alive }
                    .thenByDescending { it.verdict == "Good" }
                    .thenByDescending { (it.availability * 100).roundToInt() }
                    .thenByDescending { (it.stability * 100).roundToInt() }
                    .thenBy { effectiveLatency(it) }
                    .thenBy { if (it.medianMs < 0) Long.MAX_VALUE else it.medianMs }
                    .thenBy { if (it.p95Ms < 0) Long.MAX_VALUE else it.p95Ms }
                    .thenByDescending { it.score }
                    .thenBy { it.id.lowercase() }
            )

            return ordered.mapIndexed { index, r ->
                val isBest = index == 0 && r.canSelect && r.recommendable
                r.copy(rank = index + 1, best = isBest)
            }
        }
    }
}
