// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import android.app.Activity
import android.content.Context
import android.content.res.Configuration
import com.atakmap.android.maps.MapView
import transapps.maps.plugin.lifecycle.Lifecycle

/** Entry point named in assets/plugin.xml; ATAK constructs it with the plugin's Context. */
class PluginLifecycle(private val pluginContext: Context) : Lifecycle {
    private var mapView: MapView? = null
    private val component = SidetoneMapComponent()

    override fun onCreate(activity: Activity, view: transapps.mapi.MapView?) {
        val mv = view?.view as? MapView ?: return
        mapView = mv
        component.onCreate(pluginContext, activity.intent, mv)
    }

    override fun onDestroy() {
        mapView?.let { component.onDestroy(pluginContext, it) }
    }

    override fun onStart() = component.onStart(pluginContext, mapView)
    override fun onPause() = component.onPause(pluginContext, mapView)
    override fun onResume() = component.onResume(pluginContext, mapView)
    override fun onStop() = component.onStop(pluginContext, mapView)
    override fun onFinish() {}
    override fun onConfigurationChanged(config: Configuration?) = component.onConfigurationChanged(config)
}
