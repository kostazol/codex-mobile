package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp

@Composable internal fun HistoryFindPanel(query: String, onQuery: (String) -> Unit, hasMatch: Boolean,
    busy: Boolean, available: Boolean, error: String?, noResult: Boolean, lastSeek: HistorySeek,
    onFind: () -> Unit, onOlderMatch: () -> Unit, onNewerMatch: () -> Unit,
    onOlderRequest: () -> Unit, onNewerRequest: () -> Unit, onRetry: () -> Unit, onCancel: () -> Unit, onClose: () -> Unit) {
    val focus = LocalFocusManager.current
    val canFind = query.isNotBlank() && available
    fun navigate(action: () -> Unit) { focus.clearFocus(); action() }
    Surface(color = MaterialTheme.colorScheme.surfaceContainerHigh, modifier = Modifier.fillMaxWidth().testTag("history-search-panel")) {
        Column(Modifier.padding(horizontal = 12.dp, vertical = 4.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                TextField(value = query, onValueChange = onQuery, singleLine = true,
                    placeholder = { Text(stringResource(R.string.history_search_input)) },
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                    keyboardActions = KeyboardActions(onSearch = { if (canFind) navigate(onFind) }),
                    modifier = Modifier.weight(1f).testTag("history-search-query"))
                IconButton(onClick = { navigate(onFind) }, enabled = canFind, modifier = Modifier.testTag("history-search-find")) {
                    ChatIcon(ChatGlyph.Search, stringResource(R.string.history_search_find))
                }
                IconButton(onClick = { navigate(onOlderMatch) }, enabled = canFind && hasMatch, modifier = Modifier.testTag("history-search-older")) {
                    ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.history_search_older), Modifier.rotate(180f))
                }
                IconButton(onClick = { navigate(onNewerMatch) }, enabled = canFind && hasMatch, modifier = Modifier.testTag("history-search-newer")) {
                    ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.history_search_newer))
                }
                IconButton(onClick = { navigate(onClose) }, modifier = Modifier.testTag("history-search-close")) {
                    ChatIcon(ChatGlyph.Close, stringResource(R.string.history_search_close))
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(R.string.history_search_requests), Modifier.weight(1f), style = MaterialTheme.typography.labelLarge)
                IconButton(onClick = { navigate(onOlderRequest) }, enabled = available, modifier = Modifier.testTag("history-request-older")) {
                    ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.history_search_request_older), Modifier.rotate(180f))
                }
                IconButton(onClick = { navigate(onNewerRequest) }, enabled = available, modifier = Modifier.testTag("history-request-newer")) {
                    ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.history_search_request_newer))
                }
            }
            val status = when {
                busy -> stringResource(R.string.history_search_loading)
                error != null -> userErrorText(error)
                noResult && lastSeek.query == null -> stringResource(if (lastSeek.direction == HistorySeekDirection.Older) R.string.history_search_no_older_request else R.string.history_search_no_newer_request)
                noResult && lastSeek.anchorKey == null -> stringResource(R.string.history_search_no_match)
                noResult -> stringResource(if (lastSeek.direction == HistorySeekDirection.Older) R.string.history_search_no_older else R.string.history_search_no_newer)
                hasMatch -> stringResource(R.string.history_search_match)
                else -> null
            }
            if (status != null) Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.testTag("history-search-status")) {
                if (busy) CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                Text(status, Modifier.weight(1f).padding(horizontal = 4.dp), style = MaterialTheme.typography.bodySmall)
                if (busy) TextButton(onClick = onCancel, modifier = Modifier.testTag("history-search-cancel")) { Text(stringResource(R.string.history_search_cancel)) }
                else if (error != null) TextButton(onClick = onRetry, modifier = Modifier.testTag("history-search-retry")) { Text(stringResource(R.string.ui_retry)) }
            }
        }
    }
}
