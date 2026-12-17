// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import android.util.Log
import android.view.MotionEvent
import android.view.View
import com.atakmap.android.dropdown.DropDownMapComponent
import com.atakmap.android.dropdown.DropDownReceiver
import com.atakmap.android.ipc.AtakBroadcast.DocumentedIntentFilter
import com.atakmap.android.maps.MapView
import com.atakmap.android.widgets.MapWidget
import com.atakmap.android.widgets.MarkerIconWidget
import com.atakmap.android.widgets.RootLayoutWidget
import com.atakmap.coremap.maps.assets.Icon
import com.atakmap.map.opengl.GLRenderGlobals
import java.lang.reflect.Proxy

/*
 * ATAK calls a TPP build points at production ATAK's renamed classes and methods (the TPP applies its ProGuard
 * mapping), which an ATAK built without that renaming doesn't have: Motorola's on the APX radios, for one. Each is
 * made typed first (right on production ATAK, and in local builds); if this ATAK lacks what it names, by its real name.
 */

/** [typed], or [byName] where this ATAK doesn't have the class or method [typed] was built against. */
internal inline fun <T> typedOr(typed: () -> T, byName: () -> T): T =
    try { typed() } catch (e: LinkageError) { byName() }

/** [name] at run time: R8 rewrites constant names in reflection to production ATAK's, which would defeat the point. */
private fun real(name: String) = String(name.toCharArray())

internal fun MapView.componentExtra(key: String): Any? = typedOr({ getComponentExtra(key) }) {
    MapView::class.java.getMethod(real("getComponentExtra"), String::class.java).invoke(this, key)
}

internal fun MapView.keyListener(listener: View.OnKeyListener, add: Boolean) = typedOr({
    if (add) addOnKeyListener(listener) else removeOnKeyListener(listener)
}) {
    MapView::class.java.getMethod(real(if (add) "addOnKeyListener" else "removeOnKeyListener"), View.OnKeyListener::class.java)
        .invoke(this, listener)
    Unit
}

/** DropDownMapComponent.registerDropDownReceiver by its real name (it's protected: the typed call is the caller's). */
internal fun DropDownMapComponent.registerReceiverByName(receiver: DropDownReceiver, filter: DocumentedIntentFilter) {
    DropDownMapComponent::class.java.getDeclaredMethod(
        real("registerDropDownReceiver"), DropDownReceiver::class.java, DocumentedIntentFilter::class.java,
    ).apply { isAccessible = true }.invoke(this, receiver, filter)
}

internal fun relativeScaling(): Float = typedOr({ GLRenderGlobals.getRelativeScaling() }) {
    GLRenderGlobals::class.java.getMethod(real("getRelativeScaling")).invoke(null) as Float
}

/** The map PTT button's ATAK widget. */
internal interface PttWidget {
    interface Events {
        fun onPress(e: MotionEvent)
        fun onUnpress(e: MotionEvent)
        fun onMove(e: MotionEvent): Boolean
    }

    val x: Float
    val y: Float
    fun place(x: Float, y: Float)
    fun setIcon(icon: Icon)
    fun show(shown: Boolean)

    companion object {
        /** The widget, or null (no map button) where neither way works. */
        fun create(mapView: MapView, events: Events): PttWidget? = try {
            typedOr({ TypedPttWidget(mapView, events) }) { NamedPttWidget(mapView, events) }
        } catch (e: Exception) {
            Log.w("SidetoneMapPtt", "no map PTT button on this ATAK", e)
            null
        }
    }
}

private class TypedPttWidget(mapView: MapView, events: PttWidget.Events) : PttWidget {
    private val root = mapView.getComponentExtra("rootLayoutWidget") as RootLayoutWidget
    private val widget = MarkerIconWidget().apply {
        setName("Sidetone PTT")
        addOnPressListener(MapWidget.OnPressListener { _, e -> events.onPress(e) })
        addOnUnpressListener(MapWidget.OnUnpressListener { _, e -> events.onUnpress(e) })
        addOnMoveListener(MapWidget.OnMoveListener { _, e -> events.onMove(e) })
    }

    override val x get() = widget.pointX
    override val y get() = widget.pointY
    override fun place(x: Float, y: Float) = widget.setPoint(x, y)
    override fun setIcon(icon: Icon) = widget.setIcon(icon)
    override fun show(shown: Boolean) {
        if (shown) root.addWidget(widget) else root.removeWidget(widget)
    }
}

/** The same widget by real names, for an ATAK without production's renaming. */
private class NamedPttWidget(mapView: MapView, events: PttWidget.Events) : PttWidget {
    private val type = Class.forName(real("com.atakmap.android.widgets.MarkerIconWidget"))
    private val mapWidget = Class.forName(real("com.atakmap.android.widgets.MapWidget"))
    private val widget = type.getConstructor().newInstance()
    private val root = mapView.componentExtra("rootLayoutWidget") ?: error("no rootLayoutWidget")
    private val getX = type.getMethod(real("getPointX"))
    private val getY = type.getMethod(real("getPointY"))
    private val setPoint = type.getMethod(real("setPoint"), Float::class.javaPrimitiveType, Float::class.javaPrimitiveType)
    private val setIcon = type.getMethod(real("setIcon"), Icon::class.java)
    private val addWidget = root.javaClass.getMethod(real("addWidget"), mapWidget)
    private val removeWidget = root.javaClass.getMethod(real("removeWidget"), mapWidget)

    init {
        type.getMethod(real("setName"), String::class.java).invoke(widget, "Sidetone PTT")
        listen("OnPressListener") { events.onPress(it); null }
        listen("OnUnpressListener") { events.onUnpress(it); null }
        listen("OnMoveListener") { events.onMove(it) }
    }

    /** Adds a MapWidget.On<x>Listener; its one method passes (widget, event). */
    private fun listen(name: String, call: (MotionEvent) -> Any?) {
        val iface = Class.forName(real("com.atakmap.android.widgets.MapWidget$") + name)
        val listener = Proxy.newProxyInstance(iface.classLoader, arrayOf(iface)) { proxy, method, args ->
            when (method.name) {
                "equals" -> proxy === args?.get(0)
                "hashCode" -> System.identityHashCode(proxy)
                "toString" -> "Sidetone $name"
                else -> call(args!![1] as MotionEvent)
            }
        }
        type.getMethod(real("add$name"), iface).invoke(widget, listener)
    }

    override val x get() = getX.invoke(widget) as Float
    override val y get() = getY.invoke(widget) as Float
    override fun place(x: Float, y: Float) { setPoint.invoke(widget, x, y) }
    override fun setIcon(icon: Icon) { setIcon.invoke(widget, icon) }
    override fun show(shown: Boolean) { (if (shown) addWidget else removeWidget).invoke(root, widget) }
}
