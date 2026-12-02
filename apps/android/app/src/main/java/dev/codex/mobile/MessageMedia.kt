package dev.codex.mobile

internal const val MAX_MESSAGE_MEDIA_BYTES = 8 * 1024 * 1024
internal const val MAX_MESSAGE_MEDIA_CACHE_BYTES = 16 * 1024 * 1024
internal const val HISTORY_PROJECTION_VERSION = 8

private val visualizationLinkTarget = Regex("codex-visualization:[a-f0-9]{64}")

internal fun MessageAttachment.isVisualization() =
    kind == "file" && linkTarget?.matches(visualizationLinkTarget) == true

internal fun MessageMediaBody.isVisualizationHtml() =
    mimeType?.substringBefore(';')?.trim()?.equals("text/html", ignoreCase = true) == true &&
        bytes.isNotEmpty() && bytes.size <= MAX_MESSAGE_MEDIA_BYTES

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
    require(message.attachments.size <= 8 && message.attachments.map { it.id }.distinct().size == message.attachments.size)
    message.attachments.forEach {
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
    if (message != null) return runCatching { validateMessageAttachments(message); message.attachments.find { it.id == target.attachmentId } }.getOrNull()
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
