package dev.codex.mobile

import android.Manifest
import android.content.pm.PackageManager
import android.os.Bundle
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Test

/** Exercises the actual Android capture API. Virtual silence is valid PCM, not speech recognition evidence. */
class AudioRecordSmokeTest {
    @Test fun microphoneProducesPcmAndCanReopenAfterFinishAndCancel() = runBlocking {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        assertEquals("The isolated runner must grant microphone permission", PackageManager.PERMISSION_GRANTED, context.checkSelfPermission(Manifest.permission.RECORD_AUDIO))
        suspend fun capture(cancel: Boolean): Int {
            val recorder = AndroidPcmCapture(context)
            val ready = CompletableDeferred<Long>()
            val task = async(Dispatchers.IO) {
                recorder.capture { duration, level ->
                    check(level.isFinite() && level in 0f..1f) { "Measured PCM level must be finite and bounded" }
                    if (duration >= 350 && !ready.isCompleted) ready.complete(duration)
                }
            }
            try {
                val duration = withTimeout(10000) { ready.await() }
                if (cancel) {
                    recorder.cancel()
                    val result = runCatching { withTimeout(5000) { task.await() } }
                    assertTrue("Cancel must not return a recording for upload", result.exceptionOrNull() is CancellationException)
                    return 0
                }
                recorder.finish()
                val pcm = withTimeout(5000) { task.await() }
                pcm.use {
                assertTrue("AudioRecord must return at least250ms of actual PCM samples", pcm.size in 8000..1_920_000)
                assertEquals("PCM16 samples must be complete", 0L, pcm.size % 2)
                assertTrue("Reported duration must be backed by captured samples", pcm.size * 1000L / 32000 >= duration)
                assertEquals(pcm.size + 44, pcm.wavPart(0).size.toLong())
                instrumentation.sendStatus(2, Bundle().apply { putLong("capturedPcmBytes", pcm.size); putLong("capturedDurationMs", duration); putString("captureEvidence", "Real AudioRecord; private-file capture; virtual silence does not prove acoustic recognition") })
                return pcm.size.toInt()
                }
            } finally { recorder.cancel(); task.cancelAndJoin() }
        }
        assertTrue(capture(cancel = false) > 0)
        capture(cancel = true)
        assertTrue("A fresh capture must work after cancellation released the microphone", capture(cancel = false) > 0)
    }
}
