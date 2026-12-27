package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay
import java.text.DateFormat
import java.text.NumberFormat
import java.util.Date

private fun percent(value: Double) = NumberFormat.getNumberInstance().apply { maximumFractionDigits = 1 }.format(value)
private fun tokens(value: Long) = NumberFormat.getIntegerInstance().format(value)
private fun date(value: Long) = DateFormat.getDateTimeInstance(DateFormat.SHORT, DateFormat.SHORT).format(Date(value))
@Composable private fun period(minutes: Long?): String = when {
    minutes == null || minutes <= 0 -> stringResource(R.string.status_period)
    minutes % 1440 == 0L -> stringResource(R.string.status_days, minutes / 1440)
    minutes % 60 == 0L -> stringResource(R.string.status_hours, minutes / 60)
    else -> stringResource(R.string.status_minutes, minutes)
}

@Composable internal fun SessionStatusMenuItem(state: SessionStatusUiState, onClick: () -> Unit) {
    val page = state.sessionStatus?.takeIf { it.threadId == state.selectedId }
    val bucket = page?.limits?.firstOrNull()
    val windows = listOfNotNull(bucket?.primary, bucket?.secondary)
    ChatOptionsMenuItem(stringResource(R.string.session_status_title), "session-status-open", onClick,
        icon = { QuotaIndicator(windows.minOfOrNull { it.remainingPercent }) }, supportingText = {
            val summary = if (windows.isEmpty()) stringResource(when { state.sessionStatusBusy -> R.string.status_loading; state.sessionStatusError != null -> R.string.status_unavailable; else -> R.string.status_unknown })
                else windows.map { window -> stringResource(R.string.status_quota_percent, percent(window.remainingPercent)) }.joinToString("\n")
            Text(summary, style = MaterialTheme.typography.bodySmall, maxLines = 4, overflow = TextOverflow.Ellipsis, modifier = Modifier.testTag("status-limits-summary"))
            if (page != null && state.sessionStatusBusy) Text(stringResource(R.string.status_loading), style = MaterialTheme.typography.labelSmall)
    })
}

@OptIn(ExperimentalLayoutApi::class)
@Composable private fun StatusModelRow(label: String, value: String, tag: String) {
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
        Text(label, Modifier.padding(end = 9.dp), style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, Modifier.testTag(tag), style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.SemiBold)
    }
}

@Composable private fun StatusModelSection(reply: SessionStatusReply?, speedTier: String?, lastKnownTier: String?) {
    val unknown = stringResource(R.string.status_model_unknown)
    val replyLabel = when (reply?.active) {
        true -> R.string.status_model_replying
        false -> R.string.status_model_last_reply
        null -> R.string.composer_model
    }
    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Text(stringResource(R.string.status_model_title), modifier = Modifier.testTag("status-model-title"),
            style = MaterialTheme.typography.titleMedium)
        StatusModelRow(stringResource(replyLabel), reply?.modelLabel ?: reply?.model?.let { turnModelLabel(it) } ?: unknown,
            "status-model")
        StatusModelRow(stringResource(R.string.status_model_effort), reply?.effort?.let { turnEffortLabel(it) } ?: unknown,
            "status-effort")
        reply?.speedTier?.let {
            StatusModelRow(stringResource(R.string.status_reply_speed), turnSpeedLabel(it), "status-reply-speed")
        }
        StatusModelRow(stringResource(R.string.status_model_speed), speedTier?.let { turnSpeedLabel(it) } ?: unknown,
            "status-speed")
        lastKnownTier?.let {
            StatusModelRow(stringResource(R.string.status_last_known_speed), turnSpeedLabel(it), "status-last-known-speed")
        }
        HorizontalDivider(Modifier.padding(top = 6.dp))
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable internal fun SessionStatusSheet(state: SessionStatusUiState, controller: SessionStatusUiActions, monotonicNanos: () -> Long = System::nanoTime) {
    val page = state.sessionStatus?.takeIf { it.threadId == state.selectedId }
    val receivedNanos = remember(page, state.sessionStatusReceivedNanos) { state.sessionStatusReceivedNanos ?: monotonicNanos() }
    var now by remember(page, receivedNanos) { mutableLongStateOf(statusObservationNow(page?.observedAt ?: 0, receivedNanos, monotonicNanos())) }
    LaunchedEffect(page, receivedNanos) { while (true) { delay(1000); now = statusObservationNow(page?.observedAt ?: 0, receivedNanos, monotonicNanos()) } }
    LaunchedEffect(state.selectedId) { while (true) { delay(15000); controller.refreshSessionStatus() } }
    ModalBottomSheet(onDismissRequest = controller::closeSessionStatus, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = MaterialTheme.colorScheme.surfaceContainerLow, modifier = Modifier.testTag("session-status-sheet")) {
        Row(Modifier.fillMaxWidth().padding(start = 22.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.session_status_title), Modifier.weight(1f), style = MaterialTheme.typography.titleLarge)
            IconButton(onClick = controller::refreshSessionStatus, enabled = !state.sessionStatusBusy, modifier = Modifier.testTag("session-status-refresh")) { ChatIcon(ChatGlyph.Retry, stringResource(R.string.status_refresh)) }
            IconButton(onClick = controller::closeSessionStatus, modifier = Modifier.testTag("session-status-close")) { ChatIcon(ChatGlyph.Close, stringResource(R.string.status_close)) }
        }
        LazyColumn(Modifier.fillMaxWidth().fillMaxHeight(.82f).testTag("session-status-details"), contentPadding = PaddingValues(start = 24.dp, end = 24.dp, top = 12.dp, bottom = 32.dp), verticalArrangement = Arrangement.spacedBy(20.dp)) {
            if (state.sessionStatusBusy) item { LinearProgressIndicator(Modifier.fillMaxWidth().testTag("session-status-loading")) }
            if (state.sessionStatusError != null) item { Column { Text(stringResource(R.string.status_unavailable), color = MaterialTheme.colorScheme.error); TextButton(onClick = controller::refreshSessionStatus, modifier = Modifier.testTag("session-status-retry")) { Text(stringResource(R.string.status_refresh)) } } }
            item { StatusModelSection(state.reply, state.speedTier, state.lastKnownTier) }
            item {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(stringResource(R.string.status_context_title), style = MaterialTheme.typography.titleMedium)
                    val context = page?.context
                    Text(if (context?.usedTokens != null && context.contextWindow != null) stringResource(R.string.status_tokens, tokens(context.usedTokens), tokens(context.contextWindow)) else if (context?.contextWindow != null) stringResource(R.string.status_window_size, tokens(context.contextWindow)) else stringResource(R.string.status_unknown), modifier = Modifier.testTag("status-context-tokens"))
                    context?.usedPercent?.let { value ->
                        Text(stringResource(R.string.status_context_summary, percent(value)), modifier = Modifier.testTag("status-context-percent"))
                        LinearProgressIndicator(progress = { (value / 100).toFloat().coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth())
                    }
                    context?.remainingTokens?.let { Text(stringResource(R.string.status_tokens_left, tokens(it))) }
                    val savedAt = context?.savedAt
                    if (savedAt != null) Text(stringResource(R.string.status_context_saved, date(savedAt)), style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.testTag("status-context-saved"))
                    else Text(stringResource(R.string.status_context_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            item { HorizontalDivider(); Spacer(Modifier.height(16.dp)); Text(stringResource(R.string.status_limits_title), style = MaterialTheme.typography.titleMedium) }
            if (page?.limits.isNullOrEmpty()) item { Text(stringResource(R.string.status_unknown), modifier = Modifier.testTag("status-limits-unknown")) }
            page?.limits?.forEach { bucket ->
                item(key = bucket.id) {
                    Column(verticalArrangement = Arrangement.spacedBy(12.dp), modifier = Modifier.testTag("status-bucket-${bucket.id}")) {
                        Text(bucket.name, style = MaterialTheme.typography.titleSmall)
                        listOfNotNull(bucket.primary, bucket.secondary).forEach { window ->
                            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                Text(stringResource(R.string.status_limit_summary, period(window.windowDurationMins), percent(window.remainingPercent)))
                                LinearProgressIndicator(progress = { (window.remainingPercent / 100).toFloat().coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth())
                                val reset = quotaResetTime(window.resetsAt, now)
                                val countdown = when (reset.unit) {
                                    QuotaResetUnit.UNKNOWN -> stringResource(R.string.status_reset_unknown)
                                    QuotaResetUnit.PENDING -> stringResource(R.string.status_reset_pending)
                                    QuotaResetUnit.REMAINING -> stringResource(R.string.status_reset_countdown, reset.days, reset.hours, reset.minutes)
                                }
                                Text(countdown, modifier = Modifier.testTag("status-reset-countdown"), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                                window.resetsAt?.let { Text(stringResource(R.string.status_reset, date(it)), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant) }
                            }
                        }
                    }
                }
            }
            item { Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (page?.truncated == true) Text(stringResource(R.string.status_more_limits))
                page?.observedAt?.let { Text(stringResource(R.string.status_updated, date(it)), style = MaterialTheme.typography.bodySmall) }
                Text(stringResource(R.string.status_scope_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            } }
        }
    }
}
