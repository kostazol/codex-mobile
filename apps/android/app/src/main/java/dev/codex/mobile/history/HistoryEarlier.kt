package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp

/** One visible loading boundary, before all readable conversation content. */
@Composable internal fun HistoryEarlier(
    state: HistoryPagingUiState,
    controller: HistoryPagingUiActions,
    onLoadLatest: (String) -> Unit = controller::reloadTimeline,
    onLoadEarlier: () -> Unit = { controller.loadEarlierHistory() },
) {
    val busy = state.busy
    val error = state.error
    val controlHeight = 48.dp
    Column(Modifier.fillMaxWidth().padding(vertical = 12.dp).testTag("history-earlier-boundary"), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        when {
            busy -> Row(
                // A shorter loading row would clamp the reverse list at its upper edge.
                Modifier.heightIn(min = controlHeight).testTag("history-earlier-loading"),
                horizontalArrangement = Arrangement.spacedBy(12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
                Text(stringResource(R.string.history_loading_earlier), style = MaterialTheme.typography.bodyMedium)
            }
            error != null -> if (!LocalConversationRecovery.current) ErrorCard(error, onLoadEarlier, Modifier.testTag("history-earlier-error"), actionLabel = stringResource(R.string.history_retry_earlier))
            state.canLoadEarlier -> TextButton(onClick = onLoadEarlier, modifier = Modifier.fillMaxWidth().heightIn(min = controlHeight).testTag("load-older")) {
                Text(stringResource(R.string.history_load_earlier))
            }
            state.beginning -> Text(stringResource(R.string.history_beginning), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        state.newerTurnId?.let { turnId ->
            TextButton(onClick = { onLoadLatest(turnId) }, modifier = Modifier.testTag("latest-events-$turnId")) { Text(stringResource(R.string.history_newer_available)) }
        }
        state.timelineRetry?.takeUnless { LocalConversationRecovery.current }?.let { retry ->
            ErrorCard(retry.error, { controller.refreshTimeline(retry.turnId) }, actionLabel = stringResource(R.string.history_retry_earlier))
        }
    }
}
