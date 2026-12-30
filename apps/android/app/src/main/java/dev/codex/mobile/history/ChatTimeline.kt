package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource

internal data class ConversationRow(val key: String, val turn: Turn, val event: TimelineEvent? = null, val controls: Boolean = false, val lastInTurn: Boolean = false,
    val previousCount: Int = 0, val expanded: Boolean = false, val partial: Boolean = false, val showCopy: Boolean = true,
    val work: List<TimelineEvent> = emptyList(), val nested: Boolean = false, val timestamp: Long? = null,
    val remoteGroup: HistoryGroup? = null, val remoteControl: HistoryGroup? = null, val serverProjected: Boolean = false,
    val sourceGroupId: String? = null, val subagentEvents: List<TimelineEvent> = emptyList(),
    val savedUngrouped: Boolean = false, val cachedSnapshot: Boolean = false,
    val settingsChanges: List<HistorySettingChange> = emptyList())

/** Two disclosure levels preserve source order and the original per-event keys. */
internal fun conversationRows(state: ScreenState, expandedWork: Set<String> = emptySet()): List<ConversationRow> {
    return historyProjection(state, expandedWork).rows
}

internal fun projectConversationRows(state: ScreenState, expandedWork: Set<String>, source: HistorySourceIndex, slice: HistorySlice): List<ConversationRow> {
    val turns = slice.turns
    val work = groupHistoryWork(turnRows(state, turns, expandedWork, source), expandedWork)
    val visible = questionReplyRows(state, groupTimelineSubagents(work), source)
    return historySettingsRows(turns, visible, state.speedChanges)
}

private fun turnRows(state: ScreenState, turns: List<Turn>, expandedWork: Set<String>, source: HistorySourceIndex): List<ConversationRow> = buildList {
    val mixedSnapshot = state.displaysSavedUngroupedHistory()
    val savedActivity = state.savedHistoryActivity().takeIf { mixedSnapshot }
    for (turn in turns) {
        if (mixedSnapshot) {
            val grouped = state.groupedHistoryPage(turn)
            if (grouped != null) {
                addAll(lazyHistoryRows(turn, grouped, state, expandedWork, cachedSnapshot = true, source = source))
            } else {
                val activity = savedActivity?.takeIf { it.turnId == turn.id }
                val savedTurn = turn.copy(activity = (turn.activity + activity?.items.orEmpty()).associateBy { it.id }.values.toList(),
                    activityTruncated = turn.activityTruncated || activity?.truncated == true)
                add(ConversationRow("summary:${turn.id}", savedTurn, lastInTurn = true, savedUngrouped = true))
            }
            continue
        }
        val page = state.timelines[turn.id]?.page
        if (page?.grouped == true) { addAll(lazyHistoryRows(turn, page, state, expandedWork, source = source)); continue }
        if (page == null || page.events.isEmpty()) {
            // A whole-turn summary can hide missing events between its user and
            // final reply. Preview only the source tail; event loading prepends
            // to that same identity instead of opening a gap in its middle.
            turn.messages.lastOrNull()?.let { message ->
                add(ConversationRow(timelineEventKey(turn.id, message.id), turn, TimelineEvent(message.id, "message", message = message), lastInTurn = true, showCopy = turn.status == "completed"))
            }
        }
        else {
            val events = page.events
            val finalIndex = events.lastIndex.takeIf { turn.status == "completed" && events.lastOrNull()?.message?.role == "assistant" } ?: -1
            val foldable = (0 until finalIndex).filter { index -> events[index].message?.role != "user" &&
                events[index].message?.questions.isNullOrEmpty() && events[index].message?.questionReplies.isNullOrEmpty() }.toSet()
            val count = foldable.size
            val firstUser = events.indexOfFirst { it.message?.role == "user" }
            val groupKey = "previous:${turn.id}:${events.lastOrNull()?.id}"
            val expanded = groupKey in expandedWork
            events.forEachIndexed { index, event ->
                if (index == foldable.firstOrNull()) add(ConversationRow(groupKey, turn, previousCount = count, expanded = expanded, partial = page.olderCursor != null || page.truncated))
                if (count == 0 || index !in foldable || expanded)
                    add(ConversationRow(timelineEventKey(turn.id, event.id), turn, event, lastInTurn = index == events.lastIndex,
                        showCopy = turn.status == "completed" && index == finalIndex,
                        timestamp = turn.startedAt?.takeIf { index == firstUser && it in 1..253402300799999L }))
            }
        }
    }
    if (savedActivity != null && turns.none { it.id == savedActivity.turnId } && (savedActivity.items.isNotEmpty() || savedActivity.truncated)) {
        val turn = Turn(savedActivity.turnId ?: "current", "inProgress", messages = emptyList(),
            activity = savedActivity.items, activityTruncated = savedActivity.truncated)
        add(ConversationRow("live-activity-${savedActivity.turnId}", turn, savedUngrouped = true))
    }
}

@Composable internal fun ConversationTimelineRow(row: ConversationRow, state: HistoryRowUiState, controller: HistoryTimelineUiActions, onAnchorGroup: (String) -> Unit = {}, onToggleWork: (String) -> Unit = {}) {
    if (row.settingsChanges.isNotEmpty()) {
        HistorySettingsDivider(row, state.historyModelNames)
        return
    }
    val disclosure = disclosureDescription(row.expanded)
    val turnTag = if (row.lastInTurn) Modifier.testTag("turn-${row.turn.id}") else Modifier
    fun toggle(key: String) {
        onToggleWork(key)
        if (row.cachedSnapshot && !row.expanded) row.remoteGroup?.let { controller.loadHistoryGroup(row.turn.id, it) }
    }
    Column(turnTag.fillMaxWidth().padding(start = if (row.nested) 18.dp else 0.dp)) {
        row.remoteGroup?.let { group ->
            LaunchedEffect(state.selectedId, group.id, row.expanded, state.turnCurrent, row.cachedSnapshot) {
                if (row.expanded && !row.cachedSnapshot) controller.loadHistoryGroup(row.turn.id, group)
            }
        }
        row.timestamp?.let { HistoryTimestamp(it) }
        when {
            row.remoteControl != null -> HistoryGroupControls(row.turn.id, row.remoteControl, state.control, controller, onAnchorGroup)
            row.previousCount > 0 || row.remoteGroup?.kind == "work" -> {
                val count = if (row.remoteGroup != null && row.remoteGroup.count == null) stringResource(R.string.history_group_unknown)
                    else if (row.partial) stringResource(R.string.history_previous_partial, row.previousCount)
                    else pluralStringResource(R.plurals.history_previous_messages, row.previousCount, row.previousCount)
                Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(role = Role.Button) { toggle(row.key) }
                    .testTag(row.key).semantics { stateDescription = disclosure }, verticalAlignment = Alignment.CenterVertically) {
                    Text(count, Modifier.weight(1f, fill = false), style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Spacer(Modifier.width(4.dp))
                    HistoryDisclosure(row, state, stringResource(if (row.expanded) R.string.history_collapse else R.string.history_expand))
                }
            }
            row.work.isNotEmpty() || row.remoteGroup?.kind == "actions" -> HistoryWorkHeader(row, state, ::toggle)
            row.event?.participant != null -> TimelineSubagentRow(row, state.eventCurrent, state.runningSubagentEvents, controller)
            row.event != null -> TimelineEventView(row.turn.id, row.event, state.eventCurrent, state, controller, row.showCopy, row.turn.status == "inProgress")
            row.savedUngrouped -> {
                Column(verticalArrangement = Arrangement.spacedBy(22.dp)) {
                    state.messages.filter { it.message.role == "user" }.forEach { message -> key(message.message.id) { MessageView(message, row.turn.id, controller.messages) } }
                    ChatActivityPanel(row.turn.id, row.turn.activity, row.turn.activityTruncated, state.activity, controller.activity, current = false)
                    state.messages.filter { it.message.role != "user" }.forEach { message -> key(message.message.id) { MessageView(message, row.turn.id, controller.messages) } }
                    if (row.turn.truncated) Text(stringResource(R.string.ui_details_on_pc), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            else -> {
                Column(verticalArrangement = Arrangement.spacedBy(22.dp)) {
                    state.messages.forEach { message -> key(message.message.id) { MessageView(message, row.turn.id, controller.messages) } }
                }
            }
        }
    }
}

@Composable private fun HistoryTimestamp(timestamp: Long) {
    val context = LocalContext.current
    val date = java.util.Date(timestamp)
    val time = android.text.format.DateFormat.getTimeFormat(context).format(date)
    val day = if (android.text.format.DateUtils.isToday(timestamp)) stringResource(R.string.history_today)
        else android.text.format.DateFormat.getMediumDateFormat(context).format(date)
    Text("$day $time", Modifier.fillMaxWidth().padding(top = 12.dp, bottom = 8.dp).testTag("history-timestamp"),
        style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, textAlign = androidx.compose.ui.text.style.TextAlign.Center)
}

@Composable private fun HistoryWorkHeader(row: ConversationRow, state: HistoryRowUiState, toggle: (String) -> Unit) {
    val running = row.remoteGroup?.running == true && state.turnCurrent == true
    val disclosure = disclosureDescription(row.expanded)
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(role = Role.Button) { toggle(row.key) }.testTag(row.key)
        .semantics { stateDescription = disclosure },
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        if (row.serverProjected && row.work.isNotEmpty()) CompactWorkLabel(row, state)
        else HistoryActivityText(historyActionLabel(row, running), running && !row.expanded)
        HistoryDisclosure(row, state, stringResource(if (row.expanded) R.string.history_work_collapse else R.string.history_work_expand))
    }
}

private fun groupLoading(row: ConversationRow, window: HistoryGroupUiState) =
    row.remoteGroup != null && row.expanded && (window.busy || window.olderBusy || !row.cachedSnapshot && !window.hasPage && window.error == null)

@Composable private fun HistoryDisclosure(row: ConversationRow, state: HistoryRowUiState, description: String) {
    // Keep a fixed arrow slot, including the frame before the request effect runs.
    Box(Modifier.size(18.dp), contentAlignment = Alignment.Center) {
        if (groupLoading(row, state.group)) CircularProgressIndicator(Modifier.size(16.dp).testTag("history-group-loading-${row.remoteGroup!!.id}"), strokeWidth = 1.5.dp, color = MaterialTheme.colorScheme.onSurfaceVariant)
        else ChatIcon(if (row.expanded) ChatGlyph.ChevronDown else ChatGlyph.ChevronRight, description, Modifier.size(14.dp), MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable private fun HistoryGroupControls(turnId: String, group: HistoryGroup, window: HistoryGroupUiState, controller: HistoryTimelineUiActions, anchor: (String) -> Unit) {
    Column(Modifier.fillMaxWidth().padding(start = 18.dp)) {
        if (window.error != null) {
            if (!LocalConversationRecovery.current) {
            Text(userErrorText(window.error), color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
            TextButton(onClick = { if (!window.hasPage) anchor(group.key); controller.loadHistoryGroup(turnId, group, older = window.failedOlder, retry = true) }, modifier = Modifier.testTag("history-group-retry-${group.id}")) { Text(stringResource(R.string.history_group_retry)) }
            }
        } else if (window.hasOlder) TextButton(onClick = { controller.loadHistoryGroup(turnId, group, older = true) }, enabled = !window.busy && !window.olderBusy, modifier = Modifier.testTag("history-group-older-${group.id}")) { Text(stringResource(R.string.history_group_earlier)) }
    }
}

@Composable private fun TimelineEventView(turnId: String, event: TimelineEvent, current: Boolean, state: HistoryRowUiState, controller: HistoryTimelineUiActions, showCopy: Boolean, active: Boolean) {
    val description = listOf(protocolStateDescription(event.kind), observedDescription(current)).joinToString("; ")
    Column(Modifier.fillMaxWidth().testTag("timeline-event-${event.id}").semantics { stateDescription = description }) {
        when (event.kind) {
            "message" -> state.message?.let { Box(Modifier.padding(vertical = 8.dp)) { MessageView(it, turnId, controller.messages, showCopy) } }
            "activity" -> event.activity?.let { TimelineActivity(turnId, it, current, state.activity, controller.activity, active) }
        }
    }
}

@Composable private fun TimelineActivity(turnId: String, item: ActivityItem, current: Boolean, state: ActivityUiState, controller: ActivityUiActions, active: Boolean) {
    if (item.image != null) { ViewedImageActivity(turnId, item, current, state.media, controller.media); return }
    if (item.actionKind == "contextCompaction") { HistoryContextCompaction(item, current, active); return }
    if (item.kind == "reasoning") {
        ChatMarkdown(item.text, Modifier.fillMaxWidth().padding(vertical = 8.dp).testTag("activity-summary-${item.id}"))
        return
    }
    var summaryOpen by rememberSaveable(turnId, item.id) { mutableStateOf(false) }
    val opened = if (item.kind == "tool") state.activityDetailTarget?.let { it.threadId == state.selectedId && it.turnId == turnId && it.itemId == item.id } == true else summaryOpen
    val description = listOf(protocolStateDescription(item.status), disclosureDescription(opened), observedDescription(current)).joinToString("; ")
    val label = historyItemLabel(item)
    val running = item.status == "running" && current && active
    val prefix = when {
        item.status == "failed" && !active -> stringResource(R.string.history_failed)
        item.status == "running" && !running -> stringResource(R.string.history_last_running)
        else -> null
    }
    val action = stringResource(if (opened) R.string.ui_collapse_named else R.string.ui_expand_named, label.text)
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(role = Role.Button, onClickLabel = action) {
        if (item.kind == "tool") { if (opened) controller.closeActivityDetail() else controller.openActivityDetail(turnId, item.id) }
        else summaryOpen = !summaryOpen
    }.testTag("activity-item-${item.id}").semantics { stateDescription = description },
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        HistoryActivityText(if (prefix == null) label else label.copy(text = "$prefix · ${label.text}"), running)
        ChatIcon(if (opened) ChatGlyph.ChevronDown else ChatGlyph.ChevronRight, modifier = Modifier.size(14.dp),
            tint = MaterialTheme.colorScheme.onSurfaceVariant)
    }
    if (opened) {
        if (item.kind == "tool") {
            if (item.actionKind == "github") Text(item.title, Modifier.padding(start = 20.dp),
                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            ActivityDetailBody(turnId, item, state, controller)
        }
        else Column(Modifier.fillMaxWidth().padding(start = 24.dp, top = 8.dp).testTag("activity-summary-${item.id}")) {
            SelectionContainer { Text(item.text, style = MaterialTheme.typography.bodyMedium) }
            if (item.truncated) Text(stringResource(R.string.ui_summary_shortened), style = MaterialTheme.typography.labelSmall)
        }
    }
}
