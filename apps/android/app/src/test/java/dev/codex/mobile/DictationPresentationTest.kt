package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.io.IOException
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class DictationPresentationTest {
    @Test fun transcriptionUsesCodesWithoutInspectingOrChangingDiagnosticContent() {
        val cases = mapOf("dictation_busy" to DictationProblemKind.Busy,
            "dictation_auth_unavailable" to DictationProblemKind.Authentication,
            "dictation_routing_unavailable" to DictationProblemKind.Routing,
            "dictation_response_invalid" to DictationProblemKind.InvalidResponse,
            "dictation_timeout" to DictationProblemKind.Timeout,
            "dictation_cancelled" to DictationProblemKind.Cancelled)
        for ((code, kind) in cases) {
            val failure = ApiFailure(503, "Exact source diagnostic Ω", true, code)
            assertEquals(kind, transcriptionProblem(failure).kind)
            assertEquals("Exact source diagnostic Ω", failure.message)
            assertTrue(failure.retryable); assertEquals(code, failure.code)
        }
        assertEquals(DictationProblemKind.Authentication, transcriptionProblem(ApiFailure(429, "Unrelated body", true, "dictation_auth_unavailable")).kind)
        assertEquals(DictationProblemKind.Busy, transcriptionProblem(ApiFailure(429, "Unrelated body")).kind)
        assertEquals(DictationProblemKind.Connection, transcriptionProblem(ApiFailure(0, "Unrelated body")).kind)
        assertEquals(DictationProblemKind.TranscriptionFailed, transcriptionProblem(ApiFailure(403, "dictation_busy; sign in; timeout")).kind)
        val cancelled = CancellationException("Exact cancellation")
        assertSame(cancelled, assertThrows(CancellationException::class.java) { transcriptionProblem(cancelled) })
        assertSame(cancelled, assertThrows(CancellationException::class.java) { captureProblem(cancelled) })
    }

    @Test fun actualAudioAndPcmFailuresKeepExceptionContractsAndStructuredRecovery() = runTest {
        val failure = runCatching {
            capturePcm({ -6 }, ByteArrayOutputStream(), { false }, { false }, { 0L }, { _, _ -> })
        }.exceptionOrNull()!!
        assertTrue(failure is IllegalStateException)
        assertEquals("The microphone stopped recording (audio error -6). Your draft has been kept.", failure.message)
        assertEquals(DictationProblem(DictationProblemKind.AudioRead, -6), captureProblem(failure as Exception))
        val short = assertThrows(IllegalArgumentException::class.java) { PcmRecording.memory(ByteArray(0)) }
        assertEquals("Record at least a quarter of a second before finishing.", short.message)
        assertEquals(DictationProblemKind.RecordingTooShort, captureProblem(short).kind)
        val invalid = assertThrows(IllegalArgumentException::class.java) { pcmToWav(ByteArray(0)) }
        assertEquals(DictationProblemKind.InvalidAudioPart, transcriptionProblem(invalid).kind)
        val recording = PcmRecording.memory(ByteArray(16000)); recording.close()
        val discarded = assertThrows(IllegalStateException::class.java) { recording.wavPart(0) }
        assertEquals("This recording has been discarded.", discarded.message)
        assertEquals(DictationProblemKind.RecordingDiscarded, transcriptionProblem(discarded).kind)
        assertEquals(DictationProblemKind.PermissionSettings, captureProblem(SecurityException("Platform details")).kind)
        assertEquals(DictationProblemKind.StorageUnavailable, captureProblem(IOException("Private filesystem details")).kind)
    }

    @Test fun longDurationPreservesEnglishAndRussianPluralSelection() {
        val counts = listOf(0L, 1L, 2L, 5L, 11L, 21L, 101L, 1_000_001L, Int.MAX_VALUE.toLong(),
            Int.MAX_VALUE.toLong() + 1, Int.MAX_VALUE.toLong() + 14, Long.MAX_VALUE)
        for (count in counts) {
            val quantity = resourcePluralQuantity(count)
            assertTrue(quantity >= 0)
            assertEquals(count == 1L, quantity == 1)
            assertEquals(count % 100, quantity.toLong() % 100)
            if (count <= Int.MAX_VALUE) assertEquals(count.toInt(), quantity)
        }
    }
}
