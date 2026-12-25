package dev.codex.mobile

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.res.stringResource
import kotlinx.coroutines.launch

@Composable internal fun MessageMarkdown(
    message: Message,
    turnId: String,
    controller: MessageMediaUiActions,
    openThread: (suspend (String) -> Boolean)? = null,
) {
    var selected by remember(message.id) { mutableStateOf<MessageAttachment?>(null) }
    var openingThread by remember(message.id) { mutableStateOf(false) }
    var threadUnavailable by remember(message.id) { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val clipboard = LocalClipboardManager.current
    val download = LocalMessageMediaDownload.current
    val descriptors = message.mediaDescriptors
    val links = descriptors.mapNotNull { attachment ->
        attachment.linkTarget?.let { target ->
            target to {
                if (attachment.isVisualization()) controller.previewMessageAttachment(turnId, message.id, attachment.id)
                else selected = attachment
            }
        }
    }.toMap()
    val visualizationTargets = descriptors.mapNotNull { attachment ->
        attachment.linkTarget.takeIf { attachment.isVisualization() }
    }.toSet()
    val assistant = message.role == "assistant"
    val openThreadAction: ((String) -> Unit)? = if (assistant && openThread != null) {
        { id ->
            if (!openingThread) {
                openingThread = true
                threadUnavailable = false
                scope.launch {
                    try {
                        threadUnavailable = !openThread(id)
                    } finally {
                        openingThread = false
                    }
                }
            }
        }
    } else null
    ChatMarkdown(message.text, fileLinks = links, visualizationTargets = visualizationTargets,
        renderDesktopMarkup = assistant, openThread = openThreadAction)
    if (threadUnavailable) {
        Text(stringResource(R.string.ui_history_thread_unavailable), color = MaterialTheme.colorScheme.error,
            style = MaterialTheme.typography.bodySmall)
    }
    selected?.let { attachment ->
        AlertDialog(onDismissRequest = { selected = null }, title = { Text(attachment.name) },
            text = { Column {
                Text(attachment.linkTarget.orEmpty(), style = MaterialTheme.typography.bodySmall)
                attachment.unavailableReason?.let { Text(it, color = MaterialTheme.colorScheme.error) }
                TextButton(onClick = { selected = null; controller.previewMessageAttachment(turnId, message.id, attachment.id) }, enabled = attachment.canOpen,
                    modifier = Modifier.fillMaxWidth().testTag("file-link-preview")) { Text(stringResource(R.string.file_link_preview)) }
                if (download != null) {
                    TextButton(onClick = { if (download.startSystem(turnId, message.id, attachment)) selected = null },
                        enabled = attachment.canOpen && !download.busy,
                        modifier = Modifier.fillMaxWidth().testTag("file-link-download")) {
                        Text(stringResource(if (download.busy) R.string.file_download_saving else R.string.file_download_default))
                    }
                    TextButton(onClick = { if (download.start(turnId, message.id, attachment)) selected = null },
                        enabled = attachment.canOpen && !download.busy,
                        modifier = Modifier.fillMaxWidth().testTag("file-link-save")) {
                        Text(stringResource(R.string.file_download_save))
                    }
                }
                TextButton(onClick = { clipboard.setText(AnnotatedString(attachment.linkTarget.orEmpty())); selected = null },
                    modifier = Modifier.fillMaxWidth().testTag("file-link-copy")) { Text(stringResource(R.string.file_link_copy)) }
            } }, confirmButton = { TextButton(onClick = { selected = null }) { Text(stringResource(R.string.goal_close)) } })
    }
}
