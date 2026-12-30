package dev.codex.mobile

import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

internal interface QueueStorage {
    fun pendingQueueMutation(threadId: String?): PendingQueueMutation?
    fun submittedQueueEdit(threadId: String?): SubmittedQueueEdit?
    val pendingQueueMutationCount: Int
    suspend fun reserveQueueMutation(threadId: String, pending: PendingQueueMutation,
        submitted: () -> SubmittedQueueEdit? = { null }, verify: () -> Unit = {}): Boolean
    suspend fun commitReconciledQueueMutation(threadId: String, pending: PendingQueueMutation, confirmed: Boolean = true, verify: () -> Unit)
    suspend fun discardSubmittedQueueEdit(threadId: String, contextId: String, verify: () -> Unit)
    fun removeQueueMutation(threadId: String, operationId: String)
    fun markQueueMutationUncertain(threadId: String, pending: PendingQueueMutation)
}
internal data class QueueContext(val threadId: String?, val visible: Boolean, val isSubagent: Boolean,
    val capabilities: Capabilities?, val commandPending: Boolean, val commandRunning: Boolean,
    val pendingSend: Boolean, val pendingStop: Boolean, val recording: RecordedDictationState?, val queueOnly: Boolean = false)
internal data class QueueObservation(val page: QueuePage? = null, val busy: Boolean = false, val current: Boolean = false,
    val error: String? = null, val mutating: Boolean = false, val pending: Boolean = false,
    val uncertain: Boolean = false, val mutationError: String? = null, val edit: QueueEditState? = null,
    val compatibilityIssue: DesktopCompatibilityIssue? = null, val mutationCompatibilityIssue: DesktopCompatibilityIssue? = null,
    val backgroundRetry: Boolean = false)

internal fun List<QueueItem>.canMoveQueueItem(from: Int, to: Int): Boolean =
    from in indices && to in indices && (minOf(from, to)..maxOf(from, to)).all { this[it].canMutate }

internal fun QueueItem.isRecoverableSavedRow(): Boolean = state == "queued" || (state == "failed" && canSendNow)

internal const val QUEUE_EDIT_CHANGED = "This message changed on the computer. Copy your edits, cancel editing, then reopen the message."
internal const val QUEUE_EDIT_GONE = "This message left the queue. Copy your edits before you cancel editing."
internal const val QUEUE_EDIT_RECOVERABLE = "The edit was not confirmed. Check the saved message before making another change."
internal const val QUEUE_EDIT_LOCKED = "This message can no longer be edited. Copy your edits before you cancel editing."

private fun QueueItem.matchesOriginal(original: QueueItem): Boolean =
    id == original.id && createdAt == original.createdAt && message == original.message &&
        attachments == original.attachments && previewAttachments == original.previewAttachments

private val QueueItem.canEdit get() = state == "queued" && canMutate && editable

private fun QueueEditState.matchesRequest(id: String, request: QueueMutation): Boolean =
    request.action == "edit" && threadId == id && itemId == request.itemId &&
        revision == request.expectedRevision && text == request.text

// The revision covers the whole queue. Follow a waiting row across changes to its
// neighbors or send-now availability, never across a different or missing original.
private fun QueueObservation.editAfterRefresh(next: QueuePage): QueueEditState? {
    val editor = edit ?: return null
    if (editor.originalChanged || editor.threadId != next.threadId) return editor
    val row = next.items.singleOrNull { it.id == editor.itemId }
    if (row == null || !row.canEdit || !row.matchesOriginal(editor.item)) return editor.copy(originalChanged = true)
    // Keep the exact revision for acknowledgement, including while a retry is pending.
    if (pending || mutating || uncertain || editor.revision == next.revision) return editor
    return editor.copy(revision = next.revision, item = row)
}

private fun QueueObservation.settledMutation(next: QueuePage, request: QueueMutation, confirmed: Boolean, visible: Boolean): QueueObservation {
    val matchingEdit = edit?.matchesRequest(next.threadId, request) == true
    return copy(page = next, current = visible, error = null, compatibilityIssue = null, backgroundRetry = false,
        pending = false, uncertain = false,
        edit = if (matchingEdit && confirmed) null else editAfterRefresh(next)?.let {
            if (matchingEdit && !confirmed) it.copy(originalChanged = true, recoveryRequired = true) else it
        },
        mutationError = if (matchingEdit && !confirmed) QUEUE_EDIT_RECOVERABLE else null,
        mutationCompatibilityIssue = null)
}

internal fun queueEditProblem(view: QueueObservation, threadId: String?, isSubagent: Boolean, capabilities: Capabilities?): String? {
    val edit = view.edit ?: return null
    if (edit.threadId != threadId || isSubagent) return "This queued editor is no longer available. Cancel editing to return to your draft."
    if (capabilities?.messageQueue != true) return "The Codex queue is unavailable for editing."
    if (view.pending || view.mutating) return view.mutationError ?: "Confirming this queue change. Your independent draft is safe."
    if (edit.recoveryRequired) return QUEUE_EDIT_RECOVERABLE
    val page = view.page?.takeIf { it.threadId == edit.threadId && view.current } ?: return view.error ?: "Refresh the Mobile queue before saving this edit."
    val item = page.items.find { it.id == edit.itemId } ?: return QUEUE_EDIT_GONE
    if (!item.canEdit) return QUEUE_EDIT_LOCKED
    if (edit.originalChanged || page.revision != edit.revision || !item.matchesOriginal(edit.item)) return QUEUE_EDIT_CHANGED
    return view.mutationError
}

/** Observations follow the selected view; explicit writes survive chat/background changes. */
internal class QueueCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: QueueStorage,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val context: () -> QueueContext,
    private val persistLatest: suspend () -> Unit,
    private val scheduleSave: () -> Unit,
    private val snapshotChanged: () -> Unit,
    private val cancelQueuedRecording: () -> Unit,
    private val revoked: suspend (String?) -> Unit,
    private val storageFailed: () -> Unit,
    private val changed: (QueueObservation) -> Unit
) {
    private class ReadOwner { var read: Job? = null; var poll: Job? = null; val retry = ReadRetryBackoff() }
    private class WriteOwner {
        val jobs = mutableMapOf<String, Job>()
        val discardedEditors = mutableSetOf<String>()
        val cancellingEditors = mutableMapOf<String, Job>()
    }
    private var reads = ReadOwner()
    private var writes = WriteOwner()
    private val mutable = MutableStateFlow(QueueObservation())
    val state = mutable.asStateFlow()
    private var view: QueueObservation
        get() = mutable.value
        set(value) { mutable.value = value; changed(value) }
    private fun restoredEditor(id: String?): QueueEditState? = storage.submittedQueueEdit(id)?.editor?.copy(originalChanged = true)
    fun isMutating(threadId: String?) = writes.jobs[threadId]?.isActive == true
    fun select() {
        stopObservation()
        val id = context().threadId; val pending = storage.pendingQueueMutation(id)
        val correction = storage.submittedQueueEdit(id)?.takeIf { pending == null || it.operationId == pending.request.operationId }
        view = QueueObservation(mutating = isMutating(id), pending = pending != null, uncertain = pending?.uncertain == true,
            // A restored correction is copyable, but cannot prove that its
            // original queue row remained unchanged while the editor was away.
            edit = correction?.editor?.copy(originalChanged = true),
            mutationError = if (pending?.uncertain == true) "The queue change could not be confirmed. Check the Mobile queue before making another change." else if (pending != null) "Retry the last queue change to check its saved receipt." else if (correction?.editor?.recoveryRequired == true) QUEUE_EDIT_RECOVERABLE else null)
    }
    fun stopObservation(except: Job? = null) {
        val prior = reads; reads = ReadOwner()
        listOfNotNull(prior.read, prior.poll).filter { it != except }.forEach { it.cancel() }
        view = view.copy(busy = false, current = false)
    }
    fun clear(except: Job? = null) {
        val prior = writes; writes = WriteOwner()
        (prior.jobs.values.toList() + prior.cancellingEditors.values.toList()).filter { it != except }.forEach { it.cancel() }
        stopObservation(except); view = QueueObservation()
    }
    suspend fun awaitRead() { reads.read?.join() }
    fun startPolling() {
        reads.poll?.cancel(); reads.retry.reset()
        val reading = context()
        if (reading.isSubagent || reading.capabilities?.messageQueue != true) { view = view.copy(page = null, current = false, error = null); return }
        val requestOwner = reads
        val job = scope.launch(start = CoroutineStart.LAZY) {
            while (requestOwner === reads && context().visible && context().threadId != null && context().capabilities != null) {
                load(background = true)
                delay(if (view.page?.items?.any { it.state in setOf("queued", "dispatching") } == true) 1000 else 5000)
            }
        }
        requestOwner.poll = job; job.start()
    }
    fun refresh() {
        reads.retry.reset()
        if (!view.pending) view = view.copy(mutationError = null)
        load()
    }
    fun refreshOwnership() {
        invalidateRead()
        reads.retry.reset()
        view = view.copy(busy = false, current = false)
        load()
    }
    private fun invalidateRead() { val prior = reads.read; reads.read = null; prior?.cancel() }
    private fun load(background: Boolean = false) {
        val reading = context(); val id = reading.threadId ?: return; val requestOwner = reads
        if (!reading.visible || reading.isSubagent || reading.capabilities?.messageQueue != true || requestOwner.read?.isActive == true || isMutating(id) || !requestOwner.retry.canRead(now())) return
        val current = view.page?.takeIf { it.threadId == id }
        val job = scope.launch(start = CoroutineStart.LAZY) {
            val runningJob = currentCoroutineContext()[Job]
            fun currentOwner() = requestOwner === reads && requestOwner.read == runningJob && runningJob?.isActive == true && context().threadId == id
            view = view.copy(busy = true)
            try {
                val verifySession = sessions.captureOwner()
                val response = sessions.authorized { queue(it, id, current?.revision) }
                if (!currentOwner()) return@launch
                val next = response.body ?: current ?: throw ApiFailure(502, "The PC returned no Mobile queue.")
                validateQueuePage(next, id); requestOwner.retry.reset()
                val uncertain = storage.pendingQueueMutation(id)?.takeIf { it.uncertain }
                val receipt = uncertain?.let { pending ->
                    next.reconciledOperations.singleOrNull { it.operationId == pending.request.operationId }
                }
                val matchedMutation = uncertain?.takeIf { receipt != null }
                val confirmed = receipt?.outcome in setOf("accepted", "queued", "delivered")
                if (matchedMutation != null) {
                    try {
                        storage.commitReconciledQueueMutation(id, matchedMutation, confirmed) {
                            verifySession()
                            if (!currentOwner() || storage.pendingQueueMutation(id) !== matchedMutation)
                                throw CancellationException("The queue receipt owner or reservation changed.")
                        }
                    } catch (failure: Exception) {
                        if (failure is CancellationException) throw failure
                        if (!currentOwner()) return@launch
                        view = view.copy(current = false, error = "Could not save the queue receipt. Refresh the queue to retry.", backgroundRetry = false)
                        return@launch
                    }
                }
                if (!currentOwner()) return@launch
                view = if (matchedMutation == null) view.copy(page = next, edit = view.editAfterRefresh(next), current = true,
                    error = null, compatibilityIssue = null, backgroundRetry = false) else {
                    // Desktop may already have replaced the item ID. Settle the
                    // editor against the saved request only after the durable commit.
                    view.copy(edit = view.edit ?: restoredEditor(id))
                        .settledMutation(next, matchedMutation.request, confirmed, visible = true)
                }
                snapshotChanged()
            } catch (failure: Exception) {
                if (failure is CancellationException) throw failure
                if (!currentOwner()) return@launch
                if (failure is ApiFailure && failure.status == 401) revoked(failure.message)
                else {
                    requestOwner.retry.failed(failure, now())
                    view = view.copy(current = false, error = failure.message ?: "The Mobile queue could not be refreshed.",
                        backgroundRetry = background && failure.isTransientReadFailure(),
                        compatibilityIssue = desktopCompatibilityIssue(failure) ?: view.compatibilityIssue)
                }
            } finally {
                if (requestOwner.read == currentCoroutineContext()[Job]) { requestOwner.read = null; if (requestOwner === reads) view = view.copy(busy = false) }
            }
        }
        requestOwner.read = job; job.start()
    }
    fun beginEdit(itemId: String) {
        val reading = context(); val id = reading.threadId ?: return
        if (view.edit != null || reading.isSubagent || view.pending || view.mutating || reading.commandPending) return
        if (reading.recording != null) { view = view.copy(mutationError = "Finish or discard dictation before editing a queued message."); return }
        val page = view.page?.takeIf { it.threadId == id && view.current }
        if (page == null) { view = view.copy(mutationError = "Refresh the Mobile queue before editing it."); return }
        if (reading.capabilities?.messageQueue != true) return
        val item = page.items.find { it.id == itemId } ?: return
        if (!item.canMutate) return
        if (item.state != "queued" || !item.editable) { view = view.copy(mutationError = "This queued message cannot be edited in its current state."); return }
        view = view.copy(edit = QueueEditState(id, itemId, item.message.text, page.revision, item, UUID.randomUUID().toString()), mutationError = null)
    }
    fun editText(text: String) {
        val reading = context(); val edit = view.edit ?: return
        if (edit.threadId != reading.threadId || reading.isSubagent || view.pending || view.mutating || edit.recoveryRequired) return
        if (reading.recording != null && !reading.recording.canEditDraft) return
        view = view.copy(edit = edit.copy(text = text))
    }
    fun cancelEdit() {
        val edit = view.edit ?: return
        if (context().recording?.target?.queueEditContextId == edit.contextId) cancelQueuedRecording()
        val id = edit.threadId; val requestOwner = writes
        if (storage.submittedQueueEdit(id)?.editor?.contextId != edit.contextId && !isMutating(id)) {
            view = view.copy(edit = null)
            return
        }
        if (requestOwner.cancellingEditors[edit.contextId]?.isActive == true) return
        requestOwner.discardedEditors.add(edit.contextId)
        val verifySession = sessions.captureOwner()
        scope.launch(start = CoroutineStart.UNDISPATCHED) {
            val runningJob = requireNotNull(currentCoroutineContext()[Job])
            requestOwner.cancellingEditors[edit.contextId] = runningJob
            try {
                // Closing an editor never cancels its pending native operation.
                // Persist only the correction's dismissal, including while its receipt is in flight.
                storage.discardSubmittedQueueEdit(id, edit.contextId) {
                    verifySession()
                    if (requestOwner !== writes) throw CancellationException("The queue owner changed.")
                }
                if (requestOwner === writes && context().threadId == id && view.edit?.contextId == edit.contextId) {
                    view = view.copy(edit = null, mutationError = view.mutationError.takeUnless { !view.pending && it == QUEUE_EDIT_RECOVERABLE })
                }
            } catch (failure: Exception) {
                requestOwner.discardedEditors.remove(edit.contextId)
                if (failure is CancellationException) throw failure
                if (requestOwner === writes) storageFailed()
            } finally {
                if (requestOwner.cancellingEditors[edit.contextId] === runningJob) requestOwner.cancellingEditors.remove(edit.contextId)
                if (!isMutating(id)) requestOwner.discardedEditors.remove(edit.contextId)
            }
        }
    }
    fun saveEdit() {
        val edit = view.edit ?: return; val reading = context()
        if (writes.cancellingEditors[edit.contextId]?.isActive == true) return
        if (edit.text.draftProblem() != null) return
        if ((edit.text.isBlank() && edit.item.attachments.isEmpty()) || queueEditProblem(view, reading.threadId, reading.isSubagent, reading.capabilities) != null || reading.recording != null || reading.pendingSend || reading.pendingStop || reading.commandRunning) return
        mutate("edit", edit.itemId, edit.text, fromEditor = true)
    }
    fun mutate(action: String, itemId: String?, text: String? = null, index: Int? = null, reviewed: Boolean = false, fromEditor: Boolean = false) {
        val reading = context(); val id = reading.threadId ?: return
        // Current native items carry their own send authority in the queue page.
        if (reading.queueOnly && action == "send_saved_now") return
        if ((view.edit != null && !fromEditor) || reading.isSubagent || storage.pendingQueueMutation(id) != null || isMutating(id)) return
        if (reading.capabilities?.messageQueue != true) { view = view.copy(mutationError = "The Codex queue is unavailable."); return }
        val page = view.page?.takeIf { it.threadId == id && view.current } ?: run { view = view.copy(mutationError = "Refresh the Mobile queue before changing it."); return }
        if (storage.pendingQueueMutationCount >= 20) { view = view.copy(mutationError = "Resolve pending queue changes in other chats first."); return }
        val legacy = action in setOf("migrate", "remove_saved", "send_saved_now")
        val item = (if (legacy) page.legacyItems else page.items).find { it.id == itemId } ?: return
        if (!item.canMutate) return
        if (reading.queueOnly && action == "migrate" && !item.canRestoreToSharedQueue) return
        val removing = action in setOf("remove", "remove_saved")
        val recovering = item.canSendNow && action in setOf("send_now", "migrate", "send_saved_now")
        if (item.state == "dispatching" || (item.state == "uncertain" && !(removing && reviewed)) || (item.state == "failed" && !removing && !recovering)) { view = view.copy(mutationError = if (item.state == "uncertain") "Check delivery before removing this uncertain message." else "This message cannot be changed in its current state."); return }
        if (action in setOf("send_now", "send_saved_now") && !item.canSendNow) { view = view.copy(mutationError = item.sendNowUnavailableReason ?: "Sending this queued message now is unavailable."); return }
        if (action == "edit" && !item.editable) { view = view.copy(mutationError = "This message contains content that cannot be edited here."); return }
        if (action == "move" && !page.hasCompleteOrder) { view = view.copy(mutationError = "The complete queue is needed before reordering."); return }
        if (action == "edit" && (text == null || text.draftProblem() != null || (text.isBlank() && item.attachments.isEmpty()))) { view = view.copy(mutationError = "Enter queued text of up to 16,000 characters."); return }
        if (action == "move" && (index == null || !page.items.canMoveQueueItem(page.items.indexOf(item), index))) return
        val pending = PendingQueueMutation(QueueMutation(UUID.randomUUID().toString(), page.revision, action, itemId, text, index))
        val correction = if (fromEditor) {
            val editor = view.edit?.takeIf { it.matchesRequest(id, pending.request) } ?: return
            SubmittedQueueEdit(pending.request.operationId, editor)
        } else null
        dispatch(id, pending, correction)
    }
    fun retryMutation() {
        val reading = context(); val id = reading.threadId ?: return
        val pending = storage.pendingQueueMutation(id) ?: return
        if (isMutating(id)) return
        if (pending.uncertain) { view = view.copy(mutationError = "Check the Mobile queue and confirm the result before another change."); return }
        val request = pending.request
        if (reading.queueOnly && request.action in setOf("migrate", "send_saved_now")) {
            if (request.action == "migrate" && !view.current) {
                view = view.copy(mutationError = "Refresh the Mobile queue before retrying this saved change.")
                refresh()
                return
            }
            val page = view.page?.takeIf { it.threadId == id && it.revision == request.expectedRevision }
            val authorized = request.action == "migrate" && page?.legacyItems?.any {
                it.id == request.itemId && it.canMutate && it.canRestoreToSharedQueue && it.isRecoverableSavedRow()
            } == true
            if (!authorized) {
                // This saved operation may have been attempted before the authority changed.
                storage.markQueueMutationUncertain(id, pending)
                view = view.copy(uncertain = true, mutationError = "Review this saved queue change before making another change.")
                scheduleSave()
                refresh()
                return
            }
        }
        dispatch(id, pending)
    }
    private fun dispatch(id: String, pending: PendingQueueMutation, correction: SubmittedQueueEdit? = null) {
        val reading = context(); val requestOwner = writes
        if (reading.isSubagent || isMutating(id)) return
        if (reading.capabilities?.messageQueue != true) { view = view.copy(mutationError = "The Codex queue is unavailable. The saved change is still pending."); return }
        invalidateRead()
        view = view.copy(mutating = true, busy = false, uncertain = false, mutationError = null)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            var refreshAfterFailure = false; var dispatched = false; var settlingReceipt = false
            val runningJob = currentCoroutineContext()[Job]
            try {
                val saved = storage.reserveQueueMutation(id, pending, submitted = {
                    correction?.takeUnless { it.editor.contextId in requestOwner.discardedEditors }
                }) {
                    if (requestOwner !== writes) throw CancellationException("The queue owner changed.")
                }
                if (!saved) {
                    if (context().threadId == id) view = view.copy(mutationError = "Local state is full. Resolve pending operations before another queue change.")
                    return@launch
                }
                if (context().threadId == id) view = view.copy(pending = true)
                val verifySession = sessions.captureOwner()
                dispatched = true
                val page = sessions.authorized { changeQueue(it, id, pending.request) }
                if (requestOwner !== writes) return@launch
                validateQueuePage(page, id)
                val receipt = page.reconciledOperations.singleOrNull { it.operationId == pending.request.operationId }
                val confirmed = receipt?.outcome != "recoverable"
                settlingReceipt = true
                storage.commitReconciledQueueMutation(id, pending, confirmed) {
                    verifySession()
                    if (requestOwner !== writes || requestOwner.jobs[id] != runningJob || storage.pendingQueueMutation(id) != pending)
                        throw CancellationException("The queue receipt owner or reservation changed.")
                }
                if (requestOwner !== writes) return@launch
                if (context().threadId == id) {
                    // A reconciled HTTP 200 can prove that the original was
                    // saved for recovery, without confirming the replacement.
                    view = view.copy(edit = view.edit ?: restoredEditor(id))
                        .settledMutation(page, pending.request, confirmed, visible = context().visible)
                }
            } catch (failure: Exception) {
                if (failure is CancellationException) throw failure
                if (requestOwner !== writes) return@launch
                if (failure is ApiFailure && failure.status == 401) { revoked(failure.message); return@launch }
                val refused = !settlingReceipt && failure is ApiFailure && (
                    failure.code in setOf("queue_conflict", "queue_busy", "queue_item_missing", "queue_full", "subagent_read_only", "not_supported", "operation_storage_full", "queue_storage_unavailable", "attachment_admission_failed", "plugin_catalog_unavailable", "composer_settings_conflict") ||
                        (failure.status == 409 && failure.code in setOf("queue_item_unavailable", "queue_edit_unavailable")) ||
                        (failure.status in 400..499 && failure.status !in setOf(409, 429)) ||
                        (pending.request.action == "migrate" && failure.status == 409 && failure.code == "queue_context_unavailable")
                    )
                if (refused) { storage.removeQueueMutation(id, pending.request.operationId); refreshAfterFailure = true }
                else if (dispatched && (settlingReceipt || failure !is ApiFailure || failure.status == 409 || failure.code == "command_outcome_unknown")) storage.markQueueMutationUncertain(id, pending)
                if (context().threadId == id) {
                    if (view.edit == null) restoredEditor(id)?.let { view = view.copy(edit = it) }
                    val edit = view.edit
                    if (settlingReceipt) {
                        view = view.copy(current = false, error = "Could not save the queue receipt. Refresh the queue to retry.", backgroundRetry = false)
                    } else if (dispatched && failure is ApiFailure && failure.status == 409 && failure.code == "queue_conflict" &&
                        edit != null && edit.matchesRequest(id, pending.request)) {
                        // This operation was refused. Only a new tap after the refresh can create another one.
                        view = view.copy(current = false, edit = edit.copy(saveConflict = true))
                    } else {
                        view = view.copy(current = false, mutationError = failure.message ?: "The queue change could not be confirmed. Retry checks the same saved receipt.",
                            mutationCompatibilityIssue = desktopCompatibilityIssue(failure) ?: view.mutationCompatibilityIssue)
                    }
                }
                if (!dispatched) {
                    storageFailed()
                    return@launch
                }
                try { persistLatest() } catch (saveFailure: Exception) {
                    if (saveFailure is CancellationException) throw saveFailure
                    if (requestOwner === writes) storageFailed()
                }
            } finally {
                if (requestOwner.jobs[id] == currentCoroutineContext()[Job]) requestOwner.jobs.remove(id)
                correction?.let { requestOwner.discardedEditors.remove(it.editor.contextId) }
                if (requestOwner === writes && context().threadId == id) {
                    val pending = storage.pendingQueueMutation(id)
                    view = view.copy(mutating = false, pending = pending != null, uncertain = pending?.uncertain == true)
                    if (refreshAfterFailure) { reads.retry.reset(); load() }
                }
            }
        }
        requestOwner.jobs[id] = job; job.start()
    }
    fun confirmMutationReviewed() {
        val id = context().threadId ?: return; val pending = storage.pendingQueueMutation(id) ?: return
        if (!pending.uncertain || isMutating(id)) return
        storage.removeQueueMutation(id, pending.request.operationId)
        view = view.copy(pending = false, uncertain = false, mutationError = null); scheduleSave(); refresh()
    }
}
