package com.aidns.android.vpn

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.net.VpnService
import com.aidns.android.core.AppSettingsRepository
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent?) {
        if (intent?.action != Intent.ACTION_BOOT_COMPLETED) return
        val pendingResult = goAsync()
        CoroutineScope(Dispatchers.IO).launch {
            try {
                val settings = AppSettingsRepository(context.applicationContext).current()
                if (settings.autoStartOnBoot && VpnService.prepare(context.applicationContext) == null) {
                    AiDnsVpnService.start(context.applicationContext)
                }
            } finally {
                pendingResult.finish()
            }
        }
    }
}
