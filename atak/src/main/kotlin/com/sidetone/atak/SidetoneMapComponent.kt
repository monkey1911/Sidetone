// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import android.content.Context
import android.content.Intent
import android.preference.PreferenceManager
import com.atakmap.android.dropdown.DropDownMapComponent
import com.atakmap.android.ipc.AtakBroadcast.DocumentedIntentFilter
import com.atakmap.android.maps.MapView

class SidetoneMapComponent : DropDownMapComponent() {
    private var pttKey: PttKeyListener? = null
    private var mapPtt: MapPttButton? = null

    override fun onCreate(context: Context, intent: Intent, view: MapView) {
        super.onCreate(context, intent, view)
        val prefs = PreferenceManager.getDefaultSharedPreferences(view.context)
        val button = MapPttButton(view, prefs).also { mapPtt = it }
        val receiver = ConsoleDropDown(view, context, button)
        val filter = DocumentedIntentFilter(ConsoleDropDown.SHOW)
        typedOr({ registerDropDownReceiver(receiver, filter) }) { registerReceiverByName(receiver, filter) }
        pttKey = PttKeyListener(prefs).also { view.keyListener(it, add = true) }
    }

    override fun onDestroyImpl(context: Context, view: MapView) {
        pttKey?.let { view.keyListener(it, add = false) }
        PttKeyListener.learning = null
        mapPtt?.dispose()
        if (SidetoneNative.isLoaded) {
            SidetoneNative.running = false
            SidetoneNative.calls.execute { SidetoneNative.stop() }
        }
    }
}
