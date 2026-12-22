package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp

private fun TimelineEvent.isComputerStep() = group?.actionKind == "computerUse" ||
    activity?.actionKind == "computerUse" || activity?.let { it.actionKind == null && it.title == "cua_repl / js" } == true

private fun TimelineEvent.canSummarize(): Boolean {
    if (foldedBy != null) return false
    group?.let { return it.kind == "actions" && !(it.running && isComputerStep()) }
    participant?.let {
        return it.event in listOf("started", "updated", "completed") &&
            it.agent.phase !in listOf("failed", "interrupted", "waiting")
    }
    val item = activity ?: return false
    if (item.kind != "tool" || item.image != null || item.status != "completed" || item.actionKind == "contextCompaction") return false
    return item.groupable || historyWorkKind(this) != null || isComputerStep() || item.actionKind == "github"
}

/** Only sibling descriptors are inspected. Nested command and browser bodies retain their individual steps. */
internal fun MutableList<ConversationRow>.appendCompactWork(turn: Turn, nodes: List<TimelineEvent>, expanded: Set<String>,
    lastEventId: String?, emit: (TimelineEvent) -> Unit) {
    var start = 0
    while (start < nodes.size) {
        if (!nodes[start].canSummarize()) {
            emit(nodes[start++])
            continue
        }
        var end = start + 1
        while (end < nodes.size && nodes[end].canSummarize()) end++
        val members = nodes.subList(start, end)
        val agents = members.filter { it.participant != null }
        val actions = members.size - agents.size
        // Preserve the familiar agent / one command / other agent sequence.
        val repeated = agents.distinctBy { it.participant!!.agent.id }.size < agents.size
        if (members.size >= 3 && (actions >= 2 || actions == 1 && repeated)) {
            // Live tails grow forward, completed pages backward. A descriptor's id
            // changes with its body, but its source key survives those updates.
            val edge = if (turn.status == "completed") members.last() else members.first()
            val source = edge.group?.key?.removePrefix("work:${turn.id}:") ?: edge.id
            val key = "work:${turn.id}:compact:$source"
            val open = key in expanded
            add(ConversationRow(key, turn, expanded = open, serverProjected = true, work = members,
                subagentEvents = agents, lastInTurn = !open && members.last().id == lastEventId))
            if (open) members.forEach(emit)
        } else members.forEach(emit)
        start = end
    }
}

@Composable internal fun RowScope.CompactWorkLabel(row: ConversationRow, state: HistoryRowUiState) {
    val color = MaterialTheme.colorScheme.onSurfaceVariant
    val agents = row.subagentEvents.distinctBy { it.participant!!.agent.id }
    val visible = agents.take(2).map { it.participant!!.agent.id }
    val palettes = subagentPaletteIndices(visible)
    val running = state.runningSubagentEvents
    val tools = row.work.filter { it.participant == null }
    val computer = tools.all { it.isComputerStep() }
    val files = tools.any { "files" in it.group?.categories.orEmpty() || historyWorkKind(it) == HistoryWorkKind.Files }
    val commands = tools.any { "commands" in it.group?.categories.orEmpty() || historyWorkKind(it) == HistoryWorkKind.Commands }
    val icon = when {
        computer -> ChatGlyph.Monitor
        files -> ChatGlyph.Edit
        commands -> ChatGlyph.Terminal
        else -> ChatGlyph.Plugin
    }
    val label = when {
        agents.isNotEmpty() -> stringResource(when {
            files && commands -> R.string.history_batch_files_agents
            commands -> R.string.history_batch_commands_agents
            else -> R.string.history_batch_actions_agents
        })
        computer -> stringResource(R.string.history_computer_use)
        else -> pluralStringResource(R.plurals.history_batch_actions, tools.size, tools.size)
    }
    Row(horizontalArrangement = Arrangement.spacedBy(3.dp), verticalAlignment = Alignment.CenterVertically) {
        ChatIcon(icon, modifier = Modifier.size(18.dp), tint = color, strokeWidth = 1.65f)
        visible.forEachIndexed { index, id ->
            val active = row.subagentEvents.any { it.id in running && it.participant?.agent?.id == id }
            SubagentTimelineIcon(id, Modifier.size(16.dp).testTag("compact-agent-$id"), active, palettes[index])
        }
    }
    Text(label, Modifier.weight(1f), style = MaterialTheme.typography.bodyMedium, color = color, maxLines = 1, overflow = TextOverflow.Ellipsis)
    if (!row.expanded && state.turnCurrent == true && row.turn.status == "inProgress" && tools.any { it.group?.running == true })
        CircularProgressIndicator(Modifier.size(14.dp), strokeWidth = 1.5.dp, color = color)
}
