// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import android.content.SharedPreferences
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Typeface
import android.os.Handler
import android.os.Looper
import android.text.TextPaint
import android.text.TextUtils
import android.util.Log
import android.view.MotionEvent
import com.atakmap.android.maps.MapView
import com.atakmap.android.widgets.MapWidget
import com.atakmap.android.widgets.MarkerIconWidget
import com.atakmap.android.widgets.RootLayoutWidget
import com.atakmap.coremap.maps.assets.Icon
import com.atakmap.map.opengl.GLRenderGlobals
import java.io.File

/**
 * A PTT button floating over the map, shown while a console runs (and switched on in the pane's menu): hold to talk on
 * the focused channel, whose name is under it. It turns red while transmitting. "Move map PTT" in the menu lets it be
 * dragged instead (pressing it then never keys); its place is remembered.
 */
class MapPttButton(private val mapView: MapView, private val prefs: SharedPreferences) :
    MapWidget.OnPressListener, MapWidget.OnUnpressListener, MapWidget.OnMoveListener {

    companion object {
        const val PREF_SHOW = "sidetone_map_ptt"
        private const val PREF_X = "sidetone_map_ptt_x"
        private const val PREF_Y = "sidetone_map_ptt_y"
        private const val POLL_MS = 1000L
        private const val TAG = "SidetoneMapPtt"

        private const val IDLE = 0xE637474F.toInt()
        private const val TX = 0xF0B3261E.toInt()
        private const val MOVING = 0xE67A5A00.toInt()
    }

    private val handler = Handler(Looper.getMainLooper())
    private val density = mapView.resources.displayMetrics.density
    private val widthPx = (110 * density).toInt()
    private val heightPx = (94 * density).toInt()
    private val root = mapView.getComponentExtra("rootLayoutWidget") as RootLayoutWidget
    private val widget = MarkerIconWidget().apply { setName("Sidetone PTT") }
    // the button's images, one file per look: ATAK's icons take file:// (not base64) and cache by address
    private val imageDir = File(mapView.context.cacheDir, "sidetone-ptt").apply { mkdirs() }

    private var added = false
    private var keyed = false
    private var channel: String? = null
    private var transmitting = false
    private var drawn: String? = null       // what the icon shows now, so it's only redrawn on a change

    /** Move mode: drag to place the button; it doesn't key. */
    var moving = false
        set(value) {
            field = value
            if (value) release()
            redraw()
        }

    var enabled: Boolean
        get() = prefs.getBoolean(PREF_SHOW, true)
        set(value) {
            prefs.edit().putBoolean(PREF_SHOW, value).apply()
            if (!value) moving = false
            poll.run()
        }

    private val poll = object : Runnable {
        override fun run() {
            handler.removeCallbacks(this)
            val show = enabled && SidetoneNative.running
            setShown(show)
            if (!show) {
                release()
                return
            }
            SidetoneNative.calls.execute {
                val state = ConsoleState.parse(SidetoneNative.state())
                handler.post {
                    channel = state.focusedChannel?.name
                    transmitting = state.focusedChannel?.transmitting == true
                    redraw()
                }
            }
            handler.postDelayed(this, POLL_MS)
        }
    }

    init {
        widget.addOnPressListener(this)
        widget.addOnUnpressListener(this)
        widget.addOnMoveListener(this)
    }

    /** Shows the button now (when a console starts) and keeps it up to date. */
    fun refresh() = handler.post(poll)

    fun dispose() {
        handler.removeCallbacks(poll)
        release()
        setShown(false)
    }

    override fun onMapWidgetPress(w: MapWidget, e: MotionEvent) {
        if (moving || keyed || !SidetoneNative.running) return
        keyed = true
        redraw()
        SidetoneNative.calls.execute { SidetoneNative.ptt(true) }
    }

    override fun onMapWidgetUnpress(w: MapWidget, e: MotionEvent) {
        if (moving) {
            prefs.edit().putFloat(PREF_X, widget.pointX).putFloat(PREF_Y, widget.pointY).apply()
            return
        }
        release()
    }

    override fun onMapWidgetMove(w: MapWidget, e: MotionEvent): Boolean {
        if (!moving) return true        // held for PTT: the finger wandering doesn't move the map either
        place(e.x - widthPx / 2f, e.y - heightPx / 2f)
        return true
    }

    /** Unkeys, if this button keyed. */
    private fun release() {
        if (!keyed) return
        keyed = false
        redraw()
        SidetoneNative.calls.execute { SidetoneNative.ptt(false) }
    }

    private fun setShown(show: Boolean) {
        if (show == added) return
        if (show) {
            // first time: lower left, just above ATAK's scale bar (panes open on the right)
            val x = prefs.getFloat(PREF_X, 8 * density)
            val y = prefs.getFloat(PREF_Y, mapView.height - heightPx - 40 * density)
            place(x, y)
            redraw()
            root.addWidget(widget)
            Log.d(TAG, "shown at ${widget.pointX}, ${widget.pointY} on a ${mapView.width}x${mapView.height} map; icon scaling ${iconScale()}")
        } else
            root.removeWidget(widget)
        added = show
    }

    /** Puts the button at (x, y), kept on the map. */
    private fun place(x: Float, y: Float) {
        val maxX = (mapView.width - widthPx).coerceAtLeast(0).toFloat()
        val maxY = (mapView.height - heightPx).coerceAtLeast(0).toFloat()
        widget.setPoint(x.coerceIn(0f, maxX), y.coerceIn(0f, maxY))
    }

    private fun redraw() {
        val label = if (moving) "drag me" else channel ?: ""
        val color = if (moving) MOVING else if (keyed || transmitting) TX else IDLE
        val key = "$label|$color"
        if (key == drawn) return
        drawn = key
        widget.setIcon(Icon.Builder()
            .setImageUri(0, "file://" + png(label, color, key).absolutePath)
            // ATAK scales icons by its relative scaling (positions it doesn't): undone, so the button is widthPx on screen
            .setSize((widthPx / iconScale()).toInt(), (heightPx / iconScale()).toInt())
            .setAnchor(0, 0)
            .build())
    }

    private fun iconScale(): Float = GLRenderGlobals.getRelativeScaling().takeIf { it > 0f } ?: 1f

    /** The button as a PNG file: a round PTT button with the channel's name under it. */
    private fun png(label: String, color: Int, key: String): File {
        val file = File(imageDir, "ptt-${Integer.toHexString(key.hashCode())}-${widthPx}x$heightPx.png")
        if (file.exists()) return file
        val bmp = Bitmap.createBitmap(widthPx, heightPx, Bitmap.Config.ARGB_8888)
        val c = Canvas(bmp)
        val radius = 34 * density
        val cx = widthPx / 2f
        val cy = radius + 2 * density
        c.drawCircle(cx, cy, radius, Paint(Paint.ANTI_ALIAS_FLAG).apply { this.color = color })
        c.drawCircle(cx, cy, radius, Paint(Paint.ANTI_ALIAS_FLAG).apply {
            this.color = Color.WHITE; style = Paint.Style.STROKE; strokeWidth = 2 * density
        })
        val text = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            this.color = Color.WHITE; textSize = 18 * density; typeface = Typeface.DEFAULT_BOLD; textAlign = Paint.Align.CENTER
        }
        c.drawText("PTT", cx, cy - (text.descent() + text.ascent()) / 2, text)
        if (label.isNotEmpty()) {
            val dp = density       // TextPaint has its own density field (1), which would shadow ours inside apply
            val small = TextPaint(Paint.ANTI_ALIAS_FLAG).apply {
                this.color = Color.WHITE; textSize = 14 * dp; typeface = Typeface.DEFAULT_BOLD; textAlign = Paint.Align.CENTER
                setShadowLayer(3 * dp, 0f, 0f, Color.BLACK)      // readable on any map
            }
            val fitted = TextUtils.ellipsize(label, small, widthPx - 4 * density, TextUtils.TruncateAt.END).toString()
            c.drawText(fitted, cx, heightPx - 4 * density, small)
        }
        val tmp = File(imageDir, file.name + ".tmp")
        tmp.outputStream().use { bmp.compress(Bitmap.CompressFormat.PNG, 100, it) }
        bmp.recycle()
        tmp.renameTo(file)
        return file
    }
}
