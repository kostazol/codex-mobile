package dev.codex.mobile

import java.io.Closeable
import java.io.File
import java.io.RandomAccessFile
import java.util.UUID
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.withContext

/** Capture can grow on private disk; only one bounded WAV part is loaded for upload. */
class PcmRecording private constructor(
    private val memory: ByteArray?, private val file: File?, val size: Long,
    val durationMs: Long, val stoppedForSilence: Boolean,
    private val ioDispatcher: CoroutineDispatcher = MobileExecution().io
) : Closeable {
    val partCount: Int = ((size + DICTATION_MAX_PCM_BYTES - 1) / DICTATION_MAX_PCM_BYTES).toInt()
    @Volatile private var closed = false

    internal suspend fun readWavPart(index: Int): ByteArray =
        if (file == null) wavPart(index) else withContext(ioDispatcher) { wavPart(index) }

    fun wavPart(index: Int): ByteArray {
        dictationCaptureCheck(!closed, DictationProblemKind.RecordingDiscarded) { "This recording has been discarded." }
        require(index in 0 until partCount)
        // Balance parts so even a 60.01-second recording never has a <250ms tail.
        val samples = size / 2; val each = samples / partCount; val extra = samples % partCount
        val offset = (each * index + minOf(index.toLong(), extra)) * 2
        val length = ((each + if (index < extra) 1 else 0) * 2).toInt()
        val pcm = if (memory != null) memory.copyOfRange(offset.toInt(), offset.toInt() + length)
        else ByteArray(length).also { bytes -> RandomAccessFile(file!!, "r").use { it.seek(offset); it.readFully(bytes) } }
        return pcmToWav(pcm)
    }

    override fun close() { closed = true; file?.delete() }

    companion object {
        internal fun memory(pcm: ByteArray): PcmRecording {
            dictationValidationRequire(pcm.size >= DICTATION_MIN_PCM_BYTES && pcm.size % 2 == 0, DictationProblemKind.RecordingTooShort) { "Record at least a quarter of a second before finishing." }
            return PcmRecording(pcm, null, pcm.size.toLong(), pcm.size * 1000L / 32_000, false)
        }
        internal fun file(file: File, durationMs: Long, stoppedForSilence: Boolean, ioDispatcher: CoroutineDispatcher = MobileExecution().io): PcmRecording {
            val size = file.length()
            dictationValidationRequire(size >= DICTATION_MIN_PCM_BYTES && size % 2L == 0L, DictationProblemKind.RecordingTooShort) { "Record at least a quarter of a second before finishing." }
            return PcmRecording(null, file, size, durationMs, stoppedForSilence, ioDispatcher)
        }
    }
}

/** Once per app process, discard only owned remnants of a killed capture. Cache is not backed up. */
internal object DictationFiles {
    private val prepared = mutableSetOf<String>()
    @Synchronized fun prepare(cache: File): File {
        val directory = File(cache, "recorded-dictation-v1")
        dictationCaptureCheck(directory.isDirectory || directory.mkdirs(), DictationProblemKind.StorageUnavailable) { "The phone could not create temporary recording storage." }
        if (prepared.add(directory.absolutePath)) directory.listFiles()?.filter { it.isFile && it.name.startsWith("dictation-") && it.extension == "pcm" }?.forEach { it.delete() }
        return directory
    }
    fun create(cache: File): File = File(prepare(cache), "dictation-${UUID.randomUUID()}.pcm")
}
