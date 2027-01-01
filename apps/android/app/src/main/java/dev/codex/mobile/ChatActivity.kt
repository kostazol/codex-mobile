package dev.codex.mobile

import androidx.compose.ui.res.stringResource
import androidx.compose.ui.res.pluralStringResource

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay

/** All text comes from the bounded activity contract, including reasoning summaries. */
@Composable internal fun ChatActivityPanel(turnId: String, items: List<ActivityItem>, truncated: Boolean, state: ActivityUiState, controller: ActivityUiActions, current: Boolean = true) {
    if (items.isEmpty() && !truncated) return
    var expanded by rememberSaveable(turnId) { mutableStateOf(false) }
    var openSummaries by rememberSaveable(turnId) { mutableStateOf(emptyList<String>()) }
    val failed = items.count { it.status == "failed" }
    val working = current && items.any { it.status == "running" }
    val status = when { failed > 0 -> pluralStringResource(R.plurals.ui_failed_count, failed, failed); !current -> stringResource(R.string.ui_saved); working -> stringResource(R.string.ui_working); items.isNotEmpty() && items.all { it.status == "completed" } -> stringResource(R.string.ui_done); else -> null }
    val disclosure = disclosureDescription(expanded)
    val target = state.activityDetailTarget?.takeIf { it.threadId == state.selectedId && it.turnId == turnId }
    Column(Modifier.fillMaxWidth()) {
        Row(Modifier.fillMaxWidth().clickable(role = Role.Button) {
            expanded = !expanded
            if (!expanded && target != null) controller.closeActivityDetail()
        }.heightIn(min = 44.dp).testTag("activity-toggle-$turnId").semantics { stateDescription = disclosure }, verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            if (working) CircularProgressIndicator(Modifier.size(14.dp), strokeWidth = 1.5.dp, color = MaterialTheme.colorScheme.onSurfaceVariant)
            else ChatIcon(ChatGlyph.File, modifier = Modifier.size(15.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
            Text(stringResource(R.string.ui_activity_count, items.size) + (status?.let { " · $it" } ?: ""), style = MaterialTheme.typography.bodyMedium, color = if (failed > 0) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
            ChatIcon(ChatGlyph.ChevronDown, if (expanded) stringResource(R.string.ui_collapse_activity) else stringResource(R.string.ui_expand_activity), modifier = Modifier.size(14.dp).graphicsLayer { rotationZ = if (expanded) 0f else -90f }, tint = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (expanded) {
            if (!current) Text(stringResource(R.string.ui_saved_activity), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            items.forEach { item ->
                if (item.image != null) { ViewedImageActivity(turnId, item, current, state.media, controller.media); return@forEach }
                val opened = if (item.kind == "tool") target?.itemId == item.id else item.id in openSummaries
                val title = item.title.ifBlank { when (item.kind) { "reasoning" -> stringResource(R.string.ui_reasoning); "plan" -> stringResource(R.string.ui_plan); else -> stringResource(R.string.ui_tool) } }
                val description = listOf(protocolStateDescription(item.status), disclosureDescription(opened)).joinToString("; ")
                val preview = item.text.lineSequence().firstOrNull { it.isNotBlank() }?.trim().orEmpty()
                Row(Modifier.fillMaxWidth().clickable(role = Role.Button) {
                    if (item.kind == "tool") {
                        if (opened) controller.closeActivityDetail() else controller.openActivityDetail(turnId, item.id)
                    } else openSummaries = if (opened) openSummaries - item.id else openSummaries + item.id
                }.heightIn(min = 44.dp).testTag("activity-item-${item.id}").semantics { stateDescription = description }, verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        when {
                            item.status == "running" && current -> CircularProgressIndicator(Modifier.size(14.dp), strokeWidth = 1.5.dp, color = MaterialTheme.colorScheme.onSurfaceVariant)
                            item.status == "completed" -> ChatIcon(ChatGlyph.Check, stringResource(R.string.ui_completed), modifier = Modifier.size(15.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
                            else -> ChatIcon(ChatGlyph.File, modifier = Modifier.size(15.dp), tint = if (item.status == "failed") MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                    Text(title, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.widthIn(max = 126.dp))
                    Text(preview, style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.weight(1f))
                    if (item.status == "failed") Text(stringResource(R.string.ui_failed), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.error)
                    ChatIcon(ChatGlyph.ChevronDown, if (opened) stringResource(R.string.ui_collapse_named, title) else stringResource(R.string.ui_expand_named, title), modifier = Modifier.size(12.dp).graphicsLayer { rotationZ = if (opened) 0f else -90f }, tint = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                if (opened) {
                    if (item.kind == "tool") ActivityDetailBody(turnId, item, state, controller)
                    else Column(Modifier.fillMaxWidth().padding(start = 20.dp, top = 4.dp, bottom = 12.dp).testTag("activity-summary-${item.id}"), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        SelectionContainer { Text(item.text, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant) }
                        if (item.truncated) Text(stringResource(R.string.ui_summary_shortened), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
            }
            if (truncated) Text(stringResource(R.string.ui_activity_limited), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(vertical = 8.dp))
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant, modifier = Modifier.padding(top = 4.dp))
        }
    }
}

@Composable internal fun ActivityDetailBody(turnId: String, item: ActivityItem, state: ActivityUiState, controller: ActivityUiActions) {
    val detail = state.activityDetail?.takeIf { it.threadId == state.selectedId && it.turnId == turnId && it.itemId == item.id }
    Column(Modifier.fillMaxWidth().padding(start = 20.dp, top = 4.dp, bottom = 12.dp).testTag("activity-detail-${item.id}"), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(when (detail?.status ?: item.status) { "running" -> if (state.activityDetailCurrent) stringResource(R.string.ui_running) else stringResource(R.string.ui_last_running); "completed" -> stringResource(R.string.ui_completed); "failed" -> stringResource(R.string.ui_failed); else -> stringResource(R.string.ui_status_unavailable) }, style = MaterialTheme.typography.labelMedium, modifier = Modifier.weight(1f), color = if ((detail?.status ?: item.status) == "failed") MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
            if (detail != null && state.activityDetailError == null) TextButton(onClick = controller::retryActivityDetail, enabled = !state.activityDetailBusy, modifier = Modifier.testTag("activity-detail-refresh")) { Text(stringResource(R.string.ui_refresh)) }
            IconButton(onClick = controller::closeActivityDetail, modifier = Modifier.testTag("activity-detail-close")) { ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_close_command), modifier = Modifier.size(16.dp)) }
        }
        if (state.activityDetailBusy) LinearProgressIndicator(Modifier.fillMaxWidth().testTag("activity-detail-loading"), color = MaterialTheme.colorScheme.onSurfaceVariant)
        state.activityDetailError?.takeUnless { LocalConversationRecovery.current }?.let { error ->
            Text(userErrorText(error), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
            if (state.detailsSupported) TextButton(onClick = controller::retryActivityDetail, enabled = !state.activityDetailBusy, modifier = Modifier.testTag("activity-detail-retry")) { Text(stringResource(R.string.ui_retry)) }
        }
        if ((detail == null || !detail.available) && item.text.isNotBlank()) ActivityTextBlock(stringResource(R.string.ui_preview), item.text, "preview")
        if (detail != null) {
            if (!state.activityDetailCurrent) Text(stringResource(R.string.ui_saved_details), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            if (!detail.available) Text(detail.unavailableReason ?: stringResource(R.string.ui_activity_details_missing), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            detail.command?.let { ActivityTextBlock(stringResource(R.string.ui_command), it, "command") }
            detail.output?.let { ActivityTextBlock(stringResource(R.string.ui_output), it, "output") }
            if (detail.available && detail.output == null) Text(stringResource(R.string.ui_no_output), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            detail.exitCode?.let { Text(stringResource(R.string.ui_exit_code, it), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant) }
            if (detail.truncated) Text(stringResource(R.string.ui_details_shortened), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable private fun ActivityTextBlock(label: String, text: String, tag: String) {
    val clipboard = LocalClipboardManager.current
    var copied by remember(text) { mutableStateOf(false) }
    Column(Modifier.fillMaxWidth().background(MaterialTheme.colorScheme.surfaceContainerLow, RoundedCornerShape(10.dp))) {
        Row(Modifier.fillMaxWidth().padding(start = 12.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(label, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.weight(1f))
            TextButton(onClick = { clipboard.setText(AnnotatedString(text)); copied = true }, modifier = Modifier.testTag("copy-activity-$tag")) {
                ChatIcon(if (copied) ChatGlyph.Check else ChatGlyph.Copy, modifier = Modifier.size(15.dp)); Spacer(Modifier.width(4.dp)); Text(if (copied) stringResource(R.string.ui_copied) else stringResource(R.string.ui_copy), style = MaterialTheme.typography.labelMedium)
            }
        }
        SelectionContainer {
            Text(text.ifEmpty { "(empty)" }, style = MaterialTheme.typography.bodySmall.copy(fontFamily = FontFamily.Monospace), modifier = Modifier.fillMaxWidth().heightIn(max = 240.dp).verticalScroll(rememberScrollState()).padding(start = 12.dp, end = 12.dp, bottom = 12.dp).testTag("activity-detail-$tag"))
        }
    }
}

@Composable internal fun ActivityProgressRow(
    spinning: Boolean,
    modifier: Modifier,
    content: @Composable RowScope.() -> Unit,
) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 6.dp).then(modifier),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        if (spinning) CircularProgressIndicator(Modifier.size(15.dp), strokeWidth = 1.5.dp,
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        content()
    }
}

@Composable internal fun ChatActivityProgress(state: ActivityProgressUiState, retry: () -> Unit) =
    ChatActivityProgress(state, retry, retryTurn = {})

@Composable internal fun ChatActivityProgress(state: ActivityProgressUiState, retry: () -> Unit, retryTurn: (String) -> Unit,
    onCheckUsageLimits: (() -> Unit)? = null,
    onRefreshUsageContinuation: (UsageLimitContinuationTarget) -> Unit = {},
    onChangeUsageContinuation: (UsageLimitContinuationTarget, Boolean) -> Unit = { _, _ -> },
) {
    val failure = state.failure
    if (failure != null) {
        val attempt = state.retry
        Surface(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 4.dp).testTag("turn-failure"),
            shape = RoundedCornerShape(12.dp), color = MaterialTheme.colorScheme.errorContainer) {
            Column(Modifier.padding(horizontal = 12.dp, vertical = 8.dp)) {
                val message = when (failure.kind) {
                    "capacity" -> R.string.turn_failure_capacity
                    "usage_limit" -> R.string.turn_failure_usage_limit
                    else -> R.string.turn_failure_generic
                }
                Text(stringResource(message), color = MaterialTheme.colorScheme.onErrorContainer)
                val hint = when {
                    attempt?.uncertain == true -> R.string.turn_retry_uncertain
                    attempt?.failed == true -> R.string.turn_retry_failed
                    failure.kind == "capacity" && !failure.canRetry && state.activityCurrent -> R.string.turn_retry_desktop
                    else -> null
                }
                if (hint != null) Text(stringResource(hint), style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onErrorContainer)
                if (failure.canRetry && attempt?.locked != true) TextButton(
                    onClick = { retryTurn(failure.turnId) }, enabled = attempt?.busy != true,
                    modifier = Modifier.testTag("turn-retry")) { Text(stringResource(R.string.ui_retry)) }
                if (failure.kind == "usage_limit") UsageLimitContinuationControls(state.usageLimitContinuation,
                    onCheckUsageLimits.takeIf { state.usageStatusAvailable }, onRefreshUsageContinuation, onChangeUsageContinuation)
            }
        }
        return
    }
    val readError = state.activityError.takeUnless { LocalConversationRecovery.current }
    val phase = state.phase
    val active = phase == "running" || phase == "waiting"
    val currentItem = state.currentItem
    val progress = state.progress
    if (!active && state.lastKnownPhase == null && readError == null && (progress == null || (state.activityCurrent && phase == "idle"))) return
    val description = listOf(protocolStateDescription(phase), observedDescription(state.activityCurrent, R.string.semantic_details_unavailable)).joinToString("; ")
    ActivityProgressRow(spinning = phase == "running" && state.lastKnownPhase == null,
        modifier = Modifier.testTag("activity-progress").semantics { stateDescription = description }) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            val headline = when {
                progress != null && !state.activityCurrent -> stringResource(R.string.ui_last_observed, progress.text)
                state.lastKnownPhase != null -> stringResource(R.string.ui_last_observed_badge, protocolStateDescription(state.lastKnownPhase))
                progress != null && !active -> stringResource(R.string.ui_last_step, progress.text)
                progress != null -> progress.text
                phase == "running" -> currentItem?.title?.takeIf { it.isNotBlank() } ?: stringResource(R.string.ui_working)
                phase == "waiting" -> stringResource(R.string.ui_waiting_input)
                else -> stringResource(R.string.ui_activity_updates_failed)
            }
            Text(headline, maxLines = if (progress != null) 2 else 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = if (progress != null) Modifier.testTag("activity-headline") else Modifier)
            if (progress != null && phase == "waiting" && state.lastKnownPhase == null) Text(stringResource(R.string.ui_waiting_input), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            state.timing?.let { ActivityTimingLabel(it) }
            if (progress?.truncated == true) Text(stringResource(R.string.ui_progress_shortened), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.testTag("activity-headline-truncated"))
            val preview = if (progress == null) currentItem?.text?.lineSequence()?.firstOrNull { it.isNotBlank() } else null
            if (preview != null) Text(preview, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            if (active && readError != null) Text(stringResource(R.string.ui_activity_unavailable), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (readError != null) TextButton(onClick = retry, modifier = Modifier.testTag("activity-retry")) { Text(stringResource(R.string.ui_retry)) }
    }
}

@Composable internal fun activityTimeText(timestamp: Long): String {
    val context = LocalContext.current
    val date = java.util.Date(timestamp)
    val time = android.text.format.DateFormat.getTimeFormat(context).format(date)
    if (android.text.format.DateUtils.isToday(timestamp)) return time
    return android.text.format.DateFormat.getDateFormat(context).format(date) + " " + time
}

@Composable private fun ActivityTimingLabel(timing: ActivityTiming) {
    val step = timing.progressAt?.let { stringResource(R.string.activity_step_seen, activityTimeText(it)) }
    val elapsed = timing.elapsedMs?.let { base ->
        // Keep the ticker local to the active readout. A failed read removes it.
        var seconds by remember(timing) { mutableLongStateOf(base / 1000) }
        LaunchedEffect(timing) {
            while (true) {
                seconds = statusObservationNow(base, timing.receivedNanos, System.nanoTime()) / 1000
                delay(1000)
            }
        }
        stringResource(R.string.activity_elapsed, android.text.format.DateUtils.formatElapsedTime(seconds))
    }
    Text(listOfNotNull(elapsed, step).joinToString(" · "), modifier = Modifier.testTag("activity-timing"),
        style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
}
