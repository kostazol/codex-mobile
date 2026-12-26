package dev.codex.mobile

import androidx.compose.ui.res.stringResource

import android.content.Intent
import android.graphics.Bitmap
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable internal fun decodedImage(body: MessageMediaBody?): State<Result<Bitmap>?> {
    val execution = LocalMobileExecution.current
    return produceState<Result<Bitmap>?>(null, body, execution) {
        value = null
        if (body != null) value = withContext(execution.computation) { runCatching { decodeMessageImage(body.bytes) } }
    }
}

@Composable internal fun MessageAttachments(message: Message, turnId: String, state: MessageMediaUiState, controller: MessageMediaUiActions) {
    val attachments = message.attachments.filter { it.linkTarget == null }
    if (attachments.isEmpty() && !message.hasOmittedMedia) return
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        // Pair only consecutive images. Files never move across their source neighbors.
        val rows = remember(attachments) {
            buildList<List<MessageAttachment>> {
                var index = 0
                while (index < attachments.size) {
                    val first = attachments[index++]
                    val next = attachments.getOrNull(index)
                    if (first.kind == "image" && next?.kind == "image") { add(listOf(first, next)); index++ }
                    else add(listOf(first))
                }
            }
        }
        rows.forEach { row -> key(row.first().id) {
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End)) {
                row.forEach { attachment -> key(attachment.id) {
                    val tile = if (row.size == 2) Modifier.weight(1f) else Modifier.fillMaxWidth(if (attachment.kind == "image") .78f else 1f).widthIn(max = 300.dp)
                    HistoryAttachmentTile(message.id, attachment, turnId, state, controller, tile)
                } }
            }
        } }
        if (message.hasOmittedMedia) Text(stringResource(R.string.ui_more_attachments_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable internal fun HistoryAttachmentTile(itemId: String, attachment: MessageAttachment, turnId: String, state: MessageMediaUiState, controller: MessageMediaUiActions, modifier: Modifier) {
            val threadId = state.selectedId ?: return
            val target = MessageMediaTarget(threadId, turnId, itemId, attachment.id)
            val media = state.messageMedia[target]
            LaunchedEffect(target, state.mediaActive) {
                if (state.mediaActive && attachment.kind == "image" && attachment.canOpen) controller.requestMessageMedia(turnId, itemId, attachment.id)
            }
            DisposableEffect(target) { onDispose {
                if (controller.currentMessageMediaOwner().selectedId == threadId) controller.releaseMessageMedia(turnId, itemId, attachment.id)
            } }
            val decoded by decodedImage(previewImageBody(attachment, media?.body))
            Surface(shape = RoundedCornerShape(24.dp), color = if (attachment.kind == "image" && isChatDark(state.theme)) Color(0xFF262626) else MaterialTheme.colorScheme.surfaceContainerHigh,
                modifier = modifier.testTag("message-attachment-${attachment.id}")) {
                Column(Modifier.clickable(onClickLabel = stringResource(R.string.ui_open_named, attachment.name)) { controller.previewMessageAttachment(turnId, itemId, attachment.id) }, verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (attachment.kind == "image") {
                        Box(Modifier.fillMaxWidth().aspectRatio(1f), contentAlignment = Alignment.Center) {
                        val bitmap = decoded?.getOrNull()
                        if (bitmap != null) Image(bitmap.asImageBitmap(), attachment.name, Modifier.fillMaxSize().testTag("message-image-${attachment.id}"), contentScale = ContentScale.Crop)
                        else Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                            if (media?.busy == true) CircularProgressIndicator(Modifier.size(24.dp), strokeWidth = 2.dp)
                            else ChatIcon(ChatGlyph.File, stringResource(R.string.ui_image_unavailable), modifier = Modifier.size(28.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                        }
                    }
                    if (attachment.kind != "image") Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.heightIn(min = 48.dp).padding(12.dp)) {
                        if (attachment.kind == "file") ChatIcon(ChatGlyph.File, modifier = Modifier.size(22.dp))
                        Column(Modifier.weight(1f, fill = false)) {
                            Text(attachment.name, style = MaterialTheme.typography.bodyMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                            Text(attachment.size?.let { "${(it + 1023) / 1024} KB" } ?: if (attachment.kind == "image") stringResource(R.string.ui_image) else stringResource(R.string.ui_file), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                    }
                    val error = media?.error.takeUnless { LocalConversationRecovery.current } ?: attachment.unavailableReason.takeIf { !attachment.canOpen }
                        ?: decoded?.exceptionOrNull()?.let { stringResource(R.string.ui_image_open_original) }
                    if (error != null) Text(userErrorText(error), Modifier.padding(horizontal = 12.dp, vertical = 8.dp), maxLines = 2, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
}

// Workspace links can arrive as generic binary media. Opt in only for this exact
// link and body. Ordinary previews never start a WebView just from the extension.
private fun MessageAttachment.supportsInteractivePreview(body: MessageMediaBody?): Boolean {
    if (!canOpen || kind != "file" || linkTarget.isNullOrBlank() || isVisualization()) return false
    if (!name.endsWith(".html", true) && !name.endsWith(".htm", true)) return false
    if (body == null || body.bytes.size !in 1..MAX_MESSAGE_MEDIA_BYTES) return false
    return body.isVisualizationHtml() ||
        body.mimeType?.substringBefore(';')?.trim()?.equals("application/octet-stream", ignoreCase = true) == true
}

private data class PlainAttachmentContent(val rows: AttachmentTextRows?, val truncated: Boolean)

@Composable internal fun PlainAttachmentPreview(body: MessageMediaBody, modifier: Modifier) {
    val execution = LocalMobileExecution.current
    val content by produceState<PlainAttachmentContent?>(null, body, execution) {
        value = withContext(execution.computation) {
            val excerpt = body.bytes.previewUtf8Text(MAX_PLAIN_TEXT_PREVIEW_CHARS)
            PlainAttachmentContent(excerpt?.let { AttachmentTextRows(it.text) }, excerpt?.truncated == true)
        }
    }
    val rows = content?.rows
    when {
        content == null -> Box(modifier, contentAlignment = Alignment.Center) {
            CircularProgressIndicator(Modifier.size(32.dp))
        }
        rows == null -> Box(modifier, contentAlignment = Alignment.Center) {
            Text(stringResource(R.string.ui_file_open_note), style = MaterialTheme.typography.bodyMedium)
        }
        else -> Column(modifier) {
            if (content?.truncated == true) Text(stringResource(R.string.file_preview_truncated),
                Modifier.padding(bottom = 8.dp).testTag("file-preview-truncated"), style = MaterialTheme.typography.bodySmall)
            SelectionContainer(Modifier.weight(1f)) {
                LazyColumn(Modifier.fillMaxSize()) {
                    items(rows.size) { index ->
                        val rowModifier = if (index == 0) Modifier.testTag("message-file-text") else Modifier
                        Text(rows[index].text, rowModifier.fillMaxWidth(), style = MaterialTheme.typography.bodyMedium)
                    }
                }
            }
        }
    }
}

@Composable internal fun MessageAttachmentPreview(state: MessageMediaUiState, controller: MessageMediaUiActions) {
    val uiResources = LocalResources.current
    val execution = LocalMobileExecution.current
    val download = LocalMessageMediaDownload.current
    val target = state.mediaPreview ?: return
    val attachment = state.previewAttachment
    if (attachment == null) { LaunchedEffect(target) { controller.closeMessagePreview() }; return }
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val media = state.messageMedia[target]
    val visualization = attachment.isVisualization()
    val body = media?.body
    val downloadRequired = media?.downloadRequired
    var startedDownload by remember(state.owner.connection, state.owner.deviceId, target, attachment.itemId) { mutableStateOf(false) }
    LaunchedEffect(state.owner.connection, state.owner.deviceId, target, downloadRequired, download?.busy, startedDownload) {
        if (startedDownload || downloadRequired == null || downloadRequired.sourceItemId != attachment.itemId ||
            download == null || download.busy) return@LaunchedEffect
        val owner = controller.currentMessageMediaOwner()
        if (owner.connection == state.owner.connection && owner.deviceId == state.owner.deviceId &&
            owner.active && owner.preview == target && download.start(target.turnId, target.messageId, attachment, downloadRequired)) {
            controller.closeMessagePreview()
        }
    }
    val canPreviewHtml = attachment.supportsInteractivePreview(body)
    var htmlOpened by remember(state.owner.connection, target, attachment, body) { mutableStateOf(false) }
    val showingHtml = canPreviewHtml && htmlOpened
    val visualizationBody = body?.takeIf { showingHtml || visualization && attachment.canOpen && it.isVisualizationHtml() }
    val decoded by decodedImage(body?.takeUnless { visualization }?.let { previewImageBody(attachment, it) })
    var visualizationFailed by remember(target, body) { mutableStateOf(false) }
    var transform by remember(target, media?.body) { mutableStateOf(ImagePreviewTransform()) }
    var opening by remember(target) { mutableStateOf(false) }
    var openError by remember(target) { mutableStateOf<String?>(null) }
    Dialog(onDismissRequest = {
        if (showingHtml) {
            htmlOpened = false
            visualizationFailed = false
        } else controller.closeMessagePreview()
    }, properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
            Column(Modifier.fillMaxSize().safeDrawingPadding().imePadding().padding(16.dp).testTag("message-media-preview"), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconButton(onClick = controller::closeMessagePreview, modifier = Modifier.size(48.dp).testTag("message-media-close")) { ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_close_attachment)) }
                    Text(attachment.name, Modifier.weight(1f), style = MaterialTheme.typography.titleMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    if (decoded?.isSuccess == true) IconButton(onClick = { transform = transform.rotateClockwise() }, modifier = Modifier.size(48.dp).testTag("message-media-rotate")) {
                        ChatIcon(ChatGlyph.RotateClockwise, stringResource(R.string.ui_image_rotate_clockwise))
                    }
                }
                Box(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
                    val bitmap = decoded?.getOrNull()
                    when {
                        media?.busy == true -> CircularProgressIndicator(Modifier.size(32.dp))
                        visualizationBody != null && !visualizationFailed -> VisualizationWebView(
                            visualizationBody.bytes, darkTheme = isChatDark(state.theme),
                            modifier = Modifier.fillMaxSize().testTag("message-visualization"),
                            onRenderFailure = { visualizationFailed = true }
                        )
                        (visualization || showingHtml) && body != null -> Text(
                            stringResource(R.string.ui_visualization_open_failed),
                            style = MaterialTheme.typography.bodyMedium
                        )
                        bitmap != null -> ZoomableMessageImage(bitmap, attachment.name, transform) { transform = it }
                        body != null && attachment.isMarkdownFile(body) -> key(state.owner.connection, target, body) {
                            MarkdownFilePreview(body, Modifier.fillMaxSize())
                        }
                        body?.mimeType?.startsWith("text/") == true -> key(state.owner.connection, target, body) {
                            PlainAttachmentPreview(body, Modifier.fillMaxSize())
                        }
                        else -> Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(16.dp)) {
                            ChatIcon(ChatGlyph.File, modifier = Modifier.size(40.dp))
                            Text(media?.error ?: attachment.unavailableReason.takeIf { !attachment.canOpen }
                                ?: if (attachment.kind == "image") stringResource(R.string.ui_image_open_app) else stringResource(if (canPreviewHtml) R.string.ui_html_preview_note else R.string.ui_file_open_note), style = MaterialTheme.typography.bodyMedium)
                        }
                    }
                }
                openError?.let { Text(userErrorText(it), color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall, modifier = Modifier.testTag("message-media-open-error")) }
                if ((body == null || visualizationFailed) && media?.busy != true && downloadRequired == null) OutlinedButton(onClick = { controller.retryMessageMedia(target.turnId, target.messageId, target.attachmentId) },
                    enabled = attachment.canOpen && state.mediaActive, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("message-media-retry")) { Text(stringResource(R.string.ui_retry_loading)) }
                if (canPreviewHtml && !showingHtml) {
                    Button(onClick = { htmlOpened = true }, enabled = state.mediaActive && !opening && media?.busy != true,
                        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("message-html-open")) {
                        Text(stringResource(R.string.ui_visualization_open))
                    }
                }
                if (!visualization && !showingHtml) Button(onClick = {
                    val body = media?.body ?: return@Button
                    val identity = state.owner.connection.let { "${it.serverId}:${it.accountEpoch}" }
                    opening = true; openError = null
                    scope.launch {
                        try {
                            val intent = MessageFileExport.intent(context, attachment.name, body, execution.io)
                            val current = controller.currentMessageMediaOwner()
                            if (!current.active || current.preview != target || current.connection.let { "${it.serverId}:${it.accountEpoch}" } != identity) { MessageFileExport.clear(context); return@launch }
                            context.startActivity(Intent.createChooser(intent, uiResources.getString(R.string.ui_open_attachment)))
                        } catch (error: Exception) {
                            if (error is CancellationException) throw error
                            MessageFileExport.clear(context)
                            openError = uiResources.getString(R.string.ui_file_open_failed)
                        } finally { opening = false }
                    }
                }, enabled = media?.body != null && !opening && state.mediaActive,
                    colors = if (canPreviewHtml) ButtonDefaults.filledTonalButtonColors() else ButtonDefaults.buttonColors(),
                    modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("message-media-open")) {
                    Text(if (opening) stringResource(R.string.ui_opening) else stringResource(R.string.ui_open_app))
                }
                if (!showingHtml && download != null && attachment.canOpen) {
                    Button(onClick = {
                        if (download.startSystem(target.turnId, target.messageId, attachment)) startedDownload = true
                    }, enabled = !download.busy,
                        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("message-media-download")) {
                        Text(stringResource(if (download.busy) R.string.file_download_saving else R.string.file_download_default))
                    }
                    OutlinedButton(onClick = {
                        if (download.start(target.turnId, target.messageId, attachment, downloadRequired)) startedDownload = true
                    },
                        enabled = !download.busy,
                        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("message-media-save")) {
                        Text(stringResource(R.string.file_download_save))
                    }
                }
            }
        }
    }
}
