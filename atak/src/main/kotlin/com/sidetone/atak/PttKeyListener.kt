// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import android.content.SharedPreferences
import android.util.Log
import android.view.KeyEvent
import android.view.View

/**
 * The hardware PTT key (a Zebra's side PTT button, a headset's): ATAK passes key presses on its map
 * screen to the map's key listeners. A key is learned once (Learn PTT key in the pane), then it's
 * hold-to-talk on the focused channel while a console is running; otherwise it does what it usually does.
 */
class PttKeyListener(private val prefs: SharedPreferences) : View.OnKeyListener {
    companion object {
        const val PREF = "sidetone_ptt_key"
        private const val TAG = "SidetonePtt"

        /** Set by the pane: the next key pressed is learned, and handed to this. */
        @Volatile var learning: ((Int, String) -> Unit)? = null

        /** The number a key is learned by: its key code, or minus its scan code when Android has no code for it. */
        fun idOf(e: KeyEvent): Int = if (e.keyCode == KeyEvent.KEYCODE_UNKNOWN) -e.scanCode else e.keyCode

        fun nameOf(id: Int): String = if (id < 0) "scan code ${-id}" else KeyEvent.keyCodeToString(id).removePrefix("KEYCODE_")

        // keys that keep their job: learning one of these would take away Back, Home…
        private fun reserved(id: Int) = id in setOf(0, KeyEvent.KEYCODE_BACK, KeyEvent.KEYCODE_HOME, KeyEvent.KEYCODE_POWER,
            KeyEvent.KEYCODE_APP_SWITCH, KeyEvent.KEYCODE_MENU)
    }

    private var holding = false

    override fun onKey(v: View?, keyCode: Int, e: KeyEvent): Boolean {
        val id = idOf(e)
        val down = e.action == KeyEvent.ACTION_DOWN
        if (e.repeatCount == 0)
            Log.d(TAG, "key ${nameOf(id)} ($id) ${if (down) "down" else "up"} from ${e.device?.name}")    // finds a device's PTT key in logcat

        learning?.let { done ->
            if (down && !reserved(id)) {
                learning = null
                prefs.edit().putInt(PREF, id).apply()
                done(id, nameOf(id))
                return true
            }
        }

        if (id != prefs.getInt(PREF, Int.MIN_VALUE) || !SidetoneNative.running)
            return false
        if (down && e.repeatCount > 0)
            return true         // a held key repeats; it's already keyed
        if (down == holding)
            return true
        holding = down
        SidetoneNative.calls.execute { SidetoneNative.ptt(down) }
        return true
    }
}
