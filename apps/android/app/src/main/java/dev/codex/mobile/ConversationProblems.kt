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
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext

/** A conversation host owns read recovery; explicit dialogs retain their actions. */
internal val LocalConversationRecovery = staticCompositionLocalOf { false }

// Most background observers run every five seconds. Leave time for that next read
// to finish before advertising a manual retry for an already readable chat.
private const val BACKGROUND_READ_GRACE_MS = 7_000L

/** Transport errors describe the connection. A failed component alone is not
 * evidence that the whole PC is offline or that the agent stopped. */
@androidx.annotation.StringRes
internal fun ConversationProblemsUiState.problemTitle(): Int {
    if (earlierOnly) return R.string.failure_history
    val message = messages.singleOrNull()
    if (message != null && failureResource(message) == R.string.failure_save) return R.string.sync_save
    return when (message) {
        FAILURE_TIMEOUT -> R.string.sync_timeout
        FAILURE_DNS -> R.string.sync_dns
        FAILURE_TLS -> R.string.sync_tls
        FAILURE_OFFLINE -> R.string.sync_offline
        FAILURE_BUSY -> R.string.sync_busy
        FAILURE_LIMITED -> R.string.sync_limited
        else -> when (failedArea) {
            ConversationReadArea.History -> R.string.sync_history
            ConversationReadArea.Catalog -> R.string.sync_catalog
            ConversationReadArea.Activity -> R.string.sync_activity
            ConversationReadArea.Composer -> R.string.failure_composer
            ConversationReadArea.Questions -> R.string.sync_questions
            ConversationReadArea.Queue -> R.string.sync_queue
            ConversationReadArea.Timeline, ConversationReadArea.Group, ConversationReadArea.Detail -> R.string.sync_details
            ConversationReadArea.Media -> R.string.failure_media
            else -> R.string.conversation_update_failed
        }
    }
}

@Composable internal fun ConversationProblems(state: ConversationProblemsUiState, retry: () -> Unit) {
    val hasProblems = state.messages.isNotEmpty()
    var presented by remember(state.selectedId, state.serverSelectionGeneration, hasProblems) { mutableStateOf(false) }
    var retained by remember(state.selectedId, state.serverSelectionGeneration) { mutableStateOf<ConversationProblemsUiState?>(null) }
    var details by rememberSaveable(state.selectedId, state.serverSelectionGeneration) { mutableStateOf(false) }
    LaunchedEffect(state.selectedId, state.serverSelectionGeneration, hasProblems) {
        // Changes to the set or wording of failures do not extend an existing wait.
        if (hasProblems && state.backgroundRetryOnly) {
            withContext(Dispatchers.Default) { delay(BACKGROUND_READ_GRACE_MS) }
            presented = true
        }
    }
    val visible = state.takeIf { hasProblems && (presented || !it.backgroundRetryOnly || it.readRecoveryPending) }
    SideEffect {
        if (visible != null) {
            retained = visible
            presented = true
        } else if (!state.readRecoveryPending) {
            details = false
            retained = null
        }
    }
    val problem = visible ?: retained?.takeIf { state.readRecoveryPending } ?: return
    val shown = problem.messages
    Surface(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 4.dp).testTag("conversation-problems"),
        shape = RoundedCornerShape(14.dp), color = if (problem.requiresPcServerChanges) MaterialTheme.colorScheme.errorContainer else MaterialTheme.colorScheme.surfaceContainerHigh) {
        Row(Modifier.padding(start = 12.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Row(Modifier.weight(1f).heightIn(min = 48.dp).clickable { details = true }.testTag("conversation-problem-details"),
                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                if (problem.requiresPcServerChanges) Column(Modifier.weight(1f).padding(vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(stringResource(R.string.desktop_compatibility_title), Modifier.testTag("desktop-compatibility-title"), style = MaterialTheme.typography.titleSmall)
                    Text(stringResource(R.string.desktop_compatibility_body), Modifier.testTag("desktop-compatibility-body"), style = MaterialTheme.typography.bodySmall)
                } else Column(Modifier.weight(1f, fill = false).padding(vertical = 4.dp)) {
                    Text(stringResource(problem.problemTitle()), maxLines = 2, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.bodySmall)
                    problem.activityConfirmedAt?.let {
                        Text(stringResource(R.string.sync_confirmed, activityTimeText(it)), modifier = Modifier.testTag("activity-confirmed"),
                            color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.labelSmall)
                    }
                }
                if (shown.size > 1) Text(shown.size.toString(), Modifier.testTag("conversation-problem-count"), style = MaterialTheme.typography.labelMedium)
            }
            TextButton(onClick = retry, enabled = !state.readRecoveryPending, contentPadding = PaddingValues(horizontal = 10.dp),
                modifier = Modifier.widthIn(min = 80.dp).heightIn(min = 48.dp).testTag("conversation-retry")) {
                if (state.readRecoveryPending) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 1.5.dp)
                else Text(stringResource(R.string.ui_retry), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
    }
    if (details) AlertDialog(onDismissRequest = { details = false }, title = { Text(stringResource(R.string.conversation_problem_details)) }, text = {
        Column(Modifier.heightIn(max = 320.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            shown.forEach { message ->
                Text(failureResource(message)?.let { stringResource(it) } ?: message.take(2000), style = MaterialTheme.typography.bodyMedium)
            }
        }
    }, confirmButton = { TextButton(onClick = { details = false }, modifier = Modifier.testTag("conversation-problem-close")) { Text(stringResource(R.string.ui_close)) } })
}
