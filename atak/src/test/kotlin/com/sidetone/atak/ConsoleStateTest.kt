// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ConsoleStateTest {
    @Test
    fun runningConsole() {
        val s = ConsoleState.parse(
            "console\t1\t1\t1\tAAudio\texternal vocoder\n" +
            "Ops\ttg 500\t1\tIdle\tlistening\t0\n" +
            "Tac 1\ttg 501\t0\tTransmitting\ttransmitting\t1")
        assertTrue(s.running)
        assertEquals(1, s.connected)
        assertEquals(1, s.systems)
        assertTrue(s.externalVocoder)
        assertEquals(2, s.channels.size)
        assertEquals("Tac 1", s.focusedChannel?.name)
        assertTrue(s.focusedChannel!!.transmitting)
        assertTrue(s.focusedChannel!!.muted)
        assertTrue(s.channels[0].listening)
        assertFalse(s.channels[0].transmitting)
    }

    @Test
    fun builtInVocoderAndBadFocus() {
        val s = ConsoleState.parse("console\t0\t1\t5\tAAudio\tbuilt-in vocoder")
        assertTrue(s.running)
        assertFalse(s.externalVocoder)
        assertEquals(null, s.focusedChannel)
    }

    @Test
    fun stoppedOrError() {
        assertEquals(ConsoleState(false, "stopped"), ConsoleState.parse("stopped"))
        val e = ConsoleState.parse("error: codeplug not found")
        assertFalse(e.running)
        assertEquals("error: codeplug not found", e.message)
    }
}
