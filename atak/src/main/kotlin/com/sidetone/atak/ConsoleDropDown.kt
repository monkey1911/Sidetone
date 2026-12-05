// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.preference.PreferenceManager
import android.text.TextUtils
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import com.atakmap.android.dropdown.DropDownReceiver
import com.atakmap.android.maps.MapView
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean

/**
 * The Sidetone pane: a status line with a menu (codeplug, start/stop, PTT key, log), one card per channel
 * (tap to focus, ON/OFF to listen), and a PTT bar for the focused channel that stays on screen.
 */
class ConsoleDropDown(private val mapView: MapView, private val pluginContext: Context, private val mapPtt: MapPttButton) : DropDownReceiver(mapView) {
    companion object {
        const val SHOW = "com.sidetone.atak.SHOW"
        private const val PREF_CODEPLUG = "sidetone_codeplug"
        private const val DEFAULT_CODEPLUG = "/sdcard/atak/sidetone/codeplug.yml"
        private const val REFRESH_MS = 500L

        private const val BG = 0xFF1B1B1B.toInt()
        private const val CARD = 0xFF2C2F33.toInt()
        private const val CARD_OFF = 0xFF202224.toInt()
        private const val RX = 0xFF1E6B34.toInt()
        private const val TX = 0xFFB3261E.toInt()
        private const val BUSY = 0xFF7A5A00.toInt()
        private const val FOCUS = 0xFF4FC3F7.toInt()
        private const val TEXT = 0xFFEEEEEE.toInt()
        private const val DIM = 0xFF8A8A8A.toInt()
        private const val PTT_IDLE = 0xFF37474F.toInt()
        private const val BUTTON = 0xFF3A3F44.toInt()
        private const val ON = 0xFF2E7D32.toInt()
    }

    private val prefs = PreferenceManager.getDefaultSharedPreferences(mapView.context)
    // ATAK's own storage, not the plugin's: the plugin's data folder isn't writable from ATAK's process
    private val stateDir = File(mapView.context.filesDir, "sidetone")
    private val handler = Handler(Looper.getMainLooper())
    private val native = SidetoneNative.calls
    private val density = pluginContext.resources.displayMetrics.density
    private fun dp(n: Int) = (n * density).toInt()

    @Volatile private var focused = 0
    private var channels: List<ConsoleState.Channel> = emptyList()
    private var running = false
    private var showLog = false
    private var menuOpen = false
    private var pttHeld = false

    // header
    private val headline = text(15f, TEXT).apply { setTypeface(typeface, Typeface.BOLD); setSingleLine(); ellipsize = TextUtils.TruncateAt.END }
    private val menuButton = button("⋮") { menuOpen = !menuOpen; layoutSections() }.apply {
        background = null
        textSize = 22f
        minWidth = dp(48)
    }

    // menu
    private val codeplug = EditText(pluginContext).apply {
        hint = DEFAULT_CODEPLUG
        setSingleLine()
        setTextColor(TEXT)
        setHintTextColor(DIM)
        textSize = 13f
        setText(prefs.getString(PREF_CODEPLUG, DEFAULT_CODEPLUG))
    }
    private val startStop = button("Start") { if (running) stop() else start() }
    private val learnButton = button(keyLabel()) {
        (it as Button).text = "Press the PTT key now…"
        PttKeyListener.learning = { _, name -> handler.post { it.text = "PTT key: $name" } }
    }
    private val logButton = button("Show log") { showLog = !showLog; layoutSections(); refresh() }
    private val mapPttButton = button("") { mapPtt.enabled = !mapPtt.enabled; layoutSections() }
    private val moveButton = button("") { mapPtt.moving = !mapPtt.moving; layoutSections() }
    private val menu = LinearLayout(pluginContext).apply {
        orientation = LinearLayout.VERTICAL
        addView(text(12f, DIM).apply { text = "Codeplug" })
        addView(codeplug, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT))
        addView(row(startStop, learnButton, logButton))
        addView(row(mapPttButton, moveButton))
    }

    // body: the cards, or the log
    private val cards = LinearLayout(pluginContext).apply { orientation = LinearLayout.VERTICAL }
    private val cardScroll = ScrollView(pluginContext).apply { addView(cards) }
    private val log = text(11f, TEXT).apply { typeface = Typeface.MONOSPACE; setTextIsSelectable(true) }
    private val logScroll = ScrollView(pluginContext).apply { addView(log) }

    // the PTT bar: hold to talk on the focused channel
    private val ptt = text(20f, Color.WHITE).apply {
        gravity = Gravity.CENTER
        setTypeface(typeface, Typeface.BOLD)
        setOnTouchListener { _, e ->
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> if (running) { pttHeld = true; showPtt(); onNative { SidetoneNative.ptt(true) } }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> if (pttHeld) { pttHeld = false; showPtt(); onNative { SidetoneNative.ptt(false) } }
            }
            true
        }
    }

    private val root: View = LinearLayout(pluginContext).apply {
        orientation = LinearLayout.VERTICAL
        setBackgroundColor(BG)
        setPadding(dp(8), dp(8), dp(8), dp(8))
        addView(LinearLayout(pluginContext).apply {
            gravity = Gravity.CENTER_VERTICAL
            addView(headline, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
            addView(menuButton)
        })
        addView(menu)
        addView(cardScroll, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
        addView(logScroll, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
        addView(ptt, LinearLayout.LayoutParams(MATCH_PARENT, dp(64)).apply { topMargin = dp(8) })
    }

    private var refreshes = 0
    private val pending = AtomicBoolean(false)
    private val refresher = object : Runnable {
        override fun run() {
            // stop once the pane has been closed (the first pass runs before it's laid out)
            if (refreshes++ > 0 && !root.isShown) return
            refresh()
            handler.postDelayed(this, REFRESH_MS)
        }
    }

    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != SHOW) return
        handler.removeCallbacks(refresher)
        refreshes = 0
        handler.post(refresher)
        layoutSections()
        showDropDown(root, HALF_WIDTH, FULL_HEIGHT, FULL_WIDTH, HALF_HEIGHT, false)
    }

    private fun start() {
        val path = codeplug.text.toString().trim().ifEmpty { DEFAULT_CODEPLUG }
        prefs.edit().putString(PREF_CODEPLUG, path).apply()
        SidetoneNative.load(pluginContext.applicationInfo.nativeLibraryDir)?.let { headline.text = it; return }
        headline.text = "Starting…"
        native.execute {
            val result = SidetoneNative.start(path, stateDir.path)
            SidetoneNative.running = result.isEmpty() || result == "already running"
            if (SidetoneNative.running) handler.post { menuOpen = false; mapPtt.refresh() }
            else handler.post { headline.text = result }
            refreshNow()
        }
    }

    private fun stop() {
        SidetoneNative.running = false
        mapPtt.refresh()        // hides it, unkeying first
        onNative { SidetoneNative.stop() }
    }

    /** Runs a native call off the UI thread, then shows the new state. */
    private fun onNative(call: () -> Unit) {
        if (!SidetoneNative.isLoaded) return
        native.execute { call(); refreshNow() }
    }

    private fun refresh() {
        if (SidetoneNative.load(pluginContext.applicationInfo.nativeLibraryDir) != null) {
            running = false
            layoutSections()
            headline.text = "Stopped"
            return
        }
        // one refresh in flight at a time: a slow console mustn't pile them up
        if (pending.compareAndSet(false, true)) native.execute { try { refreshNow() } finally { pending.set(false) } }
    }

    /** On the native thread: reads the state (and the log, when shown) and shows it. */
    private fun refreshNow() {
        val state = SidetoneNative.state()
        val logText = if (showLog) SidetoneNative.status() else null
        handler.post { show(state, logText) }
    }

    private fun show(text: String, logText: String?) {
        val state = ConsoleState.parse(text)
        val wasRunning = running
        running = state.running
        if (running) {
            focused = state.focused
            val vocoder = if (state.externalVocoder) " · ext. vocoder" else ""
            headline.text = (if (state.connected == state.systems) "Connected" else "Connecting…") + " ${state.connected}/${state.systems}$vocoder"
        } else
            headline.text = if (state.message == "stopped") "Stopped" else state.message
        channels = state.channels
        if (running != wasRunning) layoutSections()
        showCards()
        showPtt()
        logText?.let { log.text = it }
    }

    /** Which parts show: the menu when stopped (or opened), the cards or the log. */
    private fun layoutSections() {
        menu.visibility = if (!running || menuOpen) View.VISIBLE else View.GONE
        cardScroll.visibility = if (showLog) View.GONE else View.VISIBLE
        logScroll.visibility = if (showLog) View.VISIBLE else View.GONE
        startStop.text = if (running) "Stop" else "Start"
        logButton.text = if (showLog) "Channels" else "Show log"
        mapPttButton.text = if (mapPtt.enabled) "Map PTT: on" else "Map PTT: off"
        moveButton.text = if (mapPtt.moving) "Done moving" else "Move map PTT"
        moveButton.isEnabled = mapPtt.enabled
        moveButton.alpha = if (mapPtt.enabled) 1f else 0.5f
        learnButton.text = learnButton.text.takeIf { it.startsWith("Press") } ?: keyLabel()
    }

    private fun showCards() {
        if (cards.childCount != channels.size) {
            cards.removeAllViews()
            channels.indices.forEach { cards.addView(newCard(it)) }
        }
        channels.forEachIndexed { i, c -> fillCard(cards.getChildAt(i) as LinearLayout, c, i == focused) }
    }

    private fun newCard(index: Int): LinearLayout = LinearLayout(pluginContext).apply {
        gravity = Gravity.CENTER_VERTICAL
        setPadding(dp(12), dp(6), dp(8), dp(6))
        setOnClickListener { onNative { SidetoneNative.focus(index) } }
        addView(LinearLayout(pluginContext).apply {
            orientation = LinearLayout.VERTICAL
            addView(text(15f, TEXT).apply { setTypeface(typeface, Typeface.BOLD); setSingleLine(); ellipsize = TextUtils.TruncateAt.END })
            addView(text(12f, DIM).apply { setSingleLine(); ellipsize = TextUtils.TruncateAt.END })
        }, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
        addView(button("OFF") { onNative { SidetoneNative.toggleListen(index) } }.apply { minWidth = dp(64) })
        layoutParams = LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { bottomMargin = dp(6) }
    }

    private fun fillCard(card: LinearLayout, c: ConsoleState.Channel, isFocused: Boolean) {
        val texts = card.getChildAt(0) as LinearLayout
        val name = texts.getChildAt(0) as TextView
        val detail = texts.getChildAt(1) as TextView
        val listen = card.getChildAt(1) as Button
        val color = when (c.activity) {
            "Transmitting", "SendingTone" -> TX
            "Receiving", "ReceivingNoKey" -> RX
            "Busy" -> BUSY
            else -> if (c.listening) CARD else CARD_OFF
        }
        card.background = rounded(color).apply { if (isFocused) setStroke(dp(3), FOCUS) }
        name.text = c.name
        name.setTextColor(if (c.listening || color != CARD_OFF) TEXT else DIM)
        detail.text = "${c.tg}  ·  ${c.text}${if (c.muted) "  ·  muted" else ""}"
        detail.setTextColor(if (color == CARD || color == CARD_OFF) DIM else TEXT)
        listen.text = if (c.listening) "ON" else "OFF"
        listen.background = rounded(if (c.listening) ON else BUTTON)
    }

    private fun showPtt() {
        val target = channels.getOrNull(focused)
        val transmitting = target?.transmitting == true
        ptt.text = when {
            !running -> "PTT  ·  not started"
            transmitting || pttHeld -> "TRANSMITTING  ·  ${target?.name ?: ""}"
            else -> "PTT  ·  ${target?.name ?: "no channel"}"
        }
        ptt.background = rounded(if (transmitting || pttHeld) TX else PTT_IDLE)
        ptt.alpha = if (running) 1f else 0.5f
    }

    private fun keyLabel(): String =
        if (prefs.contains(PttKeyListener.PREF)) "PTT key: ${PttKeyListener.nameOf(prefs.getInt(PttKeyListener.PREF, 0))}"
        else "Learn PTT key"

    private fun text(size: Float, color: Int) = TextView(pluginContext).apply { textSize = size; setTextColor(color) }

    private fun rounded(color: Int) = GradientDrawable().apply { cornerRadius = dp(8).toFloat(); setColor(color) }

    /** A dark rounded button, matching ATAK's panes rather than the stock light-grey one. */
    private fun button(label: String, onClick: (View) -> Unit) = Button(pluginContext).apply {
        text = label
        isAllCaps = false
        textSize = 13f
        setTextColor(TEXT)
        background = rounded(BUTTON)
        stateListAnimator = null
        minHeight = dp(40)
        minimumHeight = dp(40)
        setPadding(dp(12), 0, dp(12), 0)
        setOnClickListener(onClick)
    }

    private fun row(vararg views: View) = LinearLayout(pluginContext).apply {
        views.forEach { addView(it, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f).apply { setMargins(dp(2), dp(4), dp(2), dp(4)) }) }
    }

    override fun disposeImpl() {
        handler.removeCallbacks(refresher)
    }
}
