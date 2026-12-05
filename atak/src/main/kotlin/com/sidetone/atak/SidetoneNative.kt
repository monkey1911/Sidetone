// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import java.io.File
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors

/**
 * libsidetone.so (Sidetone's core, compiled ahead of time from C#) through JNI. The method names
 * match its exports, Java_com_sidetone_atak_SidetoneNative_*; don't rename this class or its package.
 */
object SidetoneNative {
    // Dependencies first: libsidetone opens OpenSSL and libvocoder by name, which then match the copies already loaded.
    private val LIBRARIES = listOf("libcrypto.so", "libssl.so", "libvocoder.so", "libsidetone.so")

    @Volatile private var loaded: String? = null

    /** Loads the libraries from the plugin's own lib folder. Returns null when ready, else why not. */
    @Synchronized
    fun load(nativeLibraryDir: String): String? {
        if (loaded == "ok") return null
        return try {
            for (name in LIBRARIES) {
                val file = File(nativeLibraryDir, name)
                if (!file.exists()) return "missing ${file.path}".also { loaded = it }
                System.load(file.path)
            }
            loaded = "ok"
            null
        } catch (e: Throwable) {
            "couldn't load the native libraries: $e".also { loaded = it }
        }
    }

    val isLoaded: Boolean get() = loaded == "ok"

    /** Whether a console is running (set by whoever calls start and stop), so the PTT key knows to key it. */
    @Volatile var running = false

    /**
     * Where every native call is made, one at a time and in order (pane buttons, the PTT key): some wait for
     * the console's thread, which mustn't hold up ATAK's.
     */
    val calls: ExecutorService = Executors.newSingleThreadExecutor { Thread(it, "sidetone-native").apply { isDaemon = true } }

    @JvmStatic external fun version(): String

    /** Returns "" once the console is running, else why it isn't. */
    @JvmStatic external fun start(codeplugPath: String, stateDir: String): String

    @JvmStatic external fun status(): String

    @JvmStatic external fun stop()

    /** Hold-to-talk on the focused channel: true when pressed, false when let go. */
    @JvmStatic external fun ptt(down: Boolean)

    /** Focuses a channel (0-based; clamped), the one PTT transmits on. */
    @JvmStatic external fun focus(index: Int)

    /** Starts or stops listening to a channel (0-based). */
    @JvmStatic external fun toggleListen(index: Int)

    /**
     * Tab-separated lines: "console", connected, systems, focused index, audio backend, vocoder ("external vocoder" or
     * "built-in vocoder"); then one per channel:
     * name, talkgroup, listening (1/0), activity, status text, muted (1/0). "stopped" when no console runs.
     */
    @JvmStatic external fun state(): String
}
