package com.aidns.android.net

import android.content.Context
import com.aidns.android.core.ProfileCatalog
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.OkHttpClient
import okhttp3.Request
import java.io.File
import java.net.URI
import java.util.concurrent.TimeUnit

@Serializable
data class LiveCatalogEntry(
    val provider: String = "",
    val name: String = "",
    val protocol: String = "",
    val url: String = "",
    val status: String = "",
    val reach: String = "",
    val matchingProfileId: String = ""
)

@Serializable
data class LiveCatalogSnapshot(
    val fetchedAtMs: Long = 0L,
    val error: String = "",
    val entries: List<LiveCatalogEntry> = emptyList()
)

/**
 * Port of Windows LiveCatalog.cs: read-only status metadata from shurshick/SmartDNS_Manager.
 * Labels built-in profiles with community reachability without modifying pinned IPs.
 */
object LiveCatalogClient {
    private val urls = listOf(
        "https://raw.githubusercontent.com/shurshick/SmartDNS_Manager/main/manager/dns-ai/providers.json",
        "https://cdn.jsdelivr.net/gh/shurshick/SmartDNS_Manager@main/manager/dns-ai/providers.json"
    )
    private const val STALE_MS = 6L * 60L * 60L * 1000L
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    private fun cacheFile(context: Context): File = File(context.cacheDir, "smartdns-catalog.json")

    fun loadCached(context: Context): LiveCatalogSnapshot? {
        val file = cacheFile(context)
        if (!file.exists()) return null
        return runCatching { json.decodeFromString<LiveCatalogSnapshot>(file.readText()) }.getOrNull()
    }

    fun isStale(snapshot: LiveCatalogSnapshot?): Boolean =
        snapshot == null || (System.currentTimeMillis() - snapshot.fetchedAtMs) >= STALE_MS

    suspend fun refresh(context: Context, catalog: ProfileCatalog): LiveCatalogSnapshot =
        withContext(Dispatchers.IO) {
            val client = OkHttpClient.Builder()
                .connectTimeout(10, TimeUnit.SECONDS)
                .readTimeout(12, TimeUnit.SECONDS)
                .build()

            var body: String? = null
            var lastErr = ""
            for (u in urls) {
                try {
                    val req = Request.Builder().url(u).header("User-Agent", "AiDns-Android/2.1.5").build()
                    client.newCall(req).execute().use { resp ->
                        if (resp.isSuccessful) {
                            val text = resp.body?.string()
                            if (!text.isNullOrBlank() && text.length < 2_000_000) {
                                body = text
                            }
                        } else {
                            lastErr = "HTTP ${resp.code}"
                        }
                    }
                    if (body != null) break
                } catch (e: Exception) {
                    lastErr = e.message ?: "network error"
                }
            }

            if (body == null) {
                return@withContext LiveCatalogSnapshot(
                    fetchedAtMs = System.currentTimeMillis(),
                    error = lastErr.ifBlank { "Download failed" }
                )
            }

            val oursMap = catalog.profiles.associateBy { keyOf(it.template) }.filterKeys { it.isNotEmpty() }
            val parsed = ArrayList<LiveCatalogEntry>()

            try {
                val root = json.parseToJsonElement(body!!).jsonObject
                val providers = root["providers"]?.jsonArray ?: return@withContext LiveCatalogSnapshot(
                    fetchedAtMs = System.currentTimeMillis(),
                    error = "Missing providers array"
                )
                for (pEl in providers) {
                    val pObj = pEl.jsonObject
                    if (pObj["enabled"]?.jsonPrimitive?.content == "false") continue
                    val pid = pObj["id"]?.jsonPrimitive?.content ?: ""
                    val pname = pObj["name"]?.jsonPrimitive?.content ?: ""
                    val endpoints = pObj["endpoints"]?.jsonArray ?: continue
                    for (epEl in endpoints) {
                        val ep = epEl.jsonObject
                        val epUrl = ep["url"]?.jsonPrimitive?.content ?: continue
                        val proto = ep["protocol"]?.jsonPrimitive?.content ?: ""
                        val status = ep["status"]?.jsonPrimitive?.content ?: ""
                        val reach = ep["reachability"]?.jsonPrimitive?.content ?: ""
                        val matchId = if (proto == "doh") oursMap[keyOf(epUrl)]?.id ?: "" else ""
                        parsed.add(
                            LiveCatalogEntry(
                                provider = pid.take(40),
                                name = pname.take(60),
                                protocol = proto.take(8),
                                url = epUrl.take(200),
                                status = status.take(20),
                                reach = reach.take(20),
                                matchingProfileId = matchId
                            )
                        )
                    }
                }
            } catch (e: Exception) {
                return@withContext LiveCatalogSnapshot(
                    fetchedAtMs = System.currentTimeMillis(),
                    error = e.message ?: "Parse error"
                )
            }

            val snap = LiveCatalogSnapshot(
                fetchedAtMs = System.currentTimeMillis(),
                entries = parsed
            )
            runCatching { cacheFile(context).writeText(json.encodeToString(snap)) }
            snap
        }

    private fun keyOf(url: String): String {
        val uri = runCatching { URI(url) }.getOrNull() ?: return ""
        if (!uri.scheme.equals("https", ignoreCase = true) || uri.host.isNullOrBlank()) return ""
        val portPart = if (uri.port > 0 && uri.port != 443) ":${uri.port}" else ""
        return "${uri.host.lowercase()}$portPart${uri.path.trimEnd('/')}"
    }
}
