package dev.codex.mobile

import java.io.OutputStream

internal data class MessageMediaUiOwner(val connection: UiConnection, val selectedId: String?,
    val preview: MessageMediaTarget?, val active: Boolean, val deviceId: String? = null, val downloadSelection: Long = 0) {
    fun matchesDownload(expected: MessageMediaUiOwner, target: MessageMediaTarget) =
        connection == expected.connection && deviceId == expected.deviceId && downloadSelection == expected.downloadSelection &&
            selectedId == target.threadId && expected.selectedId == target.threadId
}

internal data class MessageMediaUiState(
    val owner: MessageMediaUiOwner,
    val messageMedia: Map<MessageMediaTarget, MessageMediaState>,
    val theme: String,
    val previewAttachment: MessageAttachment?,
) {
    val selectedId get() = owner.selectedId
    val mediaPreview get() = owner.preview
    val mediaActive get() = owner.active
}

internal fun ScreenState.messageMediaUiOwner() = MessageMediaUiOwner(uiConnection(), selectedId, mediaPreview, mediaActive, session?.deviceId)
internal fun ScreenState.messageMediaUi(includePreview: Boolean = false) = MessageMediaUiState(messageMediaUiOwner(), messageMedia, theme,
    mediaPreview?.takeIf { includePreview }?.let { messageAttachment(this, it) })

internal interface MessageMediaUiActions {
    fun currentMessageMediaOwner(): MessageMediaUiOwner
    fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String)
    fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String)
    fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String)
    fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String)
    fun closeMessagePreview()
    suspend fun readMessageDownloadMetadata(owner: MessageMediaUiOwner, target: MessageMediaTarget): AttachmentDownloadMetadata =
        throw ApiFailure(501, "This attachment cannot be downloaded.")
    suspend fun enqueueMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget, sourceItemId: String,
        metadata: AttachmentDownloadMetadata?, enqueue: (SystemMessageDownloadRequest) -> Unit) {
        throw ApiFailure(501, "System attachment downloads are unavailable.")
    }
    suspend fun saveMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget,
        metadata: AttachmentDownloadMetadata, openOutput: () -> OutputStream) {
        throw ApiFailure(501, "This attachment cannot be downloaded.")
    }
}

internal class ControllerMessageMediaUiActions(private val controller: MobileController) : MessageMediaUiActions {
    override fun currentMessageMediaOwner() = controller.messageMediaOwner()
    override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) { controller.requestMessageMedia(turnId, messageId, attachmentId) }
    override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) { controller.releaseMessageMedia(turnId, messageId, attachmentId) }
    override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) { controller.retryMessageMedia(turnId, messageId, attachmentId) }
    override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) { controller.previewMessageAttachment(turnId, messageId, attachmentId) }
    override fun closeMessagePreview() { controller.closeMessagePreview() }
    override suspend fun readMessageDownloadMetadata(owner: MessageMediaUiOwner, target: MessageMediaTarget): AttachmentDownloadMetadata =
        controller.readMessageDownloadMetadata(owner, target)
    override suspend fun enqueueMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget, sourceItemId: String,
        metadata: AttachmentDownloadMetadata?, enqueue: (SystemMessageDownloadRequest) -> Unit) =
        controller.enqueueMessageDownload(owner, target, sourceItemId, metadata, enqueue)
    override suspend fun saveMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget,
        metadata: AttachmentDownloadMetadata, openOutput: () -> OutputStream) =
        controller.saveMessageDownload(owner, target, metadata, openOutput)
}
