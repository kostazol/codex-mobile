package dev.codex.mobile

import android.content.Context
import android.net.Uri
import android.provider.OpenableColumns

/** Only the document explicitly picked with SAF is opened; no storage permission. */
object DocumentInput {
    fun source(context: Context, uri: Uri): AttachmentSource {
        require(uri.scheme == "content") { "Choose a document from the system file picker." }
        val resolver = context.contentResolver
        var name = "Attachment"; var size: Long? = null
        resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { cursor ->
            if (cursor.moveToFirst()) {
                val nameIndex = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                if (nameIndex >= 0 && !cursor.isNull(nameIndex)) name = cursor.getString(nameIndex).take(MAX_ATTACHMENT_NAME_LENGTH).ifBlank { "Attachment" }
                val sizeIndex = cursor.getColumnIndex(OpenableColumns.SIZE)
                if (sizeIndex >= 0 && !cursor.isNull(sizeIndex)) size = cursor.getLong(sizeIndex).takeIf { it >= 0 }
            }
        }
        val mime = resolver.getType(uri) ?: "application/octet-stream"
        return AttachmentSource(name, mime, size) { resolver.openInputStream(uri) ?: throw IllegalArgumentException("The selected document could not be opened.") }
    }
}
