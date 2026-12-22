package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import java.util.UUID

/** Owns sent-message editing preview, durable recovery fences, and submission. */
internal class MessageEditCoordinator(
    private val sessions: AuthorizedSession,
    private val scope: CoroutineScope,
    private val state: StateFlow<ScreenState>,
    private val isVisible: () -> Boolean,
    private val canChangeServer: () -> Boolean,
    private val selectionGeneration: () -> Int,
    private val accountGeneration: () -> Int,
    private val readSavedEdits: () -> Map<String, SavedMessageEdit>,
    private val writeSavedEdits: (Map<String, SavedMessageEdit>) -> Unit,
    private val updateState: ((ScreenState) -> ScreenState) -> Unit,
    private val persist: suspend () -> Unit,
    private val scheduleSave: () -> Unit,
    private val onUnauthorized: suspend (String?) -> Unit,
    private val invalidateEditedHistory: (String) -> Unit,
    private val turnEvents: (ScreenState, String) -> List<TimelineEvent>,
) {
    private var job: Job? = null

    fun clear(except: Job? = null) {
        if (job != except) job?.cancel()
        job = null
    }

    fun restore(id: String?) {
        val current = state.value
        val edit = id?.let { readSavedEdits()[it] }?.let {
            MessageEditState(UUID.randomUUID().toString(), current.historyThreadOwner(), it.turnId, it.messageId,
                original = null, text = it.text, visible = false, issue = when (it.recovery) {
                    "uncertain" -> MessageEditIssue.Uncertain
                    "resend" -> MessageEditIssue.Resend
                    else -> null
                })
        }
        updateState { it.copy(messageEdit = edit) }
    }

    private fun sentMessage(current: ScreenState, turnId: String, messageId: String): Message? =
        turnEvents(current, turnId).firstNotNullOfOrNull { it.message?.takeIf { message -> message.id == messageId } }
            ?: current.history?.turns?.firstOrNull { it.id == turnId }?.messages?.firstOrNull { it.id == messageId }

    fun open(owner: HistoryThreadOwner, turnId: String, message: Message) {
        val current = state.value
        if (!isVisible() || !canChangeServer() || current.historyThreadOwner() != owner || job?.isActive == true) return
        val source = sentMessage(current, turnId, message.id) ?: return
        if (source != message || !current.canEditSentMessage(turnId, source)) return
        val edit = current.messageEdit?.copy(original = source.text, visible = true) ?: MessageEditState(
            UUID.randomUUID().toString(), owner, turnId, message.id, source.text, source.text)
        updateState { it.copy(messageEdit = edit) }
        check(edit.contextId)
    }

    fun resume(contextId: String) {
        val edit = active(contextId) ?: return
        if (!isVisible() || !canChangeServer()) return
        updateState { it.copy(messageEdit = edit.copy(visible = true)) }
        if (!edit.recovery) check(contextId)
    }

    private fun active(contextId: String): MessageEditState? = state.value.let { current ->
        current.messageEdit?.takeIf { it.contextId == contextId && it.owner == current.historyThreadOwner() }
    }

    fun close(contextId: String) {
        val edit = active(contextId) ?: return
        if (edit.saving) return
        updateState { it.copy(messageEdit = edit.takeIf { it.recovery || it.text != it.original }?.copy(visible = false)) }
    }

    fun discard(contextId: String) {
        val edit = active(contextId) ?: return
        val id = edit.owner.threadId ?: return
        if (edit.saving || !edit.recovery && edit.text == edit.original) return
        writeSavedEdits(readSavedEdits() - id)
        updateState { it.copy(messageEdit = null) }
        scheduleSave()
    }

    fun editText(contextId: String, text: String) {
        val edit = active(contextId) ?: return
        if (!edit.visible || edit.saving || edit.recovery || text.codePointCount(0, text.length) > 16_000) return
        updateState { it.copy(messageEdit = edit.copy(text = text)) }
        val id = edit.owner.threadId ?: return
        val record = readSavedEdits()[id]?.takeIf { it.recovery == null && it.messageId == edit.messageId && it.turnId == edit.turnId }
            ?: return
        writeSavedEdits(readSavedEdits() + (id to record.copy(text = text)))
        scheduleSave()
    }

    fun check(contextId: String) {
        val edit = active(contextId) ?: return
        val id = edit.owner.threadId ?: return
        if (!isVisible() || !canChangeServer() || !edit.visible || edit.loading || edit.saving || job?.isActive == true) return
        if (edit.recovery) {
            invalidateEditedHistory(id)
            return
        }
        val selection = selectionGeneration()
        updateState { it.copy(messageEdit = edit.copy(preview = null, loading = true, issue = null)) }
        val nextJob = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val preview = sessions.authorized {
                    if (selection != selectionGeneration() || active(contextId)?.visible != true) throw CancellationException()
                    messageEditPreview(it, id, edit.turnId, edit.messageId)
                }
                require(preview.revision.length in 1..128 && preview.revision.isNotBlank() && preview.laterTurnCount >= 0)
                active(contextId)?.let { latest ->
                    if (selection == selectionGeneration()) updateState { it.copy(messageEdit = latest.copy(preview = preview)) }
                }
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (selection == selectionGeneration() && active(contextId) != null) {
                    if (error is ApiFailure && error.status == 401) onUnauthorized(error.message)
                    else active(contextId)?.let { latest ->
                        updateState {
                            it.copy(
                                messageEdit = latest.copy(issue = MessageEditIssue.PreviewUnavailable),
                                composerCompatibilityIssue = desktopCompatibilityIssue(error) ?: it.composerCompatibilityIssue,
                            )
                        }
                    }
                }
            } finally {
                active(contextId)?.let { latest ->
                    updateState { it.copy(messageEdit = latest.copy(loading = false)) }
                }
            }
        }
        job = nextJob
        nextJob.start()
    }

    fun canSave(contextId: String): Boolean {
        val edit = active(contextId) ?: return false
        val current = state.value
        val source = sentMessage(current, edit.turnId, edit.messageId) ?: return false
        return isVisible() && canChangeServer() && current.canEditSentMessage(edit.turnId, source)
    }

    fun save(contextId: String) {
        val edit = active(contextId) ?: return
        val id = edit.owner.threadId ?: return
        val preview = edit.preview ?: return
        if (!edit.visible || !edit.canSave || !canSave(contextId) || job?.isActive == true) return
        if (id !in readSavedEdits() && readSavedEdits().size >= 8) {
            updateState { it.copy(messageEdit = edit.copy(issue = MessageEditIssue.Storage)) }
            return
        }
        val request = MessageEditRequest(UUID.randomUUID().toString(), edit.turnId, edit.messageId, preview.revision, edit.text)
        val fence = SavedMessageEdit(edit.turnId, edit.messageId, edit.text, "uncertain")
        val epoch = accountGeneration()
        val selection = selectionGeneration()
        writeSavedEdits(readSavedEdits() + (id to fence))
        updateState { it.copy(messageEdit = edit.copy(saving = true, issue = null)) }
        val nextJob = scope.launch(start = CoroutineStart.LAZY) {
            var dispatched = false
            fun ownsFence() = epoch == accountGeneration() && readSavedEdits()[id] == fence
            fun settle(issue: MessageEditIssue?, recovery: String? = null) {
                if (!ownsFence()) return
                writeSavedEdits(if (issue == null) readSavedEdits() - id else readSavedEdits() + (id to fence.copy(recovery = recovery)))
                val current = state.value
                val displayed = current.messageEdit
                if (current.selectedId == id && displayed?.turnId == edit.turnId && displayed.messageId == edit.messageId) {
                    updateState {
                        it.copy(messageEdit = issue?.let { resolved ->
                            displayed.copy(saving = false, preview = null, issue = resolved)
                        })
                    }
                }
                if (issue == null || recovery != null) invalidateEditedHistory(id)
                scheduleSave()
            }
            try {
                persist()
                if (!ownsFence()) return@launch
                val result = sessions.authorized {
                    if (dispatched || !ownsFence() || selection != selectionGeneration() || !canSave(contextId)) throw CancellationException()
                    dispatched = true
                    editMessage(it, id, request)
                }
                require(result.operationId == request.operationId && result.action == "edit_message" && result.status in setOf("accepted", "uncertain"))
                if (result.status == "accepted") settle(null) else settle(MessageEditIssue.Uncertain, "uncertain")
            } catch (error: Exception) {
                if (!ownsFence()) return@launch
                if (!dispatched) settle(if (error is CancellationException) MessageEditIssue.Refused else MessageEditIssue.Storage)
                else if (error is ApiFailure && error.status == 401) onUnauthorized(error.message)
                else when (messageEditWriteIssue(error)) {
                    MessageEditIssue.Resend -> settle(MessageEditIssue.Resend, "resend")
                    MessageEditIssue.Refused -> settle(MessageEditIssue.Refused)
                    else -> settle(MessageEditIssue.Uncertain, "uncertain")
                }
                if (error is CancellationException) throw error
                desktopCompatibilityIssue(error)?.takeIf { epoch == accountGeneration() && state.value.selectedId == id }?.let { issue ->
                    updateState { it.copy(composerCompatibilityIssue = issue) }
                }
            }
        }
        job = nextJob
        nextJob.start()
    }
}
