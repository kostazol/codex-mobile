package dev.codex.mobile

import java.io.OutputStream
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive

/** Conservative near-silence, not speech recognition. Quiet speech/noise keeps recording alive. */
internal class PcmSilenceStop {
    private var count = 0
    private var squares = 0L
    private var peak = 0
    var silentSamples = 0L; private set
    fun add(samples: ShortArray, length: Int): Boolean {
        for (index in 0 until length) {
            val sample = samples[index].toInt()
            peak = maxOf(peak, kotlin.math.abs(sample)); squares += sample.toLong() * sample
            if (++count == DICTATION_SAMPLE_RATE / 50) { // 20ms windows, independent of read fragmentation.
                silentSamples = if (peak < 128 && squares <= 16L * 16 * count) silentSamples + count else 0
                count = 0; squares = 0; peak = 0
                if (silentSamples >= 60L * DICTATION_SAMPLE_RATE) return true
            }
        }
        return false
    }
}

internal data class PcmCaptureResult(val size: Long, val stoppedForSilence: Boolean)

/** Shared by the actual AudioRecord reader and deterministic long-capture checks. */
internal suspend fun capturePcm(
    read: (ShortArray) -> Int, output: OutputStream, stopped: () -> Boolean,
    cancelled: () -> Boolean, now: () -> Long, onProgress: (Long, Float) -> Unit
): PcmCaptureResult {
    val samples = ShortArray(1024); val bytes = ByteArray(samples.size * 2)
    val meter = PcmPeakWindow(); val silence = PcmSilenceStop()
    var size = 0L; var lastProgress = now(); var silentStop = false
    onProgress(0, 0f)
    while (!stopped()) {
        currentCoroutineContext().ensureActive()
        if (cancelled()) throw CancellationException()
        val count = read(samples)
        dictationCaptureCheck(count in 0..samples.size, DictationProblemKind.AudioRead, count) { "The microphone stopped recording (audio error $count). Your draft has been kept." }
        if (count == 0) { delay(10); continue } // Missing samples are not evidence of silence.
        meter.add(samples, count)
        for (index in 0 until count) {
            val sample = samples[index].toInt()
            bytes[index * 2] = sample.toByte(); bytes[index * 2 + 1] = (sample shr 8).toByte()
        }
        output.write(bytes, 0, count * 2); size += count * 2
        val time = now()
        if (time - lastProgress >= 100) { onProgress(size * 1000L / 32_000, meter.take()); lastProgress = time }
        if (silence.add(samples, count)) { silentStop = true; break }
    }
    if (cancelled()) throw CancellationException()
    return PcmCaptureResult(size, silentStop)
}
