// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

/** SidetoneNative.state(), read: the console line and one per channel. */
data class ConsoleState(
    val running: Boolean,
    /** Why it isn't running ("stopped", or an error), when it isn't. */
    val message: String,
    val connected: Int = 0,
    val systems: Int = 0,
    val focused: Int = 0,
    val externalVocoder: Boolean = false,
    val channels: List<Channel> = emptyList(),
) {
    data class Channel(val name: String, val tg: String, val listening: Boolean, val activity: String, val text: String, val muted: Boolean) {
        val transmitting: Boolean get() = activity == "Transmitting" || activity == "SendingTone"
    }

    val focusedChannel: Channel? get() = channels.getOrNull(focused)

    companion object {
        fun parse(state: String): ConsoleState {
            val lines = state.split('\n')
            val head = lines.first().split('\t')
            if (head[0] != "console" || head.size < 5)
                return ConsoleState(false, state)
            return ConsoleState(
                running = true,
                message = "",
                connected = head[1].toIntOrNull() ?: 0,
                systems = head[2].toIntOrNull() ?: 0,
                focused = head[3].toIntOrNull() ?: 0,
                externalVocoder = head.getOrNull(5) == "external vocoder",
                channels = lines.drop(1).map { it.split('\t') }.filter { it.size >= 6 }
                    .map { Channel(it[0], it[1], it[2] == "1", it[3], it[4], it[5] == "1") },
            )
        }
    }
}
