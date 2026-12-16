package com.aidns.android

import android.app.Application
import com.aidns.android.vpn.UnderlyingNetworkMonitor

class AiDnsApplication : Application() {
    lateinit var networkMonitor: UnderlyingNetworkMonitor
        private set

    override fun onCreate() {
        super.onCreate()
        networkMonitor = UnderlyingNetworkMonitor(this).also { it.start() }
    }
}
