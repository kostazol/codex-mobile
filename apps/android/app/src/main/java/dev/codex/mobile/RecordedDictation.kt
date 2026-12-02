package dev.codex.mobile

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.SystemClock
import java.io.RandomAccessFile
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext

internal const val DICTATION_SAMPLE_RATE = 16_000
internal const val DICTATION_MAX_PCM_BYTES = 1_920_000
internal const val DICTATION_MIN_PCM_BYTES = 8_000

/** One capture owns one microphone session and returns privately retained PCM16 LE mono at 16kHz. */
interface PcmCapture {
    suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording
    fun finish()
    fun cancel()
}

class AndroidPcmCapture(context: Context, private val ioDispatcher: CoroutineDispatcher) : PcmCapture {
    constructor(context: Context) : this(context, MobileExecution().io)
    private val app = context.applicationContext
    private val used = AtomicBoolean()
    private val stopRequested = AtomicBoolean()
    private val cancelled = AtomicBoolean()
    override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording {
        var completed: PcmRecording? = null
        try { return withContext(ioDispatcher) {
        dictationCaptureCheck(used.compareAndSet(false, true), DictationProblemKind.RestartRecording) { "Start a new recording before trying again." }
        if (cancelled.get()) throw CancellationException()
        dictationCaptureCheck(app.checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED, DictationProblemKind.PermissionSettings) { "Allow microphone access in Android settings to record dictation." }
        val minimum = AudioRecord.getMinBufferSize(DICTATION_SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        dictationCaptureCheck(minimum > 0, DictationProblemKind.UnsupportedRate) { "This microphone does not support 16 kHz recording. Your draft has been kept." }
        val file = DictationFiles.create(app.cacheDir)
        val recorder = AudioRecord.Builder().setAudioSource(MediaRecorder.AudioSource.VOICE_RECOGNITION)
            .setAudioFormat(AudioFormat.Builder().setEncoding(AudioFormat.ENCODING_PCM_16BIT).setSampleRate(DICTATION_SAMPLE_RATE).setChannelMask(AudioFormat.CHANNEL_IN_MONO).build())
            .setBufferSizeInBytes(maxOf(minimum * 2, 6400)).build()
        var retained = false
        try {
            dictationCaptureCheck(recorder.state == AudioRecord.STATE_INITIALIZED, DictationProblemKind.MicrophoneUnavailable) { "The microphone could not initialize. Check whether another app is using it." }
            dictationCaptureCheck(recorder.sampleRate == DICTATION_SAMPLE_RATE && recorder.channelCount == 1 && recorder.audioFormat == AudioFormat.ENCODING_PCM_16BIT, DictationProblemKind.InvalidFormat) { "The microphone could not provide the required dictation format." }
            currentCoroutineContext().ensureActive()
            if (cancelled.get()) throw CancellationException()
            recorder.startRecording()
            dictationCaptureCheck(recorder.recordingState == AudioRecord.RECORDSTATE_RECORDING, DictationProblemKind.MicrophoneStart) { "The microphone could not start recording." }
            val result = file.outputStream().buffered().use { output ->
                capturePcm({ recorder.read(it, 0, it.size, AudioRecord.READ_NON_BLOCKING) }, output,
                    stopRequested::get, cancelled::get, SystemClock::elapsedRealtime, onProgress)
            }
            // Do not upload a full minute of trailing silence (or transcribe silent-only parts).
            if (result.stoppedForSilence) RandomAccessFile(file, "rw").use { it.setLength(maxOf(DICTATION_MIN_PCM_BYTES.toLong(), result.size - 1_920_000 + 8_000)) }
            PcmRecording.file(file, result.size * 1000L / 32_000, result.stoppedForSilence, ioDispatcher).also { completed = it; retained = true }
        } finally {
            runCatching { if (recorder.recordingState == AudioRecord.RECORDSTATE_RECORDING) recorder.stop() }
            try { recorder.release() } finally { if (!retained) file.delete() }
        }
        } } catch (error: Throwable) { completed?.close(); throw error }
    }
    override fun finish() { stopRequested.set(true) }
    override fun cancel() { cancelled.set(true); stopRequested.set(true) }
}

internal fun pcmToWav(pcm: ByteArray): ByteArray {
    dictationValidationRequire(pcm.size in DICTATION_MIN_PCM_BYTES..DICTATION_MAX_PCM_BYTES && pcm.size % 2 == 0, DictationProblemKind.InvalidAudioPart) { "Each transcription part must contain between a quarter of a second and 60 seconds of audio." }
    return ByteBuffer.allocate(pcm.size + 44).order(ByteOrder.LITTLE_ENDIAN).apply {
        put("RIFF".toByteArray(Charsets.US_ASCII)); putInt(pcm.size + 36)
        put("WAVEfmt ".toByteArray(Charsets.US_ASCII)); putInt(16); putShort(1); putShort(1)
        putInt(DICTATION_SAMPLE_RATE); putInt(DICTATION_SAMPLE_RATE * 2); putShort(2); putShort(16)
        put("data".toByteArray(Charsets.US_ASCII)); putInt(pcm.size); put(pcm)
    }.array()
}
