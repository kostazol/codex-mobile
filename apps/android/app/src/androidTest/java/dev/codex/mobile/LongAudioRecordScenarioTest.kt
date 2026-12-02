package dev.codex.mobile

import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.*
import org.junit.Test

/** Actual native microphone API with the isolated emulator's -no-audio virtual silence. */
class LongAudioRecordScenarioTest {
    @Test fun fullMinuteOfVirtualSilenceStopsAndReleasesPrivateAudioOnDiscard() = runBlocking {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val directory = DictationFiles.prepare(context.cacheDir)
        val previous = directory.listFiles().orEmpty().map { it.name }.toSet()
        val capture = AndroidPcmCapture(context)
        var lastDuration = 0L
        try {
            withTimeout(80_000) { capture.capture { duration, _ -> lastDuration = duration } }.use { recording ->
                assertTrue(recording.stoppedForSilence)
                assertTrue(recording.durationMs >= 60_000)
                assertTrue(lastDuration >= 59_500)
                assertTrue("Only trailing measured silence is trimmed", recording.size in 8_000L..10_048L)
                assertEquals(1, recording.partCount)
                assertEquals(recording.size + 44, recording.wavPart(0).size.toLong())
                assertEquals(1, directory.listFiles().orEmpty().count { it.name !in previous })
            }
            assertEquals(previous, directory.listFiles().orEmpty().map { it.name }.toSet())
        } finally { capture.cancel() }
    }
}
