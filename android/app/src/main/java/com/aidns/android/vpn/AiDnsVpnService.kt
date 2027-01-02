package com.aidns.android.vpn

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.VpnService
import android.os.Build
import android.os.ParcelFileDescriptor
import android.system.ErrnoException
import android.system.Os
import android.system.OsConstants
import android.system.StructPollfd
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import com.aidns.android.MainActivity
import com.aidns.android.R
import com.aidns.android.core.AddressPolicy
import com.aidns.android.core.AnswerSanity
import com.aidns.android.core.AppSettings
import com.aidns.android.core.AppSettingsRepository
import com.aidns.android.core.CatalogRepository
import com.aidns.android.core.DomainRuleEngine
import com.aidns.android.core.ProfileCatalog
import com.aidns.android.core.ProfileSpec
import com.aidns.android.core.RouteDecision
import com.aidns.android.net.DnsWireCodec
import com.aidns.android.net.OkHttpDohClient
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.io.FileDescriptor
import java.io.FileInputStream
import java.io.FileOutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.util.Collections
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.thread

/**
 * Local, non-root, DNS-only VpnService.
 * Routes only 10.111.222.2/32 into the TUN so normal app traffic flows directly over Wi-Fi/Cellular
 * with zero throughput overhead, while selective AI domains resolve via pinned DoH.
 */
class AiDnsVpnService : VpnService() {

    companion object {
        const val ACTION_START = "com.aidns.android.vpn.START"
        const val ACTION_STOP = "com.aidns.android.vpn.STOP"
        const val ACTION_RELOAD = "com.aidns.android.vpn.RELOAD"

        private const val TUN_CLIENT_IP = "10.111.222.1"
        private const val TUN_DNS_IP = "10.111.222.2"
        /** How long the phone may reuse an answer: Android keeps old ones after a server change. */
        private const val PHONE_TTL_SECONDS = 10
        private const val CHANNEL_ID = "aidns_bridge_channel"
        private const val NOTIFICATION_ID = 21501

        fun start(context: Context) {
            val intent = Intent(context, AiDnsVpnService::class.java).apply { action = ACTION_START }
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                context.startForegroundService(intent)
            } else {
                context.startService(intent)
            }
        }

        fun stop(context: Context) {
            val intent = Intent(context, AiDnsVpnService::class.java).apply { action = ACTION_STOP }
            context.startService(intent)
        }

        fun reload(context: Context) {
            if (BridgeRuntimeState.status.value.state == BridgeConnectionState.CONNECTED) {
                val intent = Intent(context, AiDnsVpnService::class.java).apply { action = ACTION_RELOAD }
                context.startService(intent)
            }
        }
    }

    private data class CachedDnsEntry(
        val wireResponse: ByteArray,
        val expiresAtMs: Long,
        val route: QueryRouteKind,
        val summary: String
    )

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val tunWriteLock = Any()

    private lateinit var settingsRepo: AppSettingsRepository
    private lateinit var catalog: ProfileCatalog
    private lateinit var networkMonitor: UnderlyingNetworkMonitor
    private lateinit var dohClient: OkHttpDohClient

    @Volatile
    private var currentSettings: AppSettings = AppSettings()
    @Volatile
    private var currentProfile: ProfileSpec? = null
    @Volatile
    private var ruleEngine: DomainRuleEngine? = null

    /** An open VPN interface. Closing [stopSignal] wakes its reader thread, which then closes the interface. */
    private class Tunnel(val pfd: ParcelFileDescriptor, val stopRead: FileDescriptor, val stopSignal: FileDescriptor)

    private var tunnel: Tunnel? = null
    private val reloadLock = Mutex()
    private val pinSelector = AtomicInteger(0)

    private val dnsCache: MutableMap<String, CachedDnsEntry> = Collections.synchronizedMap(
        object : LinkedHashMap<String, CachedDnsEntry>(512, 0.75f, true) {
            override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, CachedDnsEntry>?): Boolean =
                size > 512
        }
    )

    override fun onCreate() {
        super.onCreate()
        settingsRepo = AppSettingsRepository(applicationContext)
        catalog = CatalogRepository.get(applicationContext)
        networkMonitor = UnderlyingNetworkMonitor(applicationContext).also { it.start() }
        dohClient = OkHttpDohClient(
            vpnProtector = { sock -> protect(sock) },
            underlyingNetworkProvider = { networkMonitor.state.value.activeNetwork },
            udpProtector = { sock -> protect(sock) }
        )
        createNotificationChannel()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_STOP -> {
                stopBridge()
                return START_NOT_STICKY
            }
            ACTION_RELOAD -> {
                scope.launch {
                    reloadLock.withLock {
                        val before = currentSettings.disallowedPackages
                        loadSettingsSnapshot()
                        dnsCache.clear()
                        if (before != currentSettings.disallowedPackages) restartTunnel(onlyIfRunning = true)
                        else updateNotification()
                    }
                }
                return START_STICKY
            }
            else -> {
                startBridge()
                return START_STICKY
            }
        }
    }

    override fun onRevoke() {
        stopBridge()
        super.onRevoke()
    }

    override fun onDestroy() {
        stopTunnelInternal()
        networkMonitor.stop()
        scope.cancel()
        super.onDestroy()
    }

    private fun startBridge() {
        BridgeRuntimeState.updateStatus {
            it.copy(state = BridgeConnectionState.CONNECTING, lastError = "")
        }
        AiDnsTileService.requestTileUpdate(this)

        runBlocking { loadSettingsSnapshot() }
        val profile = currentProfile ?: catalog.defaultProfile ?: catalog.profiles.first()

        val notif = buildNotification(profile.title)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            ServiceCompat.startForeground(
                this,
                NOTIFICATION_ID,
                notif,
                ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE
            )
        } else {
            startForeground(NOTIFICATION_ID, notif)
        }

        restartTunnel()
    }

    private suspend fun loadSettingsSnapshot() {
        val s = settingsRepo.current()
        currentSettings = s
        val p = s.resolveActiveProfile(catalog)
        currentProfile = p
        ruleEngine = DomainRuleEngine(catalog, s)
        BridgeRuntimeState.updateStatus {
            it.copy(activeProfileId = p.title, activeProfileHost = p.host)
        }
    }

    @Synchronized
    private fun restartTunnel(onlyIfRunning: Boolean = false) {
        val old = tunnel
        if (onlyIfRunning && old == null) return
        val settings = currentSettings
        val profile = currentProfile ?: return

        try {
            val builder = Builder()
                .setSession("AI DNS Bridge")
                .setMtu(1500)
                .addAddress(TUN_CLIENT_IP, 32)
                .addDnsServer(TUN_DNS_IP)
                .addRoute(TUN_DNS_IP, 32)

            runCatching { builder.addDisallowedApplication(packageName) }
            for (pkg in settings.disallowedPackages) {
                if (pkg != packageName) {
                    runCatching { builder.addDisallowedApplication(pkg) }
                }
            }

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                builder.setMetered(false)
            }

            val pfd = builder.establish()
                ?: throw IllegalStateException("VpnService.Builder.establish() returned null (consent required)")

            // The new interface is up before the old one goes, so no question slips past the VPN in between.
            val pipe = Os.pipe()
            val next = Tunnel(pfd, pipe[0], pipe[1])
            tunnel = next
            readPackets(next)
            old?.let { runCatching { Os.close(it.stopSignal) } }
            BridgeRuntimeState.updateStatus {
                it.copy(
                    state = BridgeConnectionState.CONNECTED,
                    activeProfileId = profile.title,
                    activeProfileHost = profile.host,
                    lastError = ""
                )
            }
            AiDnsTileService.requestTileUpdate(this)
            updateNotification()
        } catch (e: Exception) {
            stopTunnelInternal()
            BridgeRuntimeState.updateStatus {
                it.copy(
                    state = BridgeConnectionState.ERROR,
                    lastError = e.message ?: "Failed to start VPN"
                )
            }
            AiDnsTileService.requestTileUpdate(this)
            stopSelf()
        }
    }

    private fun stopBridge() {
        stopTunnelInternal()
        BridgeRuntimeState.updateStatus {
            it.copy(state = BridgeConnectionState.DISCONNECTED, lastError = "")
        }
        AiDnsTileService.requestTileUpdate(this)
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    @Synchronized
    private fun stopTunnelInternal() {
        tunnel?.let { runCatching { Os.close(it.stopSignal) } }
        tunnel = null
    }

    private fun readPackets(t: Tunnel) = thread(name = "aidns-tun") {
        try {
            val input = FileInputStream(t.pfd.fileDescriptor)
            val output = FileOutputStream(t.pfd.fileDescriptor)
            val raw = ByteArray(32767)
            val tun = StructPollfd().apply { fd = t.pfd.fileDescriptor; events = OsConstants.POLLIN.toShort() }
            val stop = StructPollfd().apply { fd = t.stopRead; events = OsConstants.POLLIN.toShort() }

            while (true) {
                // Sleep until there is a packet. Reading right away returns 0 at once and would keep a CPU core busy.
                try {
                    Os.poll(arrayOf(tun, stop), -1)
                } catch (e: ErrnoException) {
                    if (e.errno == OsConstants.EINTR) continue
                    break
                }
                if (stop.revents.toInt() != 0) break
                if (tun.revents.toInt() and OsConstants.POLLIN == 0) break

                val read = try {
                    input.read(raw)
                } catch (_: Exception) {
                    break
                }
                if (read <= 0) continue

                // Fast-reject Android Automatic Private DNS (TCP :853) so Android falls back to UDP :53 immediately
                val tcpSyn = DnsWireCodec.parseIpv4TcpSyn(raw, read)
                if (tcpSyn != null && tcpSyn.dstPort == 853) {
                    val rst = DnsWireCodec.buildIpv4TcpRstAck(tcpSyn)
                    writeToTun(output, rst)
                    continue
                }

                val udp = DnsWireCodec.parseIpv4Udp(raw, read) ?: continue
                if (udp.dstPort != 53) continue

                scope.launch {
                    handleDnsPacket(udp.srcIp, udp.dstIp, udp.srcPort, udp.dstPort, udp.payload, output)
                }
            }
        } finally {
            runCatching { t.pfd.close() }
            runCatching { Os.close(t.stopRead) }
        }
    }

    private suspend fun handleDnsPacket(
        clientIp: ByteArray,
        dnsIp: ByteArray,
        clientPort: Int,
        dnsPort: Int,
        dnsQuery: ByteArray,
        output: FileOutputStream
    ) {
        val question = DnsWireCodec.parseQuestion(dnsQuery) ?: return
        val engine = ruleEngine ?: return
        val profile = currentProfile ?: return
        val settings = currentSettings

        val cacheKey = "${question.qname.lowercase()}|${question.qtype}|${profile.id}"
        val cached = dnsCache[cacheKey]
        if (cached != null && System.currentTimeMillis() < cached.expiresAtMs) {
            val resp = DnsWireCodec.rewriteTransactionId(cached.wireResponse, question.transactionId)
            writeToTun(output, DnsWireCodec.buildIpv4UdpResponse(dnsIp, clientIp, dnsPort, clientPort, DnsWireCodec.limitTtl(resp, PHONE_TTL_SECONDS)))
            BridgeRuntimeState.updateStatus { it.copy(cacheHits = it.cacheHits + 1) }
            BridgeRuntimeState.recordQuery(
                domain = question.qname,
                qtype = question.qtype,
                route = QueryRouteKind.CACHE_HIT,
                resolverLabel = profile.title,
                answerSummary = cached.summary,
                latencyMs = 0L
            )
            return
        }

        val startMs = System.currentTimeMillis()
        val decision = engine.decide(question.qname)

        var responseWire: ByteArray? = null
        var routeKind = QueryRouteKind.SYSTEM_DNS
        var resolverLabel = "System"
        var answerSummary = ""

        when (decision) {
            is RouteDecision.UseBridgeDoH -> {
                routeKind = QueryRouteKind.BRIDGE_DOH
                resolverLabel = profile.title
                val servers = profile.servers
                if (servers.isNotEmpty()) {
                    val startIdx = (pinSelector.getAndIncrement() and 0x7FFFFFFF) % servers.size
                    for (offset in servers.indices) {
                        val serverIp = servers[(startIdx + offset) % servers.size]
                        val reply = dohClient.queryWire(profile, serverIp, dnsQuery, 2600)
                        if (reply.code == "DNS_OK" && reply.wireBytes != null) {
                            val hasBogus = reply.addresses.any {
                                AnswerSanity.isBogus(it) || !AddressPolicy.isProtectedDestination(it)
                            }
                            // Port 53 can be intercepted by the provider, which then hands out Claude's real address.
                            val notUnblocked = profile.plain && reply.addresses.any(AddressPolicy::isAnthropicOwn)
                            if (notUnblocked) {
                                routeKind = QueryRouteKind.BLOCKED_BOGUS
                                answerSummary = "BLOCKED (server does not unblock Claude)"
                                responseWire = DnsWireCodec.synthesizeError(dnsQuery, rcode = 2)
                            } else if (hasBogus) {
                                routeKind = QueryRouteKind.BLOCKED_BOGUS
                                answerSummary = "BLOCKED (bogus IP)"
                                responseWire = DnsWireCodec.synthesizeError(dnsQuery, rcode = 2)
                            } else {
                                responseWire = reply.wireBytes
                                answerSummary = reply.addresses.take(2).joinToString(", ").ifBlank { "NODATA" }
                            }
                            break
                        } else {
                            answerSummary = reply.code
                        }
                    }
                }
                BridgeRuntimeState.updateStatus { it.copy(routedQueries = it.routedQueries + 1) }
            }

            is RouteDecision.UseCustomDns -> {
                routeKind = QueryRouteKind.CUSTOM_DNS
                resolverLabel = decision.servers.first()
                responseWire = forwardPlainUdp(dnsQuery, decision.servers)
                val addrs = responseWire?.let { DnsWireCodec.extractAnswers(it).map { a -> a.address } }.orEmpty()
                answerSummary = addrs.take(2).joinToString(", ").ifBlank { "no answer" }
                BridgeRuntimeState.updateStatus { it.copy(routedQueries = it.routedQueries + 1) }
            }

            is RouteDecision.UseSystemDns -> {
                routeKind = QueryRouteKind.SYSTEM_DNS
                val underlying = networkMonitor.state.value.dnsServers
                val targets = settings.resolveFallbackServers(underlying)
                resolverLabel = targets.firstOrNull() ?: "System"
                responseWire = forwardPlainUdp(dnsQuery, targets)
                val addrs = responseWire?.let { DnsWireCodec.extractAnswers(it).map { a -> a.address } }.orEmpty()
                answerSummary = addrs.take(2).joinToString(", ").ifBlank { "no answer" }
                BridgeRuntimeState.updateStatus { it.copy(bypassedQueries = it.bypassedQueries + 1) }
            }
        }

        val finalWire = responseWire ?: DnsWireCodec.synthesizeError(dnsQuery, rcode = 2) ?: return
        val latency = (System.currentTimeMillis() - startMs).coerceAtLeast(1)

        if (responseWire != null && routeKind != QueryRouteKind.BLOCKED_BOGUS) {
            val minTtl = DnsWireCodec.extractAnswers(finalWire)
                .minOfOrNull { it.ttlSeconds }
                ?.coerceIn(30, 300) ?: 45
            dnsCache[cacheKey] = CachedDnsEntry(
                wireResponse = finalWire,
                expiresAtMs = System.currentTimeMillis() + minTtl * 1000L,
                route = routeKind,
                summary = answerSummary
            )
        }

        writeToTun(output, DnsWireCodec.buildIpv4UdpResponse(dnsIp, clientIp, dnsPort, clientPort, DnsWireCodec.limitTtl(finalWire, PHONE_TTL_SECONDS)))
        BridgeRuntimeState.recordQuery(
            domain = question.qname,
            qtype = question.qtype,
            route = routeKind,
            resolverLabel = resolverLabel,
            answerSummary = answerSummary,
            latencyMs = latency
        )
    }

    private fun forwardPlainUdp(dnsQuery: ByteArray, servers: List<String>): ByteArray? {
        val network = networkMonitor.state.value.activeNetwork
        for (srv in servers) {
            val addr = AddressPolicy.parseNumeric(srv) ?: continue
            var socket: DatagramSocket? = null
            try {
                socket = DatagramSocket()
                protect(socket)
                runCatching { network?.bindSocket(socket) }
                socket.soTimeout = 2200
                socket.send(DatagramPacket(dnsQuery, dnsQuery.size, addr, 53))
                val recvBuf = ByteArray(4096)
                val recvPkt = DatagramPacket(recvBuf, recvBuf.size)
                socket.receive(recvPkt)
                if (recvPkt.length >= 12) {
                    return recvBuf.copyOf(recvPkt.length)
                }
            } catch (_: Exception) {
            } finally {
                runCatching { socket?.close() }
            }
        }
        return null
    }

    private fun writeToTun(output: FileOutputStream, packet: ByteArray) {
        synchronized(tunWriteLock) {
            runCatching { output.write(packet) }
        }
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val mgr = getSystemService(NotificationManager::class.java)
            val ch = NotificationChannel(
                CHANNEL_ID,
                "AI DNS Bridge",
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = getString(R.string.channel_description)
                setShowBadge(false)
            }
            mgr.createNotificationChannel(ch)
        }
    }

    private fun updateNotification() {
        val profile = currentProfile?.title ?: return
        val mgr = getSystemService(NotificationManager::class.java)
        mgr.notify(NOTIFICATION_ID, buildNotification(profile))
    }

    private fun buildNotification(profileId: String): Notification {
        val openIntent = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )
        val stopIntent = PendingIntent.getService(
            this,
            1,
            Intent(this, AiDnsVpnService::class.java).apply { action = ACTION_STOP },
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_aidns_tile)
            .setContentTitle(getString(R.string.app_name))
            .setContentText(getString(R.string.notification_on, profileId))
            .setOngoing(true)
            .setSilent(true)
            .setContentIntent(openIntent)
            .addAction(0, getString(R.string.action_disconnect), stopIntent)
            .build()
    }
}
