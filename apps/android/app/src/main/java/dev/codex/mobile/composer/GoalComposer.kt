package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp

private val GoalComposerDraft.objectiveTooLong get() = text.toByteArray().size > 16_000

internal val ScreenState.goalComposerCanSubmit: Boolean get() {
    val draft = goalEditor ?: return false
    val page = goalPage?.takeIf { it.threadId == selectedId } ?: return false
    val available = if (draft.action == "create" && page.goal == null) page.canCreate else "edit" in page.actions
    return queueEdit == null && !isSubagent && !goalBusy && !goalPending && recordedDictation == null && available &&
        draft.expectedRevision == page.revision && draft.text.isNotBlank() && !draft.objectiveTooLong && draft.text.trim() != page.goal?.objective
}

@Composable internal fun GoalModeControl(state: GoalUiState, controller: GoalUiActions) {
    val label = stringResource(R.string.goal_exit_mode)
    TextButton(onClick = controller::cancelGoalComposer,
        contentPadding = PaddingValues(horizontal = 4.dp), modifier = Modifier.heightIn(min = 48.dp).testTag("composer-goal-mode").semantics { contentDescription = label }) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(3.dp)) {
            ChatIcon(ChatGlyph.Goal, modifier = Modifier.size(17.dp))
            Text(stringResource(R.string.chat_goal), style = MaterialTheme.typography.labelMedium, maxLines = 1)
            ChatIcon(ChatGlyph.Close, modifier = Modifier.size(12.dp))
        }
    }
}

@Composable internal fun GoalComposerFeedback(state: GoalUiState, controller: GoalUiActions) {
    val draft = state.goalEditor ?: return
    val page = state.currentPage
    Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        if (state.recordedDictation != null) Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) { ChatIcon(ChatGlyph.Goal, modifier = Modifier.size(17.dp)); Text(stringResource(R.string.chat_goal), style = MaterialTheme.typography.labelMedium) }
        if (draft.action == "edit") {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(R.string.goal_edit_action), style = MaterialTheme.typography.labelMedium,
                    modifier = Modifier.weight(1f).testTag("goal-edit-context"))
                TextButton(onClick = controller::cancelGoalComposer,
                    modifier = Modifier.heightIn(min = 48.dp).testTag("goal-edit-cancel")) {
                    Text(stringResource(R.string.ui_cancel))
                }
            }
        }
        if (draft.objectiveTooLong) Text(stringResource(R.string.goal_shorten_objective), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
        val unavailable = state.unavailableMessage()
        if (unavailable != null) Text(unavailable, style = MaterialTheme.typography.bodySmall)
        if (page != null && page.goal == null && !page.canCreate && unavailable == null) Text(stringResource(R.string.goal_create_unavailable), style = MaterialTheme.typography.bodySmall)
        if (page != null && draft.expectedRevision != null && draft.expectedRevision != page.revision) {
            Text(stringResource(R.string.goal_changed), style = MaterialTheme.typography.bodySmall)
            TextButton(onClick = controller::reviewGoalComposer, enabled = !state.isSubagent && !state.goalBusy && !state.goalPending &&
                if (draft.action == "edit") "edit" in page.actions else page.canCreate || "edit" in page.actions,
                modifier = Modifier.testTag("goal-rebase-draft")) { Text(stringResource(R.string.goal_rebase)) }
        }
        state.errorMessage()?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error, modifier = Modifier.testTag("goal-error")) }
        if (state.goalPending) {
            Text(stringResource(R.string.goal_pending_review), style = MaterialTheme.typography.bodySmall)
            TextButton(onClick = controller::retryGoal, enabled = !state.goalBusy) { Text(stringResource(R.string.goal_retry)) }
            TextButton(onClick = controller::reviewedGoal, enabled = !state.goalBusy && page != null, modifier = Modifier.testTag("goal-reviewed")) { Text(stringResource(R.string.goal_reviewed)) }
        } else if (state.goalError != null) TextButton(onClick = controller::refreshGoal, enabled = !state.goalBusy, modifier = Modifier.testTag("goal-load-retry")) { Text(stringResource(R.string.goal_load_retry)) }
    }
    if (state.goalReplacementVisible) AlertDialog(onDismissRequest = controller::dismissGoalReplacement,
        title = { Text(stringResource(R.string.goal_replace_title)) }, text = { Text(stringResource(R.string.goal_replace_description)) },
        confirmButton = { TextButton(onClick = { controller.submitGoalComposer(replaceConfirmed = true) }, enabled = state.goalComposerCanSubmit, modifier = Modifier.testTag("goal-replace-confirm")) { Text(stringResource(R.string.goal_replace_title)) } },
        dismissButton = { TextButton(onClick = controller::dismissGoalReplacement) { Text(stringResource(R.string.goal_close)) } })
}
