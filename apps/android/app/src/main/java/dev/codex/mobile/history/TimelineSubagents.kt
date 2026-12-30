package dev.codex.mobile

import android.icu.text.ListFormatter
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.size
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp

/** Group visible source neighbors while keeping every child's exact navigation target. */
internal fun groupTimelineSubagents(rows: List<ConversationRow>): List<ConversationRow> = buildList {
    var index = 0
    while (index < rows.size) {
        val first = rows[index]
        val participant = first.event?.participant
        if (participant == null) {
            add(first)
            index++
            continue
        }
        val children = hashSetOf(participant.agent.id)
        var end = index + 1
        while (end < rows.size) {
            val next = rows[end]
            val child = next.event?.participant ?: break
            if (next.turn.id != first.turn.id || next.nested != first.nested || next.sourceGroupId != first.sourceGroupId ||
                child.event != participant.event || !children.add(child.agent.id)) break
            end++
        }
        if (end == index + 1) add(first)
        else {
            val members = rows.subList(index, end)
            // Live updates append. Archived history can prepend an earlier page.
            val anchor = if (first.turn.status == "inProgress") first else members.last()
            add(anchor.copy(subagentEvents = members.map { requireNotNull(it.event) }, lastInTurn = members.last().lastInTurn))
        }
        index = end
    }
}

internal fun ConversationRow.historyAnchorKeys(): Sequence<String> = sequence {
    yield(key)
    // An open summary has real child rows with their own exact anchors.
    if (serverProjected && work.isNotEmpty()) {
        if (!expanded) for (member in work) {
            member.group?.key?.let { yield(it) }
            yield(timelineEventKey(turn.id, member.id))
        }
    } else for (member in subagentEvents) {
        yield(timelineEventKey(turn.id, member.id))
    }
}

internal fun ConversationRow.containsHistoryAnchor(anchor: String): Boolean = historyAnchorKeys().any { it == anchor }

@Composable
internal fun TimelineSubagentRow(row: ConversationRow, current: Boolean, running: Set<String>, controller: HistoryTimelineUiActions) {
    val event = requireNotNull(row.event)
    val events = row.subagentEvents.ifEmpty { listOf(event) }
    val grouped = events.size > 1
    val participants = events.map { requireNotNull(it.participant) }
    val participant = participants.first()
    val visible = participants.take(3)
    val palettes = remember(participants) { subagentPaletteIndices(participants.map { it.agent.id }) }
    val locale = LocalConfiguration.current.locales[0]
    val names = remember(visible, locale) {
        ListFormatter.getInstance(locale).format(visible.map { it.agent.title })
    }
    val label = stringResource(when (participant.event) {
        "started" -> R.string.timeline_subagents_started
        "completed" -> R.string.timeline_subagents_finished
        "interrupted" -> R.string.timeline_subagents_interrupted
        "updated" -> if (running.size == events.size) R.string.timeline_subagents_working else R.string.timeline_subagents_updated
        else -> R.string.timeline_subagents_activity
    }, names)
    var menuOpen by remember(row.key) { mutableStateOf(false) }
    val openLabel = if (grouped) stringResource(R.string.timeline_subagents_choose)
        else stringResource(R.string.ui_open_named, participant.agent.title)
    val description = listOfNotNull(
        if (grouped) semanticCount(R.plurals.semantic_subagents, events.size) else stringResource(R.string.ui_subagent),
        observedDescription(current),
        stringResource(R.string.semantic_running).takeIf { running.isNotEmpty() },
    ).joinToString("; ")
    Box(Modifier.fillMaxWidth().testTag("timeline-event-${event.id}").semantics { stateDescription = description }) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(role = Role.Button, onClickLabel = openLabel) {
                if (grouped) menuOpen = true else controller.openTimelineChild(row.turn.id, event.id)
            }.testTag(if (grouped) "timeline-subagent-group-${event.id}" else "timeline-subagent-${event.id}"),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(2.dp)) {
                visible.forEachIndexed { index, child ->
                    SubagentTimelineIcon(
                        child.agent.id,
                        Modifier.size(16.dp).alpha(if (events[index].id in running) 1f else .84f)
                            .testTag("timeline-subagent-icon-${events[index].id}"),
                        events[index].id in running,
                        palettes[index],
                    )
                }
                if (visible.size < participants.size) {
                    Text(stringResource(R.string.timeline_subagents_more, participants.size - visible.size),
                        style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            // Keep the first task and the shared lifecycle suffix visible on narrow phones.
            Text(label, Modifier.weight(1f), style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.MiddleEllipsis)
            if (grouped) ChatIcon(ChatGlyph.ChevronDown, modifier = Modifier.size(14.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (grouped) DropdownMenu(expanded = menuOpen, onDismissRequest = { menuOpen = false }) {
            events.forEachIndexed { index, item ->
                val child = requireNotNull(item.participant).agent
                DropdownMenuItem(
                    text = { Text(child.title) },
                    leadingIcon = { SubagentTimelineIcon(child.id, running = item.id in running, paletteIndex = palettes[index]) },
                    onClick = { menuOpen = false; controller.openTimelineChild(row.turn.id, item.id) },
                    modifier = Modifier.testTag("timeline-subagent-choice-${item.id}"),
                )
            }
        }
    }
}
