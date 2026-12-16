package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.unit.dp

@Composable internal fun MessageView(state: HistoryMessageUiState, turnId: String, controller: HistoryMessageUiActions, showCopy: Boolean = true) {
    val message = state.message
    if (message.role == "user") {
        Column(Modifier.fillMaxWidth().testTag("history-message-${message.id}"), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        if (message.text.isNotEmpty()) {
        BoxWithConstraints(Modifier.fillMaxWidth()) {
            Surface(shape = RoundedCornerShape(24.dp), color = Color(0xFF020562), contentColor = Color.White, modifier = Modifier.align(Alignment.CenterEnd).widthIn(max = maxWidth * .78f).testTag("history-user-bubble-${message.id}")) {
                Column(Modifier.padding(horizontal = 16.dp, vertical = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    MessageMarkdown(message, turnId, controller.media)
                    if (message.truncated) Text(stringResource(R.string.ui_message_shortened), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
        }
        }
        MessageAttachments(message, turnId, state.media, controller.media)
        if (state.canEdit) IconButton(
            onClick = { controller.editSentMessage(state.threadOwner, turnId, message) },
            modifier = Modifier.align(Alignment.End).size(48.dp).testTag("history-edit-${message.id}"),
        ) { ChatIcon(ChatGlyph.Edit, stringResource(R.string.edit_message_title), modifier = Modifier.size(22.dp)) }
        }
    } else if (message.role == "tool") {
        var expanded by rememberSaveable(message.id) { mutableStateOf(false) }
        Column {
            TextButton(onClick = { expanded = !expanded }, contentPadding = PaddingValues(0.dp)) { ChatIcon(ChatGlyph.File, modifier = Modifier.size(17.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant); Spacer(Modifier.width(8.dp)); Text(if (expanded) stringResource(R.string.ui_hide_output) else stringResource(R.string.ui_tool_output), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant) }
            if (expanded) ChatMarkdown(message.text)
        }
    } else {
        val clipboard = LocalClipboardManager.current
        var copied by remember(message.text) { mutableStateOf(false) }
        Column(Modifier.fillMaxWidth().testTag("history-message-${message.id}"), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            MessageMarkdown(message, turnId, controller.media) { threadId -> controller.openHistoryThread(state.threadOwner, threadId) }
            state.questions.forEach { question -> key(question.question.id) { HistoryQuestionCard(question, turnId, controller) } }
            MessageAttachments(message, turnId, state.media, controller.media)
            if (message.truncated) Text(stringResource(R.string.ui_preview_shortened), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Row {
                if (showCopy && message.text.isNotBlank()) IconButton(onClick = { clipboard.setText(AnnotatedString(message.text)); copied = true }, modifier = Modifier.size(48.dp).testTag("history-copy-${message.id}")) { ChatIcon(if (copied) ChatGlyph.Check else ChatGlyph.HistoryCopy, if (copied) stringResource(R.string.ui_copied_message) else stringResource(R.string.ui_copy_message), modifier = Modifier.size(26.dp), tint = MaterialTheme.colorScheme.onSurface, strokeWidth = 2f) }
                if (state.canBranch) IconButton(onClick = { controller.branchFromMessage(turnId, message) }, enabled = !state.branchBusy,
                    modifier = Modifier.size(48.dp).testTag("history-branch-${message.id}")) { ChatIcon(ChatGlyph.Branch, stringResource(R.string.branch_from_message), modifier = Modifier.size(23.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant) }
            }
        }
    }
}

