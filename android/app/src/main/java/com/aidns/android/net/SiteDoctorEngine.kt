package com.aidns.android.net

import com.aidns.android.core.AddressPolicy
import com.aidns.android.core.AnswerSanity
import com.aidns.android.core.DomainRuleEngine
import com.aidns.android.core.ProfileSpec
import com.aidns.android.core.RouteDecision
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.OkHttpClient
import okhttp3.Request
import java.io.IOException
import java.net.ConnectException
import java.net.Inet4Address
import java.net.InetAddress
import java.net.SocketException
import java.net.SocketTimeoutException
import java.net.URI
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLException

data class DoctorStep(
    val id: String,
    val title: String,
    val tone: String, // "good", "warn", "danger", "info", "muted"
    val summary: String,
    val details: List<String> = emptyList()
)

data class SiteDoctorResult(
    val host: String,
    val verdict: String,
    val tone: String,
    val summary: String,
    val routedByBridge: Boolean,
    val steps: List<DoctorStep>,
    val elapsedMs: Long
)

/**
 * Port of Windows SiteDoctor.cs: read-only 4-layer diagnosis for any domain/URL on Android:
 * 1. Routing rule check (Bridge / Custom / System)
 * 2. Active Bridge or device DNS lookup
 * 3. Public 1.1.1.1 DoH comparison
 * 4. Direct HTTPS/TLS probe (detecting timeouts, TLS failures, TCP resets / DPI, HTTP 451)
 */
class SiteDoctorEngine(
    private val dohTransport: DohTransport
) {
    private val json = Json { ignoreUnknownKeys = true }

    fun normalizeHost(input: String): String {
        val trimmed = input.trim()
        if (trimmed.isEmpty()) return ""
        val withScheme = if ("://" in trimmed) trimmed else "https://$trimmed"
        val uri = runCatching { URI(withScheme) }.getOrNull() ?: return ""
        return uri.host?.lowercase()?.trimEnd('.') ?: ""
    }

    suspend fun checkSite(
        rawInput: String,
        ruleEngine: DomainRuleEngine,
        activeProfile: ProfileSpec,
        bridgeActive: Boolean,
        english: Boolean
    ): SiteDoctorResult = withContext(Dispatchers.IO) {
        val start = System.currentTimeMillis()
        val host = normalizeHost(rawInput)
        if (host.isEmpty()) {
            return@withContext SiteDoctorResult(
                host = "",
                verdict = if (english) "Enter a site" else "Введите сайт",
                tone = "warn",
                summary = if (english) "Type a domain or URL, e.g. claude.ai" else "Введите домен или URL, например claude.ai",
                routedByBridge = false,
                steps = emptyList(),
                elapsedMs = 0
            )
        }

        val steps = ArrayList<DoctorStep>(4)
        val decision = ruleEngine.decide(host)
        val routed = bridgeActive && decision is RouteDecision.UseBridgeDoH

        // Step 1: Routing Rule
        val step1 = when (decision) {
            is RouteDecision.UseBridgeDoH -> DoctorStep(
                id = "rule",
                title = if (english) "1. Routing rule" else "1. Правило маршрута",
                tone = if (bridgeActive) "good" else "info",
                summary = if (bridgeActive) {
                    if (english) "Routed through ${activeProfile.id} (${decision.matchedRule})"
                    else "Идёт через ${activeProfile.id} (${decision.matchedRule})"
                } else {
                    if (english) "Covered by ${decision.matchedRule} (Bridge is currently OFF)"
                    else "Попадает под ${decision.matchedRule} (Мост сейчас выключен)"
                },
                details = listOf("Service: ${decision.service.id}", "Rule: ${decision.matchedRule}")
            )
            is RouteDecision.UseCustomDns -> DoctorStep(
                id = "rule",
                title = if (english) "1. Routing rule" else "1. Правило маршрута",
                tone = "info",
                summary = if (english) "Service override DNS (${decision.servers.joinToString(", ")})"
                else "Свой DNS сервиса (${decision.servers.joinToString(", ")})",
                details = listOf("Rule: ${decision.matchedRule}")
            )
            is RouteDecision.UseSystemDns -> DoctorStep(
                id = "rule",
                title = if (english) "1. Routing rule" else "1. Правило маршрута",
                tone = "muted",
                summary = if (english) "Direct / System DNS (${decision.reason})"
                else "Прямой / системный DNS (${decision.reason})"
            )
        }
        steps.add(step1)

        // Step 2: Smart DNS / System DNS
        var resolvedIps: List<String> = emptyList()
        var smartDnsUsed = false
        val step2 = if (decision is RouteDecision.UseBridgeDoH && activeProfile.servers.isNotEmpty()) {
            smartDnsUsed = true
            val q = DnsWireCodec.buildQuery(host, DnsWireCodec.TYPE_A, 0x444F)
            val reply = dohTransport.queryWire(activeProfile, activeProfile.servers.first(), q, 3000)
            resolvedIps = reply.addresses
            val bogus = resolvedIps.any { AnswerSanity.isBogus(it) || !AddressPolicy.isProtectedDestination(it) }
            when {
                reply.code != "DNS_OK" -> DoctorStep(
                    id = "dns",
                    title = if (english) "2. Smart DNS (${activeProfile.id})" else "2. Smart DNS (${activeProfile.id})",
                    tone = "danger",
                    summary = "${reply.code}: ${reply.error}",
                    details = listOf("Pin: ${activeProfile.servers.first()}", "Latency: ${reply.elapsedMs} ms")
                )
                resolvedIps.isEmpty() -> DoctorStep(
                    id = "dns",
                    title = if (english) "2. Smart DNS (${activeProfile.id})" else "2. Smart DNS (${activeProfile.id})",
                    tone = "warn",
                    summary = if (english) "No IPv4 answers returned" else "Нет IPv4-ответов",
                    details = listOf("Latency: ${reply.elapsedMs} ms")
                )
                bogus -> DoctorStep(
                    id = "dns",
                    title = if (english) "2. Smart DNS (${activeProfile.id})" else "2. Smart DNS (${activeProfile.id})",
                    tone = "danger",
                    summary = if (english) "Bogus / private IP returned (${resolvedIps.joinToString(", ")})"
                    else "Вернулся приватный/фиктивный IP (${resolvedIps.joinToString(", ")})",
                    details = listOf("Latency: ${reply.elapsedMs} ms")
                )
                else -> DoctorStep(
                    id = "dns",
                    title = if (english) "2. Smart DNS (${activeProfile.id})" else "2. Smart DNS (${activeProfile.id})",
                    tone = "good",
                    summary = "${resolvedIps.joinToString(", ")} (${reply.elapsedMs} ms)",
                    details = listOf("Pin: ${activeProfile.servers.first()}")
                )
            }
        } else {
            val sysAddrs = runCatching {
                InetAddress.getAllByName(host)
                    .filterIsInstance<Inet4Address>()
                    .mapNotNull { it.hostAddress }
                    .distinct()
            }.getOrDefault(emptyList())
            resolvedIps = sysAddrs
            DoctorStep(
                id = "dns",
                title = if (english) "2. Device DNS" else "2. DNS устройства",
                tone = if (sysAddrs.isNotEmpty()) "good" else "danger",
                summary = if (sysAddrs.isNotEmpty()) sysAddrs.joinToString(", ")
                else (if (english) "Failed to resolve" else "Не удалось разрешить имя")
            )
        }
        steps.add(step2)

        // Step 3: Public 1.1.1.1 DoH comparison
        val publicIps = fetchPublicDohIps(host)
        val sameAsPublic = resolvedIps.isNotEmpty() && publicIps.isNotEmpty() &&
            resolvedIps.toSet() == publicIps.toSet()
        val step3 = DoctorStep(
            id = "public_doh",
            title = if (english) "3. Public DoH (1.1.1.1)" else "3. Публичный DoH (1.1.1.1)",
            tone = if (publicIps.isEmpty()) "muted" else "info",
            summary = when {
                publicIps.isEmpty() -> if (english) "1.1.1.1 unreachable or no answer" else "1.1.1.1 недоступен или нет ответа"
                smartDnsUsed && sameAsPublic -> if (english) "Matches real IP (${publicIps.joinToString(", ")}) — profile did not proxy"
                else "Совпадает с реальным IP (${publicIps.joinToString(", ")}) — профиль не проксирует"
                smartDnsUsed -> if (english) "Differs from public IP (${publicIps.joinToString(", ")}) — SNI proxy active"
                else "Отличается от публичного IP (${publicIps.joinToString(", ")}) — SNI-прокси активен"
                else -> publicIps.joinToString(", ")
            }
        )
        steps.add(step3)

        // Step 4: HTTPS / TLS reachability
        val targetIp = resolvedIps.firstOrNull()
        // Anthropic's own address means Claude was not unblocked: do not knock on it from here.
        val notUnblocked = AddressPolicy.isAnthropicOwn(targetIp)
        val tlsCheck = if (targetIp != null && !notUnblocked) dohTransport.answerTls(targetIp, host, 4500) else null
        val httpCheck = if (notUnblocked) {
            HttpProbe(ok = false, error = if (english) "Not contacted: this is Anthropic's own address, Claude is not unblocked"
            else "Запрос не отправлен: это собственный адрес Anthropic, Claude не разблокирован")
        } else probeHttps(host, targetIp)
        val step4 = when {
            targetIp == null -> DoctorStep(
                id = "https",
                title = if (english) "4. HTTPS / TLS check" else "4. Проверка HTTPS / TLS",
                tone = "danger",
                summary = if (english) "Skipped — no IP address resolved" else "Пропущено — нет IP-адреса"
            )
            httpCheck.ok -> DoctorStep(
                id = "https",
                title = if (english) "4. HTTPS / TLS check" else "4. Проверка HTTPS / TLS",
                tone = "good",
                summary = "HTTP ${httpCheck.status} (${httpCheck.ms} ms)",
                details = listOfNotNull(
                    tlsCheck?.takeIf { it.ok }?.let { "TLS ${it.protocol}, handshake ${it.handshakeMs} ms" },
                    "Target IP: $targetIp"
                )
            )
            else -> DoctorStep(
                id = "https",
                title = if (english) "4. HTTPS / TLS check" else "4. Проверка HTTPS / TLS",
                tone = "danger",
                summary = httpCheck.error,
                details = listOfNotNull(
                    tlsCheck?.takeIf { !it.ok }?.let { "TLS probe: ${it.error}" },
                    "Target IP: $targetIp"
                )
            )
        }
        steps.add(step4)

        val (verdict, tone, summary) = when {
            notUnblocked -> Triple(
                if (english) "Claude is not unblocked" else "Claude не разблокирован",
                "warn",
                if (bridgeActive) (if (english) "This server does not open Claude. Choose another one." else "Этот сервер не открывает Claude. Выберите другой.")
                else (if (english) "Turn AI DNS on and check again." else "Включите AI DNS и проверьте снова.")
            )
            httpCheck.ok && smartDnsUsed && sameAsPublic -> Triple(
                if (english) "Direct IP (not proxied)" else "Прямой IP (без прокси)",
                "warn",
                if (english) "HTTPS answered, but ${activeProfile.id} returned the real IP instead of an SNI proxy."
                else "HTTPS ответил, но ${activeProfile.id} вернул прямой IP вместо SNI-прокси."
            )
            httpCheck.ok -> Triple(
                if (english) "Site reachable" else "Сайт доступен",
                "good",
                if (english) "DNS, TLS certificate, and HTTPS all succeeded (${httpCheck.ms} ms)."
                else "DNS, TLS-сертификат и HTTPS работают (${httpCheck.ms} мс)."
            )
            else -> Triple(
                if (english) "Connection blocked or failing" else "Соединение заблокировано или не работает",
                "danger",
                httpCheck.error.ifBlank { if (english) "HTTPS probe failed" else "Ошибка HTTPS" }
            )
        }

        SiteDoctorResult(
            host = host,
            verdict = verdict,
            tone = tone,
            summary = summary,
            routedByBridge = routed,
            steps = steps,
            elapsedMs = (System.currentTimeMillis() - start).coerceAtLeast(1)
        )
    }

    private fun fetchPublicDohIps(host: String): List<String> {
        val client = OkHttpClient.Builder()
            .connectTimeout(4, TimeUnit.SECONDS)
            .readTimeout(5, TimeUnit.SECONDS)
            .build()
        return runCatching {
            val url = "https://1.1.1.1/dns-query?name=${java.net.URLEncoder.encode(host, "UTF-8")}&type=A"
            val req = Request.Builder().url(url).header("Accept", "application/dns-json").build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return emptyList()
                val body = resp.body?.string() ?: return emptyList()
                val arr = json.parseToJsonElement(body).jsonObject["Answer"]?.jsonArray ?: return emptyList()
                arr.mapNotNull { el ->
                    val obj = el.jsonObject
                    if (obj["type"]?.jsonPrimitive?.content == "1") {
                        obj["data"]?.jsonPrimitive?.content?.takeIf { AddressPolicy.isIpLiteral(it) }
                    } else null
                }
            }
        }.getOrDefault(emptyList())
    }

    private data class HttpProbe(val ok: Boolean, val status: Int = 0, val ms: Long = 0, val error: String = "")

    private fun probeHttps(host: String, pinnedIp: String?): HttpProbe {
        val t0 = System.currentTimeMillis()
        val addr = pinnedIp?.let { AddressPolicy.parseNumeric(it) }
        val builder = OkHttpClient.Builder()
            .connectTimeout(5, TimeUnit.SECONDS)
            .readTimeout(6, TimeUnit.SECONDS)
            .followRedirects(false)
        if (addr != null) {
            builder.dns(object : okhttp3.Dns {
                override fun lookup(hostname: String): List<InetAddress> =
                    if (hostname.equals(host, ignoreCase = true)) listOf(addr)
                    else okhttp3.Dns.SYSTEM.lookup(hostname)
            })
        }
        val client = builder.build()
        return try {
            val req = Request.Builder()
                .url("https://$host/")
                .header("User-Agent", "AiDns-Android-Doctor/${com.aidns.android.BuildConfig.VERSION_NAME}")
                .build()
            client.newCall(req).execute().use { resp ->
                val ms = (System.currentTimeMillis() - t0).coerceAtLeast(1)
                if (resp.code == 451) {
                    HttpProbe(ok = false, status = 451, ms = ms, error = "HTTP 451 (blocked for legal reasons)")
                } else {
                    HttpProbe(ok = true, status = resp.code, ms = ms)
                }
            }
        } catch (e: Exception) {
            val ms = (System.currentTimeMillis() - t0).coerceAtLeast(1)
            HttpProbe(ok = false, ms = ms, error = describeNetworkError(e))
        }
    }

    private fun describeNetworkError(e: Exception): String = when (e) {
        is SocketTimeoutException -> "Timed out"
        is ConnectException -> "Connection refused"
        is SSLException -> "TLS handshake failed (${e.message ?: "SSL error"})"
        is SocketException -> if ("reset" in (e.message ?: "").lowercase()) {
            "Connection reset (typical of DPI/ISP blocking)"
        } else {
            e.message ?: "Socket error"
        }
        is IOException -> e.message ?: "Connection dropped"
        else -> e.message ?: e.javaClass.simpleName
    }
}
