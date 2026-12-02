package dev.codex.mobile

import java.io.ByteArrayInputStream
import java.io.File
import kotlin.coroutines.CoroutineContext
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.async
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class ObservedExecution(private val delegate: CoroutineDispatcher) : CoroutineDispatcher() {
    var dispatches = 0
    override fun isDispatchNeeded(context: CoroutineContext) = true
    override fun dispatch(context: CoroutineContext, block: Runnable) { dispatches++; delegate.dispatch(context, block) }
}

@OptIn(ExperimentalCoroutinesApi::class)
class MobileExecutionTest {
    @Test fun diskRecordingReadsTheExactPartThroughItsInjectedDispatcher() = runTest {
        val execution = ObservedExecution(StandardTestDispatcher(testScheduler))
        val bytes = ByteArray(16000) { (it % 127).toByte() }
        val file = File.createTempFile("injected-recording-", ".pcm").apply { writeBytes(bytes) }
        val recording = PcmRecording.file(file, 500, false, execution)
        try {
            val pending = async { recording.readWavPart(0) }; runCurrent(); val wav = pending.await()
            assertTrue(execution.dispatches > 0)
            assertEquals("RIFF", wav.copyOfRange(0, 4).toString(Charsets.US_ASCII))
            assertArrayEquals(bytes, wav.copyOfRange(44, wav.size))
        } finally { recording.close(); assertFalse(file.exists()) }
    }

    @Test fun httpBodyValidationUsesInjectedIoBeforeAnyDocumentOrNetworkAccess() = runTest {
        val execution = ObservedExecution(StandardTestDispatcher(testScheduler))
        val api = HttpApi("https://unused.example.invalid", execution)
        val transcription = async { runCatching { api.transcribe("synthetic", "invalid-audio", ByteArray(0)) }.exceptionOrNull() }
        runCurrent(); assertTrue(transcription.await() is IllegalArgumentException); val afterAudio = execution.dispatches
        assertTrue(afterAudio > 0)
        var opened = false
        val source = AttachmentSource("synthetic.txt", "text/plain", 1) { opened = true; ByteArrayInputStream(byteArrayOf(1)) }
        val upload = async { runCatching { api.uploadSource("synthetic", source, "invalid-operation") {} }.exceptionOrNull() }
        runCurrent(); assertTrue(upload.await() is IllegalArgumentException)
        assertTrue(execution.dispatches > afterAudio); assertFalse(opened)
    }
}
