package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FilterInputStream
import java.security.MessageDigest
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

internal fun SavedState.previewOwner() = listOf(serverUrl, session?.serverId, session?.accountEpoch, session?.deviceId)
internal data class DraftPreviewContent(val body: MessageMediaBody, val isCurrent: () -> Boolean)

/** Capture only an entire bounded byte sequence consumed by the upload itself. */
internal class DraftPreviewCapture(original: AttachmentSource) {
    private var buffer: ByteArrayOutputStream? = null
    private var complete = false
    val source = original.copy(open = {
        val input = original.open()
        buffer = ByteArrayOutputStream()
        complete = false
        object : FilterInputStream(input) {
            private fun record(bytes: ByteArray, offset: Int, count: Int) {
                val target = buffer ?: return
                if (count < 0) complete = true
                else if (count > MAX_MESSAGE_FILE_PREVIEW_BYTES - target.size()) buffer = null
                else target.write(bytes, offset, count)
            }

            override fun read(): Int {
                val next = input.read()
                if (next < 0) complete = true else record(byteArrayOf(next.toByte()), 0, 1)
                return next
            }

            override fun read(bytes: ByteArray, offset: Int, length: Int): Int =
                input.read(bytes, offset, length).also { record(bytes, offset, it) }
        }
    })

    fun verified(size: Long): ByteArray? = buffer?.takeIf { complete && it.size().toLong() == size }?.toByteArray()
}

/** Derived, app-private cache. A missing preview never changes upload or send admission. */
internal class DraftAttachmentPreviews(private val directory: File? = null,
    private val io: CoroutineDispatcher = Dispatchers.IO) {
    private val gate = Mutex()
    private val memory = linkedMapOf<String, ByteArray>()
    private val budget = 64L * 1024 * 1024
    private val maximumEntries = 128

    private fun digest(values: List<String?>): String {
        val digest = MessageDigest.getInstance("SHA-256")
        values.forEach { value ->
            val bytes = value.orEmpty().toByteArray()
            digest.update("${bytes.size}:".toByteArray()); digest.update(bytes)
        }
        return digest.digest().joinToString("") { "%02x".format(it) }
    }

    private fun ownerPrefix(owner: List<String?>) = "${digest(owner)}-"
    private fun key(owner: List<String?>, threadId: String, id: String) = ownerPrefix(owner) + digest(listOf(threadId, id))

    suspend fun remember(owner: List<String?>, threadId: String, id: String, bytes: ByteArray) = bestEffort {
        val name = key(owner, threadId, id)
        if (directory == null) {
            memory.remove(name)
            memory[name] = bytes
            while (memory.size > maximumEntries || memory.values.sumOf { it.size.toLong() } > budget) memory.remove(memory.keys.first())
        } else {
            directory.mkdirs()
            val temporary = File.createTempFile(ownerPrefix(owner), ".tmp", directory)
            try {
                temporary.writeBytes(bytes)
                check(temporary.renameTo(File(directory, name)))
            } finally { temporary.delete() }
            var total = 0L
            directory.listFiles().orEmpty().filter { it.isFile }.sortedByDescending { it.lastModified() }.forEachIndexed { index, file ->
                total += file.length()
                if (index >= maximumEntries || total > budget) file.delete()
            }
        }
    }

    suspend fun read(owner: List<String?>, threadId: String, attachment: Attachment): MessageMediaBody? = bestEffort {
        val name = key(owner, threadId, attachment.id)
        val bytes = if (directory == null) memory[name] else File(directory, name).takeIf {
            it.isFile && it.length() == attachment.size && it.length() in 1..MAX_MESSAGE_FILE_PREVIEW_BYTES.toLong()
        }?.inputStream()?.use { readDraftPreview(it, attachment.size) }
        bytes?.takeIf { it.size.toLong() == attachment.size }?.let { draftPreviewBody(attachment.name, attachment.mimeType, it) }
    }

    suspend fun discard(owner: List<String?>, threadId: String, id: String) = bestEffort {
        val name = key(owner, threadId, id)
        memory.remove(name)
        directory?.let { File(it, name).delete() }
    }

    suspend fun discardOwner(owner: List<String?>) = bestEffort {
        val prefix = ownerPrefix(owner)
        memory.keys.removeAll { it.startsWith(prefix) }
        directory?.listFiles()?.filter { it.isFile && it.name.startsWith(prefix) }?.forEach { it.delete() }
    }

    private suspend fun <T> bestEffort(action: () -> T): T? {
        suspend fun guarded() = gate.withLock {
            try { action() } catch (error: CancellationException) { throw error } catch (_: Exception) { null }
        }
        return if (directory == null) guarded() else withContext(io) { guarded() }
    }
}

internal fun readDraftPreview(input: java.io.InputStream, size: Long): ByteArray? {
    if (size !in 1..MAX_MESSAGE_FILE_PREVIEW_BYTES.toLong()) return null
    val bytes = ByteArray(size.toInt())
    var offset = 0
    while (offset < bytes.size) {
        val count = input.read(bytes, offset, bytes.size - offset)
        if (count <= 0) return null
        offset += count
    }
    return bytes.takeIf { input.read() < 0 }
}

internal fun draftPreviewBody(name: String, mime: String, bytes: ByteArray): MessageMediaBody {
    val detected = messageImageMime(bytes) ?: previewMediaMime(MessageAttachment("", "", name, "file"), name, bytes)
    val mediaType = if (detected == "application/octet-stream") mime else detected
    return MessageMediaBody(bytes, mediaType)
}
