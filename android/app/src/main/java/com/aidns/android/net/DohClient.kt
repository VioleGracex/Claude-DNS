package com.aidns.android.net

import android.net.Network
import android.net.VpnService
import com.aidns.android.core.AddressPolicy
import com.aidns.android.core.ProfileSpec
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.Dns
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import javax.net.SocketFactory
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SNIHostName
import javax.net.ssl.SSLParameters
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory

data class DohReply(
    val code: String,
    val wireBytes: ByteArray? = null,
    val addresses: List<String> = emptyList(),
    val elapsedMs: Long = 0,
    val error: String = ""
)

data class TlsProbeResult(
    val ok: Boolean,
    val connectMs: Long = -1,
    val handshakeMs: Long = -1,
    val protocol: String = "",
    val error: String = ""
)

interface DohTransport {
    suspend fun queryWire(
        profile: ProfileSpec,
        serverIp: String,
        dnsWireQuery: ByteArray,
        timeoutMs: Int
    ): DohReply

    suspend fun handshake(
        profile: ProfileSpec,
        serverIp: String,
        timeoutMs: Int
    ): TlsProbeResult

    suspend fun answerTls(
        ip: String,
        sniHost: String,
        timeoutMs: Int
    ): TlsProbeResult
}

/**
 * RFC 8484 DoH transport using OkHttp with pinned server IPs (never leaking DoH host lookup to ISP DNS)
 * and strict TLS certificate/SNI verification. Profiles marked plain are asked over UDP port 53 instead.
 */
class OkHttpDohClient(
    private val vpnProtector: ((Socket) -> Boolean)? = null,
    private val underlyingNetworkProvider: (() -> Network?)? = null,
    private val udpProtector: ((DatagramSocket) -> Boolean)? = null
) : DohTransport {

    private fun queryPlain(serverIp: String, query: ByteArray, timeoutMs: Int): DohReply {
        val startNs = System.nanoTime()
        fun elapsed() = ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1)
        val addr = AddressPolicy.parseNumeric(serverIp)
            ?: return DohReply(code = "INVALID_CONFIG", error = "Invalid server IP")
        return try {
            DatagramSocket().use { sock ->
                udpProtector?.invoke(sock)
                runCatching { underlyingNetworkProvider?.invoke()?.bindSocket(sock) }
                val bytes = PlainDns.exchange(sock, InetSocketAddress(addr, 53), query, timeoutMs)
                    ?: return DohReply(code = "TIMEOUT", elapsedMs = elapsed(), error = "Timed out")
                PlainDns.toReply(bytes, elapsed())
            }
        } catch (e: IOException) {
            DohReply(code = "DNS_CONNECT_ERROR", elapsedMs = elapsed(), error = e.message ?: "IO error")
        }
    }

    private val clientPool = ConcurrentHashMap<String, OkHttpClient>()
    private val dnsMediaType = "application/dns-message".toMediaType()

    private fun protectedSocketFactory(): SocketFactory = object : SocketFactory() {
        override fun createSocket(): Socket = Socket().also(::protectAndBind)
        override fun createSocket(host: String?, port: Int): Socket =
            Socket().also { protectAndBind(it); it.connect(InetSocketAddress(host, port)) }
        override fun createSocket(host: String?, port: Int, localHost: InetAddress?, localPort: Int): Socket =
            Socket().also {
                protectAndBind(it)
                it.bind(InetSocketAddress(localHost, localPort))
                it.connect(InetSocketAddress(host, port))
            }
        override fun createSocket(host: InetAddress?, port: Int): Socket =
            Socket().also { protectAndBind(it); it.connect(InetSocketAddress(host, port)) }
        override fun createSocket(address: InetAddress?, port: Int, localAddress: InetAddress?, localPort: Int): Socket =
            Socket().also {
                protectAndBind(it)
                it.bind(InetSocketAddress(localAddress, localPort))
                it.connect(InetSocketAddress(address, port))
            }
    }

    private fun protectAndBind(socket: Socket) {
        vpnProtector?.invoke(socket)
        runCatching { underlyingNetworkProvider?.invoke()?.bindSocket(socket) }
    }

    private fun clientFor(serverIp: String, expectedHost: String, timeoutMs: Int): OkHttpClient {
        val key = "$serverIp|$expectedHost|$timeoutMs"
        return clientPool.getOrPut(key) {
            val pinnedAddr = AddressPolicy.parseNumeric(serverIp)
            val customDns = object : Dns {
                override fun lookup(hostname: String): List<InetAddress> =
                    if (hostname.equals(expectedHost, ignoreCase = true) && pinnedAddr != null) {
                        listOf(pinnedAddr)
                    } else {
                        Dns.SYSTEM.lookup(hostname)
                    }
            }
            OkHttpClient.Builder()
                .dns(customDns)
                .socketFactory(protectedSocketFactory())
                .protocols(listOf(Protocol.HTTP_2, Protocol.HTTP_1_1))
                .connectTimeout(timeoutMs.toLong(), TimeUnit.MILLISECONDS)
                .readTimeout(timeoutMs.toLong(), TimeUnit.MILLISECONDS)
                .writeTimeout(timeoutMs.toLong(), TimeUnit.MILLISECONDS)
                .callTimeout((timeoutMs + 400).toLong(), TimeUnit.MILLISECONDS)
                .retryOnConnectionFailure(false)
                .build()
        }
    }

    override suspend fun queryWire(
        profile: ProfileSpec,
        serverIp: String,
        dnsWireQuery: ByteArray,
        timeoutMs: Int
    ): DohReply = withContext(Dispatchers.IO) {
        if (profile.plain) return@withContext queryPlain(serverIp, dnsWireQuery, timeoutMs)
        val startNs = System.nanoTime()
        val host = profile.host
        if (host.isBlank()) {
            return@withContext DohReply(code = "INVALID_CONFIG", error = "Missing DoH host")
        }
        val client = clientFor(serverIp, host, timeoutMs)
        val req = Request.Builder()
            .url(profile.template)
            .header("Accept", "application/dns-message")
            .header("Content-Type", "application/dns-message")
            .post(dnsWireQuery.toRequestBody(dnsMediaType))
            .build()

        try {
            client.newCall(req).execute().use { resp ->
                val elapsed = ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1)
                if (!resp.isSuccessful) {
                    return@withContext DohReply(
                        code = "DOH_INVALID_HTTP_RESPONSE_${resp.code}",
                        elapsedMs = elapsed,
                        error = "HTTP ${resp.code}"
                    )
                }
                val bytes = resp.body?.bytes()
                if (bytes == null || bytes.size < 12) {
                    return@withContext DohReply(
                        code = "DNS_INVALID_RESPONSE",
                        elapsedMs = elapsed,
                        error = "Empty DNS body"
                    )
                }
                val answers = DnsWireCodec.extractAnswers(bytes)
                    .filter { it.type == DnsWireCodec.TYPE_A || it.type == DnsWireCodec.TYPE_AAAA }
                    .map { it.address }
                return@withContext DohReply(
                    code = "DNS_OK",
                    wireBytes = bytes,
                    addresses = answers,
                    elapsedMs = elapsed
                )
            }
        } catch (e: javax.net.ssl.SSLException) {
            val elapsed = ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1)
            DohReply(code = "DOH_TLS_FAILURE", elapsedMs = elapsed, error = e.message ?: "TLS error")
        } catch (e: java.net.SocketTimeoutException) {
            val elapsed = ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1)
            DohReply(code = "TIMEOUT", elapsedMs = elapsed, error = "Timed out")
        } catch (e: IOException) {
            val elapsed = ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1)
            DohReply(code = "DOH_CONNECT_ERROR", elapsedMs = elapsed, error = e.message ?: "IO error")
        }
    }

    override suspend fun handshake(
        profile: ProfileSpec,
        serverIp: String,
        timeoutMs: Int
    ): TlsProbeResult {
        if (!profile.plain) return answerTls(serverIp, profile.host, timeoutMs, profile.port)
        // Plain DNS has no TLS: "is the server up" is one answered question.
        val probe = queryWire(profile, serverIp, DnsWireCodec.buildQuery("example.com", DnsWireCodec.TYPE_A, 0x4950), timeoutMs)
        return if (probe.code == "DNS_OK") TlsProbeResult(ok = true, connectMs = probe.elapsedMs, handshakeMs = 0, protocol = "UDP")
        else TlsProbeResult(ok = false, error = probe.code)
    }

    override suspend fun answerTls(
        ip: String,
        sniHost: String,
        timeoutMs: Int
    ): TlsProbeResult = answerTls(ip, sniHost, timeoutMs, 443)

    private suspend fun answerTls(
        ip: String,
        sniHost: String,
        timeoutMs: Int,
        port: Int
    ): TlsProbeResult = withContext(Dispatchers.IO) {
        val addr = AddressPolicy.parseNumeric(ip)
            ?: return@withContext TlsProbeResult(ok = false, error = "INVALID_IP")
        val t0 = System.nanoTime()
        val rawSocket = Socket()
        try {
            rawSocket.tcpNoDelay = true
            protectAndBind(rawSocket)
            rawSocket.connect(InetSocketAddress(addr, port), timeoutMs)
            val connectMs = ((System.nanoTime() - t0) / 1_000_000L).coerceAtLeast(1)
            rawSocket.soTimeout = timeoutMs

            val t1 = System.nanoTime()
            val sslFactory = SSLSocketFactory.getDefault() as SSLSocketFactory
            val ssl = sslFactory.createSocket(rawSocket, sniHost, port, true) as SSLSocket
            ssl.use { sock ->
                val params: SSLParameters = sock.sslParameters
                params.serverNames = listOf(SNIHostName(sniHost))
                params.applicationProtocols = arrayOf("h2", "http/1.1")
                sock.sslParameters = params
                sock.startHandshake()

                val verifier = HttpsURLConnection.getDefaultHostnameVerifier()
                if (!verifier.verify(sniHost, sock.session)) {
                    return@withContext TlsProbeResult(
                        ok = false,
                        connectMs = connectMs,
                        error = "HOSTNAME_MISMATCH"
                    )
                }
                val hsMs = ((System.nanoTime() - t1) / 1_000_000L).coerceAtLeast(1)
                TlsProbeResult(
                    ok = true,
                    connectMs = connectMs,
                    handshakeMs = hsMs,
                    protocol = sock.session.protocol
                )
            }
        } catch (e: java.net.SocketTimeoutException) {
            TlsProbeResult(ok = false, error = "TIMEOUT_${timeoutMs}ms")
        } catch (e: Exception) {
            TlsProbeResult(ok = false, error = "${e.javaClass.simpleName}: ${e.message ?: ""}".trim())
        } finally {
            runCatching { rawSocket.close() }
        }
    }
}
