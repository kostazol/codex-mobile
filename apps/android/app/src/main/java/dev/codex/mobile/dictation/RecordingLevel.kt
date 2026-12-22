package dev.codex.mobile

import kotlin.math.sqrt

/** Independent implementation of the pinned RecordingWaveform adaptive peak scale. */
internal fun recordingDisplayLevels(peaks: List<Float>): List<Float> {
    var reference = 8192f / 32767f
    var quiet = 0
    return peaks.map { sample ->
        val peak = if (sample.isFinite()) sample.coerceIn(0f, 1f) else 0f
        if (peak >= .8f * reference) { reference = maxOf(peak, reference); quiet = 0 }
        else if (++quiet >= 10) reference = maxOf(8192f / 32767f, reference * .98f)
        (sqrt(peak / reference) * .9f).coerceIn(0f, 1f)
    }
}

/** Include every PCM read in the meter interval, including short nonblocking reads. */
internal class PcmPeakWindow {
    private var peak = 0
    fun add(samples: ShortArray, count: Int) {
        for (i in 0 until count) peak = maxOf(peak, kotlin.math.abs(samples[i].toInt()))
    }
    fun take(): Float = (peak / 32767f).coerceAtMost(1f).also { peak = 0 }
}
