package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class RecordingLevelTest {
    @Test fun quietSpeechIsVisibleWhileSilenceRemainsFlat() {
        val levels = recordingDisplayLevels(listOf(0f, 0.0001f, 0.025f, 0.1f, 1f, Float.NaN))
        assertEquals(0f, levels[0])
        assertTrue(levels[1] < 2f / 24f)
        assertTrue("Quiet speech must exceed the 2dp dot floor in a 24dp waveform", levels[2] > 0.25f)
        assertTrue(levels[3] > levels[2])
        assertEquals(.9f, levels[4], .0001f)
        assertEquals(0f, levels[5])
    }
    @Test fun intervalKeepsPeaksFromEarlierReadsAndResetsAfterPublication() {
        val meter = PcmPeakWindow()
        meter.add(shortArrayOf(0, -4000, 123), 2)
        meter.add(shortArrayOf(0, 1), 2)
        assertEquals(4000f / 32767f, meter.take())
        assertEquals(0f, meter.take())
        meter.add(shortArrayOf(Short.MIN_VALUE), 1); assertEquals(1f, meter.take())
    }
}
