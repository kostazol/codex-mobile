package dev.codex.mobile

import java.io.InputStreamReader
import java.nio.charset.CharacterCodingException

internal const val MAX_MESSAGE_MEDIA_BYTES = 8 * 1024 * 1024
internal const val MAX_MESSAGE_FILE_PREVIEW_BYTES = 20 * 1024 * 1024
internal const val MAX_MESSAGE_MEDIA_CACHE_BYTES = 16 * 1024 * 1024
internal const val HISTORY_PROJECTION_VERSION = 10

private val visualizationLinkTarget = Regex("codex-visualization:[a-f0-9]{64}")

internal fun MessageAttachment.isVisualization() =
    kind == "file" && linkTarget?.matches(visualizationLinkTarget) == true

internal val Message.mediaDescriptors: List<MessageAttachment>
    get() = attachments + additionalWorkspaceLinks

internal val Message.hasOmittedMedia: Boolean
    get() = additionalWorkspaceLinksTruncated ?: attachmentsTruncated

internal fun MessageAttachment.previewByteLimit() =
    if (kind == "file" && !isVisualization()) MAX_MESSAGE_FILE_PREVIEW_BYTES else MAX_MESSAGE_MEDIA_BYTES

internal fun MessageMediaBody.isVisualizationHtml() =
    mimeType?.substringBefore(';')?.trim()?.equals("text/html", ignoreCase = true) == true &&
        bytes.isNotEmpty() && bytes.size <= MAX_MESSAGE_MEDIA_BYTES

private val pdfSignature = "%PDF-".toByteArray()
private val textPreviewExtensions = setOf("txt", "log", "md", "json", "csv", "yaml", "yml", "ts", "tsx",
    "js", "jsx", "cjs", "mjs", "kt", "java", "cs", "py", "xml", "toml", "sh", "ps1")

/** Downloads use octet-stream. Classify the verified bytes for the local viewer. */
internal fun previewMediaMime(attachment: MessageAttachment, name: String, bytes: ByteArray): String {
    if (attachment.isVisualization()) return "text/html"
    if (attachment.kind == "image") {
        return messageImageMime(bytes)
            ?: throw ApiFailure(415, "This image is not a supported PNG, JPEG, GIF or WebP file.", code = "attachment_format_unsupported")
    }
    if (name.substringAfterLast('.', "").lowercase() in textPreviewExtensions && bytes.isPreviewText()) return "text/plain"
    if (bytes.size >= pdfSignature.size && pdfSignature.indices.all { bytes[it] == pdfSignature[it] }) return "application/pdf"
    return "application/octet-stream"
}

private fun ByteArray.isPreviewText(): Boolean {
    if (0.toByte() in this) return false
    return try {
        InputStreamReader(inputStream(), Charsets.UTF_8.newDecoder()).use { reader ->
            val buffer = CharArray(4096)
            while (reader.read(buffer) >= 0) Unit
        }
        true
    } catch (_: CharacterCodingException) {
        false
    }
}

internal fun validateActivityImage(item: ActivityItem) {
    item.image?.let { image ->
        require(item.kind == "tool" && image.kind == "image" && image.itemId == item.id && image.linkTarget == null)
        validateMessageAttachments(Message(item.id, "tool", "", attachments = listOf(image)))
    }
}

internal fun validateMessageAttachments(message: Message) {
    require(message.questions.size <= 12 && message.questionReplies.size <= 12)
    require(message.questions.all { it.id.length <= 512 && it.question.length <= 2048 && it.options.size <= 12 && it.options.all { option -> option.length <= 512 } })
    require(message.questionReplies.all { it.questionId.length <= 512 && it.question.length <= 2048 && it.answer.length <= 16000 })
    require(message.attachments.size <= 8 && message.additionalWorkspaceLinks.size <= 8)
    require(message.additionalWorkspaceLinks.all { message.role == "assistant" && !it.linkTarget.isNullOrBlank() })
    val descriptors = message.mediaDescriptors
    require(descriptors.map { it.id }.distinct().size == descriptors.size)
    descriptors.forEach {
        require(it.id.matches(Regex("[a-zA-Z0-9_-]{1,64}")) && it.itemId.isNotBlank() && it.itemId.length <= 512 && it.itemId.none(Char::isISOControl))
        require(it.name.isNotBlank() && it.name.length <= 160 && it.name.none(Char::isISOControl))
        require(it.kind in setOf("image", "file") && (it.size == null || it.size >= 0))
        require(it.mimeType == null || it.mimeType.length <= 128 && it.mimeType.matches(Regex("[a-zA-Z0-9.+-]+/[a-zA-Z0-9.+-]+")))
        require(it.unavailableReason == null || it.unavailableReason.length <= 1024)
        require(it.linkTarget == null || it.linkTarget.length <= 4096 && it.linkTarget.none(Char::isISOControl))
    }
}

internal fun messageAttachment(state: ScreenState, target: MessageMediaTarget): MessageAttachment? {
    if (target.threadId != state.selectedId) return null
    val message = turnEvents(state, target.turnId).mapNotNull { it.message }.find { it.id == target.messageId }
        ?: state.history?.takeIf { it.threadId == target.threadId }?.turns?.find { it.id == target.turnId }?.messages?.find { it.id == target.messageId }
    if (message != null) return runCatching {
        validateMessageAttachments(message)
        message.mediaDescriptors.find { it.id == target.attachmentId }
    }.getOrNull()
    val activity = turnEvents(state, target.turnId).mapNotNull { it.activity }.find { it.id == target.messageId }
        ?: state.history?.takeIf { it.threadId == target.threadId }?.turns?.find { it.id == target.turnId }?.activity?.find { it.id == target.messageId }
        ?: state.activity?.takeIf { it.threadId == target.threadId && it.turnId == target.turnId }?.items?.find { it.id == target.messageId }
    return activity?.let { runCatching { validateActivityImage(it); it.image?.takeIf { image -> image.id == target.attachmentId } }.getOrNull() }
}

/** Generic workspace-file descriptors may carry images with octet-stream MIME. */
internal fun messageImageMime(bytes: ByteArray): String? {
    fun signature(offset: Int, vararg values: Int) = bytes.size >= offset + values.size && values.indices.all { (bytes[offset + it].toInt() and 255) == values[it] }
    return when {
        bytes.size >= 24 && signature(0, 137, 80, 78, 71, 13, 10, 26, 10) && signature(12, 73, 72, 68, 82) -> "image/png"
        bytes.size >= 4 && signature(0, 255, 216, 255) -> "image/jpeg"
        bytes.size >= 13 && (signature(0, 71, 73, 70, 56, 55, 97) || signature(0, 71, 73, 70, 56, 57, 97)) -> "image/gif"
        bytes.size >= 16 && signature(0, 82, 73, 70, 70) && signature(8, 87, 69, 66, 80, 86, 80, 56) && (bytes[15].toInt() and 127) in setOf(32, 76, 88) -> "image/webp"
        else -> null
    }
}

internal fun previewImageBody(attachment: MessageAttachment, body: MessageMediaBody?): MessageMediaBody? =
    body?.takeIf { it.bytes.size <= MAX_MESSAGE_MEDIA_BYTES && (attachment.kind == "image" || messageImageMime(it.bytes) != null) }
