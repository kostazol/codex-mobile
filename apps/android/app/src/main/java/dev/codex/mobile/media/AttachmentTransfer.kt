package dev.codex.mobile

import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.serialization.Serializable
import java.security.MessageDigest

@Serializable internal data class UploadOffset(val offset: Long, val chunkBytes: Int = 512 * 1024)

/** Reopen the picked document, hash confirmed bytes too, and never buffer a file. */
internal suspend fun transferAttachment(
    source: AttachmentSource, start: UploadOffset,
    chunk: suspend (Long, ByteArray) -> Long,
    complete: suspend (Long, String) -> Attachment,
    progress: (Long) -> Unit
): Attachment {
    require(start.offset >= 0 && start.chunkBytes in 1..512 * 1024) { "Invalid upload settings from the PC." }
    val hash = MessageDigest.getInstance("SHA-256")
    var offset = 0L
    source.open().use { input ->
        val buffer = ByteArray(start.chunkBytes)
        while (true) {
            currentCoroutineContext().ensureActive()
            var count = 0
            while (count < buffer.size) { val read = input.read(buffer, count, buffer.size - count); if (read < 0) break; if (read == 0) continue; count += read }
            if (count == 0) break
            hash.update(buffer, 0, count)
            val end = Math.addExact(offset, count.toLong())
            if (end > start.offset) {
                val skip = (start.offset - offset).coerceAtLeast(0).toInt()
                require(chunk(offset + skip, buffer.copyOfRange(skip, count)) == end) { "The PC returned an invalid upload offset." }
            }
            offset = end; progress(offset)
        }
    }
    require(offset > 0 && offset >= start.offset && (source.size == null || source.size == offset)) { "The selected file changed or is empty. Select it again." }
    return complete(offset, hash.digest().joinToString("") { "%02x".format(it) })
}
