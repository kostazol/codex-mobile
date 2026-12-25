package dev.codex.mobile

import java.io.File
import java.io.IOException
import java.util.UUID
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext

/** Local copies of explicitly chosen files survive provider and process restarts. */
internal class NewChatFiles(private val directory: File, private val io: CoroutineDispatcher) {
    private fun file(id: String): File {
        require(UUID.fromString(id).toString() == id)
        return File(directory, id)
    }

    suspend fun stage(source: AttachmentSource, maximum: Long?): NewChatLocalFile = withContext(io) {
        val id = UUID.randomUUID().toString()
        val target = file(id)
        if (!directory.mkdirs() && !directory.isDirectory) throw IOException("Could not save this file locally.")
        var saved = false
        try {
            val size = source.open().use { input ->
                target.outputStream().use { output ->
                    val buffer = ByteArray(64 * 1024)
                    var total = 0L
                    while (true) {
                        currentCoroutineContext().ensureActive()
                        val count = input.read(buffer)
                        if (count < 0) break
                        total += count
                        if (maximum != null && total > maximum) throw IOException("The file exceeds the selected PC's attachment limit.")
                        output.write(buffer, 0, count)
                    }
                    output.fd.sync()
                    total
                }
            }
            if (source.size != null && size != source.size) throw IOException("The selected file changed while it was being saved.")
            currentCoroutineContext().ensureActive()
            saved = true
            NewChatLocalFile(id, source.name, source.mimeType, size)
        } finally {
            if (!saved) target.delete()
        }
    }

    fun source(file: NewChatLocalFile): AttachmentSource =
        AttachmentSource(file.name, file.mimeType, file.size) { file(file.id).inputStream() }

    suspend fun preview(file: NewChatLocalFile): MessageMediaBody? = withContext(io) {
        file(file.id).inputStream().use { readDraftPreview(it, file.size) }?.let { draftPreviewBody(file.name, file.mimeType, it) }
    }

    suspend fun remove(files: List<NewChatLocalFile>) = withContext(io) { files.forEach { file(it.id).delete() } }
}
