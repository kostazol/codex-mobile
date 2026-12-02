package dev.codex.mobile

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.material3.Surface
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PixelMap
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class LongWaveformScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    @Test fun lateSpeechAndSilenceStillChangeRenderedBarsAfterTheHistoryIsFull() {
        val state = mutableStateOf(RecordedDictationState(DictationTarget("synthetic"), "recording"))
        compose.setFixtureContent { ChatTheme("dark") {
            Box(Modifier.fillMaxSize().background(Color.Black).safeDrawingPadding(), contentAlignment = Alignment.Center) {
                RecordingWaveform(state.value, Modifier.width(240.dp).height(24.dp).background(Color.Black).testTag("long-wave"))
            }
        } }
        fun sample(time: Long, value: Float) {
            compose.runOnIdle { state.value = state.value.copy(durationMs = time, level = value) }
            compose.waitForIdle()
        }
        fun pixels() = compose.onNodeWithTag("long-wave").captureToImage().toPixelMap()
        fun changed(left: PixelMap, right: PixelMap): Int {
            var count = 0
            for (y in 0 until left.height) for (x in left.width * 3 / 4 until left.width) if (left[x, y] != right[x, y]) count++
            return count
        }
        for (index in 1..80) sample(index * 100L, .025f)
        val quiet = pixels()
        sample(8100, .8f); val loud = pixels()
        assertTrue("Late loud speech must repaint the full rolling waveform", changed(quiet, loud) > 20)
        sample(8200, 0f); val silence = pixels()
        assertTrue("Late silence must repaint after loud speech", changed(loud, silence) > 20)
        for (index in 83..550) sample(index * 100L, if (index % 2 == 0) .025f else .1f)
        sample(55100, .8f); val endLoud = pixels()
        sample(55200, 0f); val endSilent = pixels()
        assertTrue("The waveform must still respond near the end of a long capture", changed(endLoud, endSilent) > 20)
        sample(65_000, .8f); val pastMinute = pixels()
        sample(65_100, 0f)
        assertTrue("Recording beyond a minute must still repaint", changed(pastMinute, pixels()) > 20)
    }

    @Test fun automaticSilenceStopHasAVisibleCompletedState() {
        val fixture = ComposerReferenceFixture()
        try {
            val state = mutableStateOf(RecordedDictationState(DictationTarget("synthetic"), "recording", durationMs = 65_000))
            compose.setFixtureContent { ChatTheme("dark") {
                Surface(Modifier.fillMaxSize()) {
                    Box(Modifier.fillMaxSize().safeDrawingPadding(), contentAlignment = Alignment.BottomCenter) {
                        Column(Modifier.widthIn(max = 412.dp).fillMaxWidth().padding(12.dp)) {
                            RecordedDictationControls(state.value, fixture.controller.dictationUiActions)
                        }
                    }
                }
            } }
            compose.onNodeWithTag("voice-recording").assertIsDisplayed()
            compose.onNodeWithTag("voice-ready").assertDoesNotExist()
            compose.runOnIdle { state.value = state.value.copy(phase = "recorded", durationMs = 125_000, stoppedForSilence = true) }
            compose.onNodeWithTag("voice-ready").assertIsDisplayed().assertTextEquals("Recording stopped after 60 seconds of silence.")
            compose.onNodeWithTag("voice-stop").assertIsDisplayed()
            compose.onNodeWithTag("voice-finish").assertIsDisplayed()
            assertTrue(UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).takeScreenshot(File(InstrumentationRegistry.getInstrumentation().targetContext.getExternalFilesDir(null), "dictation-silence-stopped.png")))
        } finally { fixture.close() }
    }
}
