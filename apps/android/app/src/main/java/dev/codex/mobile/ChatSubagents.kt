package dev.codex.mobile

import androidx.compose.ui.res.stringResource

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp

/** Current-turn collaborators come from activity events, not the all-time child list. */
@Composable internal fun LiveSubagents(state: SubagentsUiState, controller: SubagentsUiActions) {
    val activity = state.activity?.takeIf { it.threadId == state.selectedId } ?: return
    if (activity.participants.isEmpty() && !activity.participantsTruncated) return
    val allSubagentsLabel = stringResource(R.string.ui_all_subagents)
    val description = listOf(semanticCount(R.plurals.semantic_participants, activity.participants.size), observedDescription(state.activityCurrent, R.string.semantic_last_observed)).joinToString("; ")
    Column(Modifier.fillMaxWidth().padding(vertical = 4.dp).testTag("inline-subagents").semantics { stateDescription = description }) {
        Row(Modifier.fillMaxWidth().padding(end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            LazyRow(Modifier.weight(1f).testTag("inline-subagents-list"), contentPadding = PaddingValues(start = 20.dp, end = 4.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                items(activity.participants, key = { it.agent.id }) { participant ->
                    val agent = participant.agent
                    val event = when (participant.event) { "started" -> stringResource(R.string.ui_started); "updated" -> stringResource(R.string.ui_updated); "interrupted" -> stringResource(R.string.ui_interrupted); "completed" -> stringResource(R.string.ui_reported_complete); else -> null }
                    val phase = when (agent.phase) { "running" -> stringResource(R.string.ui_working); "waiting" -> stringResource(R.string.ui_waiting); "idle" -> stringResource(R.string.ui_idle); else -> stringResource(R.string.ui_status_unavailable) }
                    val detail = if (state.activityCurrent) listOfNotNull(event, phase).joinToString(" · ") else stringResource(R.string.ui_last_observed_badge, event ?: phase)
                    val description = listOf(protocolStateDescription(participant.event), protocolStateDescription(agent.phase), observedDescription(state.activityCurrent, R.string.semantic_last_observed)).joinToString("; ")
                    Surface(onClick = { controller.openChild(agent.id) }, shape = RoundedCornerShape(16.dp), color = MaterialTheme.colorScheme.surfaceContainer, modifier = Modifier.widthIn(max = 240.dp).heightIn(min = 48.dp).testTag("inline-subagent-${agent.id}").semantics { stateDescription = description }) {
                        Column(Modifier.padding(horizontal = 12.dp, vertical = 7.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                            Text(agent.title, style = MaterialTheme.typography.labelLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(detail, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        }
                    }
                }
            }
            TextButton(onClick = controller::openSubagents, modifier = Modifier.heightIn(min = 48.dp).testTag("inline-subagents-all").semantics { contentDescription = allSubagentsLabel }) { Text(stringResource(R.string.ui_all)) }
        }
        if (activity.participantsTruncated) Text(stringResource(R.string.ui_more_participants_note), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(horizontal = 20.dp).testTag("inline-subagents-truncated"))
        if (!state.subagentsVisible && !LocalConversationRecovery.current) state.subagentsError?.let { Text(userErrorText(it), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(horizontal = 20.dp, vertical = 4.dp).testTag("inline-subagents-error")) }
    }
}

/** Only explicit direct-child relationships from the source appear in this sheet. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable internal fun SubagentsSheet(state: SubagentsUiState, controller: SubagentsUiActions) {
    val page = state.subagents?.takeIf { it.threadId == state.selectedId }
    val supported = state.supported
    val description = listOf(semanticCount(R.plurals.semantic_subagents, page?.agents?.size ?: 0), observedDescription(state.subagentsCurrent)).joinToString("; ")
    ModalBottomSheet(onDismissRequest = controller::closeSubagents, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = MaterialTheme.colorScheme.surfaceContainerLow, modifier = Modifier.testTag("subagents-sheet")) {
        Column(Modifier.fillMaxWidth().fillMaxHeight(.78f)) {
            Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f).padding(vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                    Text(stringResource(R.string.ui_subagents), style = MaterialTheme.typography.titleMedium)
                    state.selectedChat?.title?.let { Text(it, style = MaterialTheme.typography.bodySmall, maxLines = 1, overflow = TextOverflow.Ellipsis, color = MaterialTheme.colorScheme.onSurfaceVariant) }
                }
                if (supported) IconButton(onClick = controller::refreshSubagents, enabled = !state.subagentsBusy, modifier = Modifier.size(48.dp).testTag("subagents-refresh")) { ChatIcon(ChatGlyph.Retry, stringResource(R.string.ui_refresh_subagents)) }
                IconButton(onClick = controller::closeSubagents, modifier = Modifier.size(48.dp).testTag("subagents-close")) { ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_close_subagents)) }
            }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            if (state.subagentsBusy) LinearProgressIndicator(Modifier.fillMaxWidth().height(2.dp).testTag("subagents-loading"), color = MaterialTheme.colorScheme.onSurfaceVariant)
            LazyColumn(Modifier.fillMaxWidth().weight(1f).testTag("subagents-list").semantics { stateDescription = description }, contentPadding = PaddingValues(horizontal = 20.dp, vertical = 12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                if (!supported) item { Text(stringResource(R.string.ui_subagents_update_pc), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(vertical = 12.dp).testTag("subagents-unavailable")) }
                else {
                    state.subagentsError?.let { item { ErrorCard(it, controller::refreshSubagents, Modifier.padding(vertical = 8.dp).testTag("subagents-error")) } }
                    if (page != null && !state.subagentsCurrent) item { Text(stringResource(R.string.ui_saved_subagents), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(vertical = 8.dp)) }
                    items(page?.agents.orEmpty(), key = { it.id }) { agent ->
                        SubagentRow(agent, state.subagentsCurrent) { controller.openChild(agent.id) }
                    }
                    if (page != null && page.agents.isEmpty() && !state.subagentsBusy && state.subagentsCurrent && state.subagentsError == null) item {
                        Text(if (page.truncated) stringResource(R.string.ui_subagents_empty_view) else stringResource(R.string.ui_subagents_empty), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(vertical = 16.dp).testTag("subagents-empty"))
                    }
                    if (page?.truncated == true) item { Text(stringResource(R.string.ui_subagents_limited), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(vertical = 8.dp).testTag("subagents-truncated")) }
                    if (page?.nextCursor != null) item { TextButton(onClick = controller::moreSubagents, enabled = !state.subagentsBusy, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("subagents-more")) { Text(stringResource(R.string.ui_more_subagents)) } }
                }
            }
        }
    }
}

@Composable private fun SubagentRow(agent: SubagentSummary, current: Boolean, open: () -> Unit) {
    val status = when (agent.phase) { "running" -> stringResource(R.string.ui_working); "waiting" -> stringResource(R.string.ui_waiting); "idle" -> stringResource(R.string.ui_idle); else -> stringResource(R.string.ui_status_unavailable) }
    val description = listOfNotNull(agent.nickname?.takeIf { it.isNotBlank() && it != agent.title }, agent.role?.takeIf(String::isNotBlank)).distinct().joinToString(" · ")
    val stateLabel = listOf(protocolStateDescription(agent.phase), observedDescription(current, R.string.semantic_last_observed), stringResource(R.string.semantic_read_only)).joinToString("; ")
    Row(Modifier.fillMaxWidth().clickable(role = Role.Button, onClickLabel = stringResource(R.string.ui_open_named, agent.title), onClick = open).heightIn(min = 64.dp).padding(vertical = 12.dp).testTag("subagent-${agent.id}").semantics { stateDescription = stateLabel }, verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(agent.title, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium, maxLines = 2, overflow = TextOverflow.Ellipsis)
            if (description.isNotBlank()) Text(description, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 2, overflow = TextOverflow.Ellipsis)
            agent.agentPath?.takeIf { it.isNotBlank() && it != agent.title && it != description }?.let { Text(it, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis) }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                if (current && agent.phase == "running") CircularProgressIndicator(Modifier.size(12.dp), strokeWidth = 1.5.dp, color = MaterialTheme.colorScheme.onSurfaceVariant)
                Text(if (current) status else stringResource(R.string.ui_last_observed, status), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
        ChatIcon(ChatGlyph.ChevronDown, modifier = Modifier.size(16.dp).graphicsLayer { rotationZ = -90f }, tint = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable internal fun SubagentReadOnlyNotice() {
    Column(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp).testTag("subagent-read-only"), verticalArrangement = Arrangement.spacedBy(3.dp)) {
        Text(stringResource(R.string.ui_readonly_subagent), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(stringResource(R.string.ui_parent_chat_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}
