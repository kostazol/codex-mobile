package dev.codex.mobile

import android.content.Intent
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch

@Composable internal fun DraftAttachmentPreview(attachment: DraftAttachment,
    load: suspend () -> DraftPreviewContent?, stillSelected: () -> Boolean, close: () -> Unit) {
    val context = LocalContext.current
    val openLabel = stringResource(R.string.ui_open_attachment)
    val execution = LocalMobileExecution.current
    val scope = rememberCoroutineScope()
    val currentSelection by rememberUpdatedState(stillSelected)
    var loading by remember { mutableStateOf(true) }
    val media by produceState<DraftPreviewContent?>(null, attachment.id) {
        value = try { load() } catch (error: Exception) {
            if (error is CancellationException) throw error
            null
        } finally { loading = false }
    }
    val body = media?.body
    val descriptor = remember(attachment, body) {
        MessageAttachment(attachment.id, attachment.id, attachment.name, "file", body?.mimeType, canOpen = body != null)
    }
    val image by decodedImage(previewImageBody(descriptor, body))
    var transform by remember(body) { mutableStateOf(ImagePreviewTransform()) }
    var opening by remember { mutableStateOf(false) }
    var openFailed by remember { mutableStateOf(false) }
    Dialog(onDismissRequest = close, properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
            Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp).testTag("message-media-preview"),
                verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconButton(onClick = close, modifier = Modifier.size(48.dp).testTag("message-media-close")) {
                        ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_close_attachment))
                    }
                    Text(attachment.name, Modifier.weight(1f), style = MaterialTheme.typography.titleMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    if (image?.isSuccess == true) IconButton(onClick = { transform = transform.rotateClockwise() },
                        modifier = Modifier.size(48.dp).testTag("message-media-rotate")) {
                        ChatIcon(ChatGlyph.RotateClockwise, stringResource(R.string.ui_image_rotate_clockwise))
                    }
                }
                Box(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
                    val bitmap = image?.getOrNull()
                    when {
                        loading -> CircularProgressIndicator(Modifier.size(32.dp))
                        bitmap != null -> ZoomableMessageImage(bitmap, attachment.name, transform) { transform = it }
                        body != null && previewImageBody(descriptor, body) != null && image == null -> CircularProgressIndicator(Modifier.size(32.dp))
                        body != null && descriptor.isMarkdownFile(body) -> MarkdownFilePreview(body, Modifier.fillMaxSize())
                        body?.mimeType?.startsWith("text/") == true -> PlainAttachmentPreview(body, Modifier.fillMaxSize())
                        else -> Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(16.dp)) {
                            ChatIcon(ChatGlyph.File, modifier = Modifier.size(40.dp))
                            Text(stringResource(when {
                                body != null -> R.string.ui_file_open_note
                                attachment.size > MAX_MESSAGE_FILE_PREVIEW_BYTES -> R.string.draft_attachment_preview_too_large
                                else -> R.string.draft_attachment_preview_unavailable
                            }), style = MaterialTheme.typography.bodyMedium)
                        }
                    }
                }
                if (openFailed) Text(stringResource(R.string.ui_file_open_failed), color = MaterialTheme.colorScheme.error,
                    style = MaterialTheme.typography.bodySmall)
                if (body != null) Button(onClick = {
                    val content = media?.takeIf { it.isCurrent() } ?: return@Button
                    opening = true; openFailed = false
                    scope.launch {
                        try {
                            val intent = MessageFileExport.intent(context, attachment.name, body, execution.io)
                            if (!currentSelection() || !content.isCurrent()) { MessageFileExport.clear(context); return@launch }
                            context.startActivity(Intent.createChooser(intent, openLabel))
                        } catch (error: Exception) {
                            if (error is CancellationException) throw error
                            MessageFileExport.clear(context); openFailed = true
                        } finally { opening = false }
                    }
                }, enabled = !opening, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("message-media-open")) {
                    Text(stringResource(if (opening) R.string.ui_opening else R.string.ui_open_app))
                }
            }
        }
    }
}
