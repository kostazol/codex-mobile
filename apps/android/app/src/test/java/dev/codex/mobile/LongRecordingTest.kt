package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.io.OutputStream
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class LongRecordingTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test fun speechForThreeMinutesAndQuietSpeechResetTheFullMinuteOfSilence() {
        val stop = PcmSilenceStop()
        val voice = ShortArray(320) { if (it % 2 == 0) 40 else -40 }
        val quiet = ShortArray(320) { if (it % 2 == 0) 3 else -3 }
        repeat(9_000) { assertFalse("Quiet speech must never hit an elapsed-time cutoff", stop.add(voice, voice.size)) }
        repeat(2_999) { assertFalse(stop.add(quiet, quiet.size)) }
        assertFalse(stop.add(voice, voice.size))
        assertEquals(0L, stop.silentSamples)
        repeat(2_999) { assertFalse("A short pause is not a completed silence timeout", stop.add(quiet, quiet.size)) }
        assertTrue(stop.add(quiet, quiet.size))
    }

    @Test fun actualCaptureLoopPassesTheOldMinuteAndStopsOnlyAfterMeasuredSilence() = runTest {
        var frames = 0L; var written = 0L; var latest = 0L
        val output = object : OutputStream() {
            override fun write(value: Int) { written++ }
            override fun write(bytes: ByteArray, offset: Int, length: Int) { written += length }
        }
        val result = capturePcm(read = { samples ->
            val count = minOf(137, samples.size)
            for (i in 0 until count) samples[i] = if (frames + i < 125L * 16_000) (if (i % 2 == 0) 400 else -400).toShort() else 0
            frames += count; count
        }, output, { false }, { false }, { frames * 1000 / 16_000 }) { duration, _ -> latest = duration }
        assertTrue(result.stoppedForSilence)
        assertTrue(latest >= 184_900)
        assertTrue(result.size >= 185L * 32_000)
        assertEquals(frames * 2, written)
        assertEquals(written, result.size)
    }

    @Test fun fragmentedReadsManualStopAndMissingFramesDoNotInventSilence() = runTest {
        var frames = 0L; var reads = 0; var elapsed = 0L
        val output = ByteArrayOutputStream()
        val result = capturePcm({ samples ->
            elapsed += 100; reads++
            if (reads % 2 == 0) 0 else { samples[0] = 200; frames++; 1 }
        }, output, { reads >= 1_300 }, { false }, { elapsed }) { _, _ -> }
        assertFalse("Wall time without PCM does not establish a minute of silence", result.stoppedForSilence)
        assertEquals(frames * 2, result.size)
        assertEquals(result.size, output.size().toLong())
    }

    @Test fun everyByteOfLongRecordingsIsCoveredByValidStableWavPartsAndDiscardDeletesTheFile() {
        for (size in listOf(8_000, 1_920_002, 4_001_234)) {
            val original = ByteArray(size) { (it % 251).toByte() }
            val file = temporary.newFile().apply { writeBytes(original) }
            val recording = PcmRecording.file(file, size * 1000L / 32_000, false)
            val restored = ByteArrayOutputStream()
            for (part in 0 until recording.partCount) {
                val wav = recording.wavPart(part)
                assertTrue(wav.size in 8_044..1_920_044)
                assertArrayEquals(wav, recording.wavPart(part))
                restored.write(wav, 44, wav.size - 44)
            }
            assertArrayEquals(original, restored.toByteArray())
            recording.close(); assertFalse(file.exists())
            assertTrue(runCatching { recording.wavPart(0) }.isFailure)
        }
    }

    @Test fun startupCleanupRemovesOwnedStaleAudioButPreservesActiveAndUnrelatedFiles() {
        val cache = temporary.newFolder(); val directory = java.io.File(cache, "recorded-dictation-v1").apply { mkdirs() }
        val stale = java.io.File(directory, "dictation-old.pcm").apply { writeBytes(ByteArray(8_000)) }
        val other = java.io.File(directory, "other.pcm").apply { writeText("keep") }
        DictationFiles.prepare(cache); assertFalse(stale.exists()); assertTrue(other.exists())
        val active = DictationFiles.create(cache).apply { writeBytes(ByteArray(8_000)) }
        DictationFiles.prepare(cache); assertTrue(active.exists())
    }
}
