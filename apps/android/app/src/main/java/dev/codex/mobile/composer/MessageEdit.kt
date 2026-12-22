package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.unit.dp

enum class MessageEditIssue { PreviewUnavailable, Refused, Uncertain, Resend, Storage }

@ConsistentCopyVisibility
data class MessageEditState internal constructor(
    val contextId: String, internal val owner: HistoryThreadOwner, val turnId: String, val messageId: String,
    val original: String?, val text: String, val preview: MessageEditPreview? = null,
    val visible: Boolean = true, val loading: Boolean = false, val saving: Boolean = false,
    val issue: MessageEditIssue? = null,
) {
    val recovery get() = issue == MessageEditIssue.Uncertain || issue == MessageEditIssue.Resend
    val canSave get() = !loading && !saving && !recovery && preview != null && text.isNotBlank() && text != original
}

internal fun ScreenState.canEditSentMessage(turnId: String, message: Message): Boolean =
    message.editableStart && message.role == "user" && !message.truncated && message.questionReplies.isEmpty() &&
        !isSubagent && activityCurrent && activity?.let {
            it.threadId == selectedId && it.canEditMessages && (it.phase == "idle" || it.phase == "unknown")
        } == true &&
        history?.let { page -> page.threadId == selectedId && page.turns.any { it.id == turnId && it.status in setOf("completed", "failed", "interrupted") } } == true &&
        !sending && !pendingSend && !pendingStop && !commandUncertain && !continuingInterruptedTurn &&
        !pendingQueueMutation && !queueMutating && !queueMutationUncertain && recordedDictation == null &&
        messageEdit?.let { it.messageId != message.id || it.turnId != turnId || it.recovery } != true

internal fun messageEditWriteIssue(error: Exception): MessageEditIssue =
    when ((error as? ApiFailure)?.code) {
        "edit_message_resend_required" -> MessageEditIssue.Resend
        "edit_message_stale", "edit_message_busy", "edit_message_unavailable", "not_supported" -> MessageEditIssue.Refused
        else -> MessageEditIssue.Uncertain
    }

@Composable internal fun MessageEditDialog(state: MessageEditState, controller: MobileController, canSubmit: Boolean) {
    val clipboard = LocalClipboardManager.current
    val issue = when (state.issue) {
        MessageEditIssue.PreviewUnavailable -> R.string.edit_message_preview_unavailable
        MessageEditIssue.Refused -> R.string.edit_message_refused
        MessageEditIssue.Uncertain -> R.string.edit_message_uncertain
        MessageEditIssue.Resend -> R.string.edit_message_resend
        MessageEditIssue.Storage -> R.string.edit_message_storage
        null -> null
    }
    val close = { controller.closeMessageEdit(state.contextId) }
    AlertDialog(
        onDismissRequest = close,
        modifier = Modifier.testTag("edit-message-dialog"),
        title = { Text(stringResource(R.string.edit_message_title)) },
        text = {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                OutlinedTextField(
                    value = state.text,
                    onValueChange = { controller.messageEditText(state.contextId, it) },
                    readOnly = state.saving || state.recovery,
                    label = { Text(stringResource(R.string.edit_message_text)) },
                    modifier = Modifier.fillMaxWidth().testTag("edit-message-text"),
                    minLines = 3,
                    maxLines = 7,
                )
                if (state.loading || state.saving) LinearProgressIndicator(Modifier.fillMaxWidth().testTag("edit-message-progress"))
                if (!state.recovery && state.preview != null) {
                    Text(stringResource(R.string.edit_message_consent))
                    val later = state.preview.laterTurnCount
                    if (later > 0) Text(pluralStringResource(R.plurals.edit_message_later_turns, later, later))
                }
                issue?.let { Text(stringResource(it), color = MaterialTheme.colorScheme.error, modifier = Modifier.testTag("edit-message-feedback")) }
                if (!state.saving && (state.recovery || state.issue != null) && state.text.isNotBlank()) {
                    TextButton(onClick = { clipboard.setText(AnnotatedString(state.text)) }, modifier = Modifier.testTag("edit-message-copy")) {
                        Text(stringResource(R.string.edit_message_copy))
                    }
                }
                if (!state.saving && (state.recovery || state.text != state.original)) {
                    TextButton(onClick = { controller.discardMessageEdit(state.contextId) }, modifier = Modifier.testTag("edit-message-discard")) {
                        Text(stringResource(R.string.edit_message_discard))
                    }
                }
            }
        },
        dismissButton = {
            TextButton(onClick = close, enabled = !state.saving, modifier = Modifier.testTag("edit-message-close")) {
                Text(stringResource(R.string.edit_message_close))
            }
        },
        confirmButton = {
            if (state.preview != null && !state.recovery) {
                TextButton(onClick = { controller.saveMessageEdit(state.contextId) }, enabled = canSubmit && state.canSave,
                    modifier = Modifier.testTag("edit-message-save")) {
                    Text(stringResource(R.string.edit_message_save))
                }
            } else {
                TextButton(onClick = { controller.checkMessageEdit(state.contextId) }, enabled = !state.loading && !state.saving,
                    modifier = Modifier.testTag("edit-message-check")) {
                    Text(stringResource(if (state.recovery) R.string.edit_message_check_history else R.string.edit_message_check_preview))
                }
            }
        },
    )
}
