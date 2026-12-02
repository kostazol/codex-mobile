package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp

/** A conversation host owns read recovery; explicit dialogs retain their actions. */
internal val LocalConversationRecovery = staticCompositionLocalOf { false }

@Composable internal fun ConversationProblems(state: ConversationProblemsUiState, retry: () -> Unit) {
    val messages = state.messages
    var retained by remember(state.selectedId) { mutableStateOf(emptyList<String>()) }
    var details by rememberSaveable(state.selectedId) { mutableStateOf(false) }
    SideEffect { if (messages.isNotEmpty()) retained = messages; if (messages.isEmpty() && !state.readRecoveryPending) details = false }
    val shown = messages.ifEmpty { retained.takeIf { state.readRecoveryPending }.orEmpty() }
    if (shown.isEmpty()) return
    Surface(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 4.dp).testTag("conversation-problems"),
        shape = RoundedCornerShape(14.dp), color = if (state.requiresPcServerChanges) MaterialTheme.colorScheme.errorContainer else MaterialTheme.colorScheme.surfaceContainerHigh) {
        Row(Modifier.padding(start = 12.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Row(Modifier.weight(1f).heightIn(min = 48.dp).clickable { details = true }.testTag("conversation-problem-details"),
                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                if (state.requiresPcServerChanges) Column(Modifier.weight(1f).padding(vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(stringResource(R.string.desktop_compatibility_title), Modifier.testTag("desktop-compatibility-title"), style = MaterialTheme.typography.titleSmall)
                    Text(stringResource(R.string.desktop_compatibility_body), Modifier.testTag("desktop-compatibility-body"), style = MaterialTheme.typography.bodySmall)
                } else Text(stringResource(R.string.conversation_update_failed), Modifier.weight(1f, fill = false), maxLines = 2, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.bodySmall)
                if (shown.size > 1) Text(shown.size.toString(), Modifier.testTag("conversation-problem-count"), style = MaterialTheme.typography.labelMedium)
            }
            TextButton(onClick = retry, enabled = !state.readRecoveryPending, modifier = Modifier.width(80.dp).heightIn(min = 48.dp).testTag("conversation-retry")) {
                if (state.readRecoveryPending) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 1.5.dp)
                else Text(stringResource(R.string.ui_retry))
            }
        }
    }
    if (details) AlertDialog(onDismissRequest = { details = false }, title = { Text(stringResource(R.string.conversation_problem_details)) }, text = {
        Column(Modifier.heightIn(max = 320.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            shown.forEach { Text(it.take(2000), style = MaterialTheme.typography.bodyMedium) }
        }
    }, confirmButton = { TextButton(onClick = { details = false }, modifier = Modifier.testTag("conversation-problem-close")) { Text(stringResource(R.string.ui_close)) } })
}
