package com.aidns.android.vpn

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.Build
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.net.Inet4Address
import java.util.concurrent.ConcurrentHashMap

data class UnderlyingNetworkInfo(
    val activeNetwork: Network? = null,
    val dnsServers: List<String> = emptyList(),
    val privateDnsActive: Boolean = false,
    val privateDnsServerName: String? = null,
    val transportLabel: String = ""
) {
    val isStrictPrivateDns: Boolean
        get() = privateDnsActive && !privateDnsServerName.isNullOrBlank()
}

/**
 * Tracks the underlying physical Wi-Fi/Cellular network (excluding VPNs) so the VPN DNS forwarder
 * knows the real ISP/DHCP DNS servers and detects Strict Private DNS (DoT) conflicts on Android 9+.
 */
class UnderlyingNetworkMonitor(context: Context) {
    private val cm = context.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
    private val networks = ConcurrentHashMap<Network, Pair<NetworkCapabilities?, LinkProperties?>>()
    private val _state = MutableStateFlow(UnderlyingNetworkInfo())
    val state: StateFlow<UnderlyingNetworkInfo> = _state.asStateFlow()

    private var registered = false

    private val callback = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) {
            networks.putIfAbsent(network, null to null)
            refreshFromSystem(network)
        }

        override fun onCapabilitiesChanged(network: Network, nc: NetworkCapabilities) {
            val prev = networks[network]
            networks[network] = nc to prev?.second
            recompute()
        }

        override fun onLinkPropertiesChanged(network: Network, lp: LinkProperties) {
            val prev = networks[network]
            networks[network] = prev?.first to lp
            recompute()
        }

        override fun onLost(network: Network) {
            networks.remove(network)
            recompute()
        }
    }

    fun start() {
        if (registered) return
        val req = NetworkRequest.Builder()
            .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
            .build()
        runCatching {
            cm.registerNetworkCallback(req, callback)
            registered = true
        }
        snapshotCurrent()
    }

    fun stop() {
        if (!registered) return
        runCatching { cm.unregisterNetworkCallback(callback) }
        registered = false
    }

    @Suppress("DEPRECATION")
    fun snapshotCurrent() {
        runCatching {
            val all = cm.allNetworks
            for (n in all) {
                val nc = cm.getNetworkCapabilities(n) ?: continue
                if (!nc.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)) continue
                if (!nc.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) continue
                val lp = cm.getLinkProperties(n)
                networks[n] = nc to lp
            }
            recompute()
        }
    }

    private fun refreshFromSystem(network: Network) {
        runCatching {
            val nc = cm.getNetworkCapabilities(network)
            val lp = cm.getLinkProperties(network)
            if (nc != null && nc.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)) {
                networks[network] = nc to lp
                recompute()
            }
        }
    }

    private fun recompute() {
        val candidates = networks.entries.filter { (_, pair) ->
            val nc = pair.first
            nc != null && nc.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN) &&
                nc.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
        }

        // Prefer Wi-Fi / Ethernet over Cellular when both are up
        val best = candidates.maxByOrNull { (_, pair) ->
            val nc = pair.first!!
            var score = 0
            if (nc.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)) score += 100
            if (nc.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) score += 20
            else if (nc.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)) score += 30
            else if (nc.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)) score += 10
            score
        }

        if (best == null) {
            _state.value = UnderlyingNetworkInfo()
            return
        }

        val nc = best.value.first
        val lp = best.value.second
        val dnsList = lp?.dnsServers
            ?.filterIsInstance<Inet4Address>()
            ?.mapNotNull { it.hostAddress }
            ?.filter { !it.startsWith("10.111.222.") }
            ?.distinct()
            .orEmpty()

        val privateActive = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            lp?.isPrivateDnsActive == true
        } else false

        val privateHost = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            lp?.privateDnsServerName
        } else null

        val label = when {
            nc?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true -> "Wi-Fi"
            nc?.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) == true -> "Ethernet"
            nc?.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) == true -> "Cellular"
            else -> "Network"
        }

        _state.value = UnderlyingNetworkInfo(
            activeNetwork = best.key,
            dnsServers = dnsList,
            privateDnsActive = privateActive,
            privateDnsServerName = privateHost,
            transportLabel = label
        )
    }
}
