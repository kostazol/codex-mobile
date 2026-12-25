package dev.codex.mobile

import android.content.Intent
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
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
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.launch

@Composable internal fun DraftAttachmentPreview(attachments: List<DraftAttachment>, initialId: String,
    load: suspend (String) -> DraftPreviewContent?, stillOpen: () -> Boolean, close: () -> Unit) {
    val initialPage = attachments.indexOfFirst { it.id == initialId }
    if (initialPage < 0) return
    val pager = rememberPagerState(initialPage = initialPage) { attachments.size }
    val zoomed = remember { mutableStateMapOf<String, Boolean>() }
    val currentId = attachments.getOrNull(pager.currentPage)?.id
    var openingId by remember { mutableStateOf<String?>(null) }
    val closeWhenIdle = { if (openingId == null) close() }
    Dialog(onDismissRequest = closeWhenIdle, properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Surface(Modifier.fillMaxSize().testTag("message-media-preview"), color = MaterialTheme.colorScheme.background) {
            HorizontalPager(state = pager, key = { attachments[it].id },
                userScrollEnabled = attachments.size > 1 && openingId == null && currentId?.let { zoomed[it] } != true,
                modifier = Modifier.fillMaxSize().testTag("draft-attachment-gallery")) { page ->
                val attachment = attachments[page]
                fun isSelected() = stillOpen() && !pager.isScrollInProgress && attachments.getOrNull(pager.currentPage)?.id == attachment.id
                DraftAttachmentPage(attachment, page, attachments.size, load = { load(attachment.id) },
                    stillSelected = ::isSelected, onZoomChanged = { zoomed[attachment.id] = it },
                    opening = openingId == attachment.id, canOpen = openingId == null && currentId == attachment.id && !pager.isScrollInProgress,
                    beginOpen = {
                        if (openingId != null || !isSelected()) false else { openingId = attachment.id; true }
                    }, finishOpen = { if (openingId == attachment.id) openingId = null },
                    canClose = openingId == null, close = closeWhenIdle)
            }
        }
    }
}

@Composable private fun DraftAttachmentPage(attachment: DraftAttachment, page: Int, pageCount: Int,
    load: suspend () -> DraftPreviewContent?, stillSelected: () -> Boolean, onZoomChanged: (Boolean) -> Unit,
    opening: Boolean, canOpen: Boolean, beginOpen: () -> Boolean, finishOpen: () -> Unit, canClose: Boolean, close: () -> Unit) {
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
    LaunchedEffect(body) { onZoomChanged(false) }
    var openFailed by remember { mutableStateOf(false) }
    Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp).testTag("draft-attachment-page-${attachment.id}"),
        verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            IconButton(onClick = close, enabled = canClose, modifier = Modifier.size(48.dp).testTag("message-media-close")) {
                ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_close_attachment))
            }
            Column(Modifier.weight(1f)) {
                Text(attachment.name, style = MaterialTheme.typography.titleMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                if (pageCount > 1) Text(stringResource(R.string.draft_attachment_position, page + 1, pageCount),
                    style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.testTag("draft-attachment-position"))
            }
            if (image?.isSuccess == true) IconButton(onClick = { transform = transform.rotateClockwise(); onZoomChanged(false) },
                modifier = Modifier.size(48.dp).testTag("message-media-rotate")) {
                ChatIcon(ChatGlyph.RotateClockwise, stringResource(R.string.ui_image_rotate_clockwise))
            }
        }
        Box(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
            val bitmap = image?.getOrNull()
            when {
                loading -> CircularProgressIndicator(Modifier.size(32.dp))
                bitmap != null -> ZoomableMessageImage(bitmap, attachment.name, transform, allowGallerySwipe = pageCount > 1) {
                    transform = it; onZoomChanged(it.zoom > 1f)
                }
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
            if (!currentSelection() || !beginOpen()) return@Button
            openFailed = false
            scope.launch(start = CoroutineStart.UNDISPATCHED) {
                try {
                    val intent = MessageFileExport.intent(context, attachment.name, body, execution.io)
                    if (!currentSelection() || !content.isCurrent()) { MessageFileExport.clear(context); return@launch }
                    context.startActivity(Intent.createChooser(intent, openLabel))
                } catch (error: Exception) {
                    if (error is CancellationException) throw error
                    MessageFileExport.clear(context); openFailed = true
                } finally { finishOpen() }
            }
        }, enabled = canOpen, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("message-media-open")) {
            Text(stringResource(if (opening) R.string.ui_opening else R.string.ui_open_app))
        }
    }
}
