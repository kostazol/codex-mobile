package dev.codex.mobile

import android.app.Activity
import android.content.ContentResolver
import android.content.Intent
import android.provider.DocumentsContract
import android.text.format.Formatter
import android.webkit.MimeTypeMap
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.withResumed
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.text.NumberFormat

internal class MessageMediaDownloadUi(
    val busy: Boolean,
    private val begin: (String, String, MessageAttachment, AttachmentDownloadMetadata?) -> Boolean,
    private val beginSystem: (String, String, MessageAttachment) -> Boolean,
) {
    fun start(turnId: String, messageId: String, attachment: MessageAttachment, metadata: AttachmentDownloadMetadata? = null): Boolean =
        begin(turnId, messageId, attachment, metadata)
    fun startSystem(turnId: String, messageId: String, attachment: MessageAttachment): Boolean =
        beginSystem(turnId, messageId, attachment)
}
internal val LocalMessageMediaDownload = staticCompositionLocalOf<MessageMediaDownloadUi?> { null }

internal fun downloadMimeType(name: String, declared: String?): String {
    val extension = name.substringAfterLast('.', "").lowercase()
    if (extension == "apk") return "application/vnd.android.package-archive"
    return declared?.takeUnless { it == "application/octet-stream" }
        ?: MimeTypeMap.getSingleton().getMimeTypeFromExtension(extension)
        ?: "application/octet-stream"
}

internal fun downloadFileName(context: android.content.Context, name: String): String {
    val cleaned = name.substringAfterLast('/').substringAfterLast('\\')
        .filterNot { it.isISOControl() || it == ':' }.trim().trim('.')
    return cleaned.take(160).ifBlank { context.getString(R.string.ui_file) }
}

private fun downloadError(error: Exception): Int =
    if ((error as? ApiFailure)?.code == "attachment_download_changed") R.string.file_download_changed
    else R.string.file_download_failed

/** The picker can stop the Activity and clear its transient preview before returning. */
@Composable internal fun ProvideMessageMediaDownload(controller: MessageMediaUiActions, content: @Composable () -> Unit) {
    val context = LocalContext.current.applicationContext
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val currentController by rememberUpdatedState(controller)
    val scope = rememberCoroutineScope()
    var preparing by remember { mutableStateOf<MessageDownloadRequest?>(null) }
    var metadata by remember { mutableStateOf<AttachmentDownloadMetadata?>(null) }
    var metadataError by remember(preparing) { mutableStateOf<Int?>(null) }
    var pending by rememberSaveable { mutableStateOf<String?>(null) }
    var writing by remember { mutableStateOf(false) }
    var enqueuing by remember { mutableStateOf(false) }
    var offerSystem by remember { mutableStateOf(false) }
    var sourceItemId by remember { mutableStateOf<String?>(null) }

    fun current(request: MessageDownloadRequest) = request.matches(currentController.currentMessageMediaOwner())

    fun announce(message: Int) {
        context.mainExecutor.execute {
            Toast.makeText(context, message, Toast.LENGTH_SHORT).show()
        }
    }

    fun queueSystem(request: MessageDownloadRequest, itemId: String, confirmed: AttachmentDownloadMetadata?) {
        enqueuing = true
        scope.launch {
            try {
                currentController.enqueueMessageDownload(request.owner, request.target, itemId, confirmed) { grant ->
                    if (!current(request)) throw CancellationException("The selected conversation changed.")
                    MessageDownloadSystem.enqueue(context, grant, request.mimeType)
                }
                announce(R.string.file_download_queued)
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (current(request)) {
                    if ((error as? ApiFailure)?.status in listOf(404, 501)) {
                        // Older PC servers still support the system document picker.
                        offerSystem = false
                        metadata = confirmed
                        preparing = request
                    } else announce(downloadError(error))
                }
            } finally {
                enqueuing = false
            }
        }
    }
    val picker = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        val confirmed = pending?.let(::restoreMessageDownload)
        pending = null
        if (result.resultCode != Activity.RESULT_OK) return@rememberLauncherForActivityResult
        if (confirmed == null) {
            announce(R.string.file_download_failed)
            return@rememberLauncherForActivityResult
        }
        val request = confirmed.request
        val destination = result.data?.data?.takeIf {
            it.scheme == ContentResolver.SCHEME_CONTENT && DocumentsContract.isDocumentUri(context, it)
        }
        if (destination == null) {
            announce(R.string.file_download_failed)
            return@rememberLauncherForActivityResult
        }
        writing = true
        scope.launch {
            try {
                lifecycle.withResumed { }
                if (!current(request)) {
                    announce(R.string.file_download_changed)
                    return@launch
                }
                val notice = MessageDownloadNotification(context, confirmed.metadata)
                notice.start()
                val updates = launch {
                    while (true) {
                        delay(500)
                        notice.updateProgress()
                    }
                }
                var status = R.string.file_download_interrupted
                try {
                    currentController.saveMessageDownload(request.owner, request.target, confirmed.metadata) {
                        if (!current(request)) throw CancellationException("The selected conversation changed.")
                        notice.track(requireNotNull(context.contentResolver.openOutputStream(destination, "wt")))
                    }
                    if (!current(request)) return@launch
                    status = R.string.file_download_saved
                    announce(status)
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (error: Exception) {
                    status = downloadError(error)
                    if (current(request)) announce(status)
                } finally {
                    updates.cancel()
                    notice.finish(status)
                }
            } finally {
                // Some pickers let the user choose to replace an existing document.
                // A failed transfer never deletes the returned URI.
                writing = false
            }
        }
    }

    LaunchedEffect(preparing) {
        val request = preparing ?: return@LaunchedEffect
        if (metadata != null) return@LaunchedEffect
        try {
            val details = currentController.readMessageDownloadMetadata(request.owner, request.target)
            if (preparing !== request) return@LaunchedEffect
            if (current(request)) metadata = details else preparing = null
        } catch (cancelled: CancellationException) {
            if (preparing === request) preparing = null
            throw cancelled
        } catch (error: Exception) {
            if (preparing !== request) return@LaunchedEffect
            if (current(request)) metadataError = downloadError(error) else preparing = null
        }
    }
    val busy = preparing != null || pending != null || writing || enqueuing
    fun begin(turnId: String, messageId: String, attachment: MessageAttachment, inspected: AttachmentDownloadMetadata?, system: Boolean): Boolean {
        val owner = controller.currentMessageMediaOwner()
        val threadId = owner.selectedId
        if (preparing != null || pending != null || writing || enqueuing || threadId == null || !attachment.canOpen) return false
        val target = MessageMediaTarget(threadId, turnId, messageId, attachment.id)
        val request = MessageDownloadRequest(owner, target, attachment.name, attachment.mimeType)
        val verified = inspected?.takeIf { it.target == target && it.sourceItemId == attachment.itemId && it.sizeBytes >= 0 }
        sourceItemId = attachment.itemId
        if (system && MessageDownloadSystem.available) {
            queueSystem(request, attachment.itemId, verified)
        } else {
            metadata = verified
            offerSystem = verified != null && MessageDownloadSystem.available
            preparing = request
        }
        return true
    }
    CompositionLocalProvider(LocalMessageMediaDownload provides MessageMediaDownloadUi(busy,
        begin = { turnId, messageId, attachment, inspected -> begin(turnId, messageId, attachment, inspected, false) },
        beginSystem = { turnId, messageId, attachment -> begin(turnId, messageId, attachment, null, true) },
    ), content = content)
    preparing?.let { request ->
        val details = metadata
        MessageDownloadConfirmation(request.name, details, metadataError, cancel = { preparing = null; metadata = null },
            system = if (offerSystem && sourceItemId != null) { selected ->
                val itemId = sourceItemId
                if (preparing === request && itemId != null && current(request)) {
                    preparing = null
                    metadata = null
                    queueSystem(request, itemId, selected)
                }
            } else null) { selected ->
            if (preparing !== request || pending != null || writing) return@MessageDownloadConfirmation
            preparing = null
            metadata = null
            if (!current(request)) return@MessageDownloadConfirmation
            val name = downloadFileName(context, selected.name)
            try {
                pending = ConfirmedMessageDownload(request, selected).savedState()
                picker.launch(Intent(Intent.ACTION_CREATE_DOCUMENT)
                    .addCategory(Intent.CATEGORY_OPENABLE)
                    .setType(downloadMimeType(name, request.mimeType))
                    .putExtra(Intent.EXTRA_TITLE, name))
            } catch (_: Exception) {
                pending = null
                announce(R.string.file_download_failed)
            }
        }
    }
}

@Composable private fun MessageDownloadConfirmation(
    name: String,
    metadata: AttachmentDownloadMetadata?,
    error: Int?,
    cancel: () -> Unit,
    system: ((AttachmentDownloadMetadata) -> Unit)?,
    confirm: (AttachmentDownloadMetadata) -> Unit,
) {
    val context = LocalContext.current
    val locale = LocalConfiguration.current.locales[0]
    AlertDialog(onDismissRequest = cancel, title = { Text(stringResource(R.string.file_download_confirm_title)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(metadata?.name ?: name, Modifier.testTag("file-download-name"))
                if (metadata != null) {
                    val bytes = NumberFormat.getIntegerInstance(locale).format(metadata.sizeBytes)
                    val size = if (metadata.sizeBytes < 1024) stringResource(R.string.file_download_size_bytes, bytes)
                        else stringResource(R.string.file_download_size, Formatter.formatShortFileSize(context, metadata.sizeBytes), bytes)
                    Text(size, Modifier.testTag("file-download-size"))
                } else Text(stringResource(error ?: R.string.file_download_checking), Modifier.testTag("file-download-metadata-status"))
            }
        },
        confirmButton = {
            if (metadata != null) {
                if (system != null) TextButton(onClick = { system(metadata) }, modifier = Modifier.testTag("file-download-system")) {
                    Text(stringResource(R.string.file_download_default))
                }
                TextButton(onClick = { confirm(metadata) }, modifier = Modifier.testTag("file-download-confirm")) {
                    Text(stringResource(R.string.file_download_choose_folder))
                }
            }
        },
        dismissButton = {
            TextButton(onClick = cancel, modifier = Modifier.testTag("file-download-cancel")) {
                Text(stringResource(R.string.ui_cancel))
            }
        })
}
