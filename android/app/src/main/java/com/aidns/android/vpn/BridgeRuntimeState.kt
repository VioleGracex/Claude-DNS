package com.aidns.android.vpn

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

enum class BridgeConnectionState {
    DISCONNECTED,
    CONNECTING,
    CONNECTED,
    ERROR
}

enum class QueryRouteKind {
    BRIDGE_DOH,
    CUSTOM_DNS,
    SYSTEM_DNS,
    CACHE_HIT,
    BLOCKED_BOGUS
}

data class DnsQueryLogEntry(
    val id: Long,
    val timeText: String,
    val domain: String,
    val qtype: String,
    val route: QueryRouteKind,
    val resolverLabel: String,
    val answerSummary: String,
    val latencyMs: Long
)

data class BridgeRuntimeStatus(
    val state: BridgeConnectionState = BridgeConnectionState.DISCONNECTED,
    val activeProfileId: String = "",
    val activeProfileHost: String = "",
    val routedQueries: Long = 0L,
    val bypassedQueries: Long = 0L,
    val cacheHits: Long = 0L,
    val lastError: String = ""
)

object BridgeRuntimeState {
    private const val MAX_LOG_ENTRIES = 200
    private var nextId = 1L

    private val _status = MutableStateFlow(BridgeRuntimeStatus())
    val status: StateFlow<BridgeRuntimeStatus> = _status.asStateFlow()

    private val _logs = MutableStateFlow<List<DnsQueryLogEntry>>(emptyList())
    val logs: StateFlow<List<DnsQueryLogEntry>> = _logs.asStateFlow()

    private val timeFmt = SimpleDateFormat("HH:mm:ss", Locale.US)

    fun updateStatus(transform: (BridgeRuntimeStatus) -> BridgeRuntimeStatus) {
        _status.update(transform)
    }

    fun recordQuery(
        domain: String,
        qtype: Int,
        route: QueryRouteKind,
        resolverLabel: String,
        answerSummary: String,
        latencyMs: Long
    ) {
        val typeLabel = when (qtype) {
            1 -> "A"
            28 -> "AAAA"
            65 -> "HTTPS"
            else -> "T$qtype"
        }
        val entry = DnsQueryLogEntry(
            id = synchronized(this) { nextId++ },
            timeText = synchronized(timeFmt) { timeFmt.format(Date()) },
            domain = domain,
            qtype = typeLabel,
            route = route,
            resolverLabel = resolverLabel,
            answerSummary = answerSummary,
            latencyMs = latencyMs
        )
        _logs.update { current ->
            val updated = ArrayList<DnsQueryLogEntry>(minOf(current.size + 1, MAX_LOG_ENTRIES))
            updated.add(entry)
            for (i in 0 until minOf(current.size, MAX_LOG_ENTRIES - 1)) {
                updated.add(current[i])
            }
            updated
        }
    }

    fun clearLogs() {
        _logs.value = emptyList()
    }
}
