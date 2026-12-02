package dev.codex.mobile

import android.content.ClipData
import android.net.Uri
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch

@Composable internal fun ChatSessionCopyMenu(
    threadId: String,
    onBack: () -> Unit,
    onCopied: () -> Unit,
    readWorkingDirectory: suspend (String) -> String?,
    isOpen: () -> Boolean,
) {
    val scope = rememberCoroutineScope()
    val clipboard = LocalClipboard.current
    var directoryBusy by remember { mutableStateOf(false) }
    var directoryUnavailable by remember { mutableStateOf(false) }

    suspend fun copy(label: String, value: String) {
        if (!isOpen()) return
        clipboard.setClipEntry(ClipEntry(ClipData.newPlainText(label, value)))
        onCopied()
    }

    val copyId = stringResource(R.string.chat_copy_id)
    val copyLink = stringResource(R.string.chat_copy_deep_link)
    val copyDirectory = stringResource(R.string.chat_copy_working_directory)
    ChatOptionsMenuItem(stringResource(R.string.chat_copy_back), "menu-copy-back", onBack,
        icon = { ChatIcon(ChatGlyph.Back) })
    ChatOptionsMenuItem(copyId, "menu-copy-session-id", {
        scope.launch { copy(copyId, threadId) }
    }, icon = { ChatIcon(ChatGlyph.Copy) })
    ChatOptionsMenuItem(copyLink, "menu-copy-deep-link", {
        scope.launch {
            val uri = Uri.Builder().scheme("codex").authority("threads").appendPath(threadId).build()
            copy(copyLink, uri.toString())
        }
    }, icon = { ChatIcon(ChatGlyph.Copy) })
    ChatOptionsMenuItem(copyDirectory, "menu-copy-working-directory", onDirectoryCopy@{
        if (directoryBusy) return@onDirectoryCopy
        directoryBusy = true
        directoryUnavailable = false
        scope.launch {
            val path = try {
                readWorkingDirectory(threadId)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                null
            } finally {
                directoryBusy = false
            }
            ensureActive()
            if (path.isNullOrBlank()) directoryUnavailable = true
            else copy(copyDirectory, path)
        }
    }, enabled = !directoryBusy, icon = { ChatIcon(ChatGlyph.Folder) },
        supportingText = if (directoryBusy || directoryUnavailable) {
            {
                Text(stringResource(if (directoryBusy) R.string.chat_copy_working_directory_loading
                    else R.string.chat_copy_working_directory_unavailable),
                    modifier = Modifier.testTag(if (directoryBusy) "copy-working-directory-loading" else "copy-working-directory-unavailable"),
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodySmall)
            }
        } else null)
}
