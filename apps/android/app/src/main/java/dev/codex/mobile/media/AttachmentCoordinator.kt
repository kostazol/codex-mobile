package dev.codex.mobile

import java.util.UUID
import java.util.concurrent.atomic.AtomicLong
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit

internal interface AttachmentStorage {
    fun attachments(threadId: String?): List<Attachment>
    suspend fun commitAttachment(threadId: String, attachment: Attachment, verify: () -> Unit)
    fun removeAttachment(threadId: String, attachmentId: String)
}
internal data class AttachmentContext(val threadId: String?, val isSubagent: Boolean, val editingQueue: Boolean,
    val commandPending: Boolean, val composer: ComposerOptions?, val capabilities: Capabilities?,
    val previewOwner: List<String?> = emptyList())
internal data class AttachmentObservation(val threadId: String? = null, val attachments: List<DraftAttachment> = emptyList())

/** Transfer sources and completed-but-unsaved results are volatile and connection-owned. */
internal class AttachmentCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: AttachmentStorage,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val context: () -> AttachmentContext,
    private val scheduleSave: () -> Unit,
    private val reportError: (String?) -> Unit,
    private val revoked: suspend (String?) -> Unit,
    private val changed: (AttachmentObservation) -> Unit,
    private val metadataCommitted: () -> Unit = {},
    private val previews: DraftAttachmentPreviews = DraftAttachmentPreviews()
) {
    private sealed interface Phase {
        data object Uploading : Phase
        data class Saving(val attachment: Attachment) : Phase
        data class UploadFailed(val message: String) : Phase
        data class SaveFailed(val attachment: Attachment, val message: String) : Phase
    }
    private class Transfer(val id: String, val threadId: String, val source: AttachmentSource,
        val previewOwner: List<String?>, var phase: Phase = Phase.Uploading, val bytes: AtomicLong = AtomicLong(), var job: Job? = null)
    private class Owner {
        val slots = Semaphore(2)
        val transfers = linkedMapOf<String, Transfer>()
        val removals = mutableMapOf<String, Job>()
    }
    private var owner = Owner()
    private val mutable = MutableStateFlow(AttachmentObservation())
    val state = mutable.asStateFlow()
    private fun completed(phase: Phase) = when (phase) { is Phase.Saving -> phase.attachment; is Phase.SaveFailed -> phase.attachment; else -> null }
    fun visible(threadId: String?): List<DraftAttachment> = storage.attachments(threadId).map {
        DraftAttachment(it.id, it.name, it.mimeType, it.size, error = if (it.expiresAt <= now()) "Expired. Remove this file and select it again." else null, expiresAt = it.expiresAt)
    } + owner.transfers.values.filter { it.threadId == threadId }.map { transfer ->
        val phase = transfer.phase
        val error = when (phase) { is Phase.UploadFailed -> phase.message; is Phase.SaveFailed -> phase.message; else -> null }
        DraftAttachment(transfer.id, transfer.source.name, transfer.source.mimeType, transfer.source.size ?: 0,
            uploading = phase == Phase.Uploading || phase is Phase.Saving, error = error, uploadedBytes = transfer.bytes.get())
    }
    private fun publish() {
        val id = context().threadId
        val next = AttachmentObservation(id, visible(id)); mutable.value = next; changed(next)
    }
    fun select() = publish()
    fun clear(except: Job? = null) {
        val retired = owner; owner = Owner()
        (retired.transfers.values.mapNotNull { it.job } + retired.removals.values).filter { it != except }.forEach { it.cancel() }
        mutable.value = AttachmentObservation()
    }
    fun attach(source: AttachmentSource) {
        val reading = context(); val id = reading.threadId ?: return; val options = reading.composer ?: return
        if (reading.isSubagent || reading.editingQueue || reading.commandPending || reading.capabilities?.attachments != true || options.fileUpload?.protocol != "chunks-v1") return
        if (visible(id).size >= options.attachmentCount) { reportError("Attach up to ${options.attachmentCount} files per message."); return }
        val maximum = options.attachmentMaximum
        if (maximum != null && (maximum == 0L || (source.size ?: 0) > maximum)) { reportError("The PC server allows ${maximum / 1024} KiB per file."); return }
        val transfer = Transfer(UUID.randomUUID().toString(), id, source.copy(name = source.name.take(MAX_ATTACHMENT_NAME_LENGTH).ifBlank { "Attachment" }), reading.previewOwner)
        owner.transfers[transfer.id] = transfer; reportError(null); start(owner, transfer)
    }
    fun retry(transferId: String) {
        val transfer = owner.transfers[transferId] ?: return
        if (transfer.job != null || context().threadId != transfer.threadId) return
        val options = context().composer ?: return
        if (completed(transfer.phase) == null && options.fileUpload?.protocol != "chunks-v1") return
        start(owner, transfer)
    }
    private fun start(requestOwner: Owner, transfer: Transfer) {
        val known = completed(transfer.phase)
        transfer.phase = known?.let { Phase.Saving(it) } ?: Phase.Uploading
        publish()
        val job = scope.launch(start = CoroutineStart.LAZY) {
            val executing = currentCoroutineContext()[Job]!!
            fun current() {
                executing.ensureActive()
                if (requestOwner !== owner || requestOwner.transfers[transfer.id] !== transfer) throw CancellationException("Upload owner changed.")
            }
            try {
                val attachment = known ?: requestOwner.slots.withPermit {
                    current()
                    val capture = transfer.source.takeIf { (it.size ?: 0) <= MAX_MESSAGE_FILE_PREVIEW_BYTES }?.let(::DraftPreviewCapture)
                    val uploaded = sessions.authorized { token -> uploadSource(token, capture?.source ?: transfer.source, transfer.id) { bytes ->
                        transfer.bytes.updateAndGet { maxOf(it, bytes) }
                        scope.launch { if (requestOwner === owner && requestOwner.transfers[transfer.id] === transfer) publish() }
                    } }
                    current()
                    transfer.phase = Phase.Saving(uploaded)
                    capture?.verified(uploaded.size)?.let { previews.remember(transfer.previewOwner, transfer.threadId, uploaded.id, it) }
                    uploaded
                }
                current(); transfer.phase = Phase.Saving(attachment); publish()
                storage.commitAttachment(transfer.threadId, attachment, ::current)
                current(); metadataCommitted(); requestOwner.transfers.remove(transfer.id); publish()
            } catch (failure: Exception) {
                if (failure is CancellationException) throw failure
                if (requestOwner !== owner || requestOwner.transfers[transfer.id] !== transfer) return@launch
                if (failure is ApiFailure && failure.status == 401) { revoked(failure.message); return@launch }
                val result = completed(transfer.phase)
                val message = failure.message ?: "Upload failed. Remove the file and try again."
                transfer.phase = if (result == null) Phase.UploadFailed(message) else Phase.SaveFailed(result, message)
                publish()
            } finally {
                if (transfer.job == executing) transfer.job = null
            }
        }
        transfer.job = job; job.start()
    }
    suspend fun preview(threadId: String, attachmentId: String): DraftPreviewContent? {
        val reading = context()
        if (reading.threadId != threadId || reading.isSubagent || reading.editingQueue) return null
        val requestOwner = owner
        val attachment = storage.attachments(threadId).find { it.id == attachmentId } ?: return null
        fun isCurrent(): Boolean {
            val latest = context()
            return requestOwner === owner && latest.threadId == threadId && latest.previewOwner == reading.previewOwner &&
                !latest.isSubagent && !latest.editingQueue && attachment in storage.attachments(threadId)
        }
        val body = previews.read(reading.previewOwner, threadId, attachment) ?: return null
        return DraftPreviewContent(body, ::isCurrent).takeIf { isCurrent() }
    }
    fun remove(attachmentId: String) {
        val reading = context(); val id = reading.threadId ?: return
        if (reading.isSubagent || reading.editingQueue || reading.commandPending) return
        val requestOwner = owner
        val transfer = requestOwner.transfers[attachmentId]?.takeIf { it.threadId == id }
        if (transfer != null) {
            requestOwner.transfers.remove(attachmentId); transfer.job?.cancel()
            val removal = scope.launch(start = CoroutineStart.LAZY) {
                try {
                    // Capture authorization before waiting, never after a possible re-pair.
                    sessions.authorized { token ->
                        transfer.job?.join(); currentCoroutineContext().ensureActive()
                        if (requestOwner !== owner) throw CancellationException("Upload owner changed.")
                        cancelUpload(token, attachmentId)
                    }
                } catch (failure: Exception) {
                    if (failure is CancellationException) throw failure
                    // Best-effort server cleanup does not change the local removal.
                } finally {
                    if (requestOwner.removals[attachmentId] == currentCoroutineContext()[Job]) requestOwner.removals.remove(attachmentId)
                }
            }
            requestOwner.removals[attachmentId] = removal; removal.start()
        }
        storage.removeAttachment(id, attachmentId); publish(); scheduleSave()
        val previewId = transfer?.let { completed(it.phase)?.id } ?: attachmentId
        scope.launch { previews.discard(reading.previewOwner, id, previewId) }
    }
}
