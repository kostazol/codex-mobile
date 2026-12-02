package dev.codex.mobile

import kotlinx.serialization.Serializable

/** Only public identity and confirmed source metadata cross external-Activity recreation. */
internal data class MessageDownloadRequest(
    val owner: MessageMediaUiOwner,
    val target: MessageMediaTarget,
    val name: String,
    val mimeType: String?,
) {
    fun matches(current: MessageMediaUiOwner) = current.matchesDownload(owner, target)
}

internal data class ConfirmedMessageDownload(val request: MessageDownloadRequest, val metadata: AttachmentDownloadMetadata) {
    fun savedState(): String {
        require(request.owner.selectedId == request.target.threadId)
        require(metadata.sizeBytes >= 0 && (metadata.target == null || metadata.target == request.target))
        return WireJson.encodeToString(SavedMessageDownload(1, SavedDownloadOwner(request.owner),
            SavedDownloadTarget(request.target), request.name, request.mimeType, metadata.name,
            metadata.sizeBytes, metadata.sourceItemId, metadata.target?.let(::SavedDownloadTarget)))
    }
}

internal fun restoreMessageDownload(value: String): ConfirmedMessageDownload? {
    if (value.length > 32 * 1024) return null
    return runCatching {
        val saved = WireJson.decodeFromString<SavedMessageDownload>(value)
        require(saved.schemaVersion == 1 && saved.sizeBytes >= 0)
        val target = saved.target.restore()
        val owner = saved.owner.restore()
        val metadataTarget = saved.metadataTarget?.restore()
        require(owner.selectedId == target.threadId && (metadataTarget == null || metadataTarget == target))
        ConfirmedMessageDownload(MessageDownloadRequest(owner, target, saved.name, saved.mimeType),
            AttachmentDownloadMetadata(saved.metadataName, saved.sizeBytes, saved.sourceItemId, metadataTarget))
    }.getOrNull()
}

@Serializable private data class SavedMessageDownload(
    val schemaVersion: Int,
    val owner: SavedDownloadOwner,
    val target: SavedDownloadTarget,
    val name: String,
    val mimeType: String?,
    val metadataName: String,
    val sizeBytes: Long,
    val sourceItemId: String?,
    val metadataTarget: SavedDownloadTarget?,
)

@Serializable private data class SavedDownloadOwner(
    val origin: String,
    val serverId: String?,
    val accountEpoch: String?,
    val selectedId: String?,
    val preview: SavedDownloadTarget?,
    val active: Boolean,
    val deviceId: String?,
    val downloadSelection: Long,
) {
    constructor(owner: MessageMediaUiOwner) : this(owner.connection.origin, owner.connection.serverId,
        owner.connection.accountEpoch, owner.selectedId, owner.preview?.let(::SavedDownloadTarget),
        owner.active, owner.deviceId, owner.downloadSelection)
    fun restore() = MessageMediaUiOwner(UiConnection(origin, serverId, accountEpoch), selectedId,
        preview?.restore(), active, deviceId, downloadSelection)
}

@Serializable private data class SavedDownloadTarget(val threadId: String, val turnId: String, val messageId: String, val attachmentId: String) {
    constructor(target: MessageMediaTarget) : this(target.threadId, target.turnId, target.messageId, target.attachmentId)
    fun restore() = MessageMediaTarget(threadId, turnId, messageId, attachmentId)
}
