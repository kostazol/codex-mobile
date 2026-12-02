package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp

/** Details only. Editing returns to the one mounted chat editor. */
@Composable internal fun ChatGoalDialog(state: GoalUiState, controller: GoalUiActions) {
    if (!state.goalVisible || state.selectedId == null) return
    val page = state.currentPage
    val goal = if (page != null) page.goal else state.visibleGoal()
    var removeRevision by rememberSaveable(state.selectedId) { mutableStateOf<String?>(null) }
    val enabled = !state.goalBusy && !state.goalPending && !state.isSubagent
    AlertDialog(onDismissRequest = controller::closeGoal, modifier = Modifier.testTag("goal-dialog"),
        title = { Text(stringResource(R.string.chat_goal)) },
        text = { Column(Modifier.heightIn(max = 380.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            goal?.let {
                ChatMarkdown(it.objective)
                Text(goalStatus(it.status), color = MaterialTheme.colorScheme.onSurfaceVariant)
                Text(stringResource(R.string.goal_tokens, it.tokensUsed.toString(), it.tokenBudget?.toString() ?: "—"))
            }
            if (state.goalBusy) LinearProgressIndicator(Modifier.fillMaxWidth())
            if (page != null && page.goal == null) Text(stringResource(R.string.goal_empty))
            if (state.controlsUnavailable) Text(stringResource(R.string.goal_connection_unavailable), style = MaterialTheme.typography.bodySmall)
            page?.editUnavailableReason?.let { Text(it, style = MaterialTheme.typography.bodySmall) }
            state.goalError?.let { Text(it, color = MaterialTheme.colorScheme.error, modifier = Modifier.testTag("goal-error")) }
            if (state.goalPending) {
                Text(stringResource(R.string.goal_pending_review), style = MaterialTheme.typography.bodySmall)
                TextButton(onClick = controller::retryGoal, enabled = !state.goalBusy) { Text(stringResource(R.string.goal_retry)) }
                TextButton(onClick = controller::reviewedGoal, enabled = !state.goalBusy && page != null, modifier = Modifier.testTag("goal-reviewed")) { Text(stringResource(R.string.goal_reviewed)) }
            } else if (state.goalError != null) TextButton(onClick = controller::refreshGoal, enabled = !state.goalBusy, modifier = Modifier.testTag("goal-load-retry")) { Text(stringResource(R.string.goal_load_retry)) }
            if (goal != null) {
                TextButton(onClick = { controller.beginGoalComposer(edit = true) }, enabled = enabled && "edit" in page?.actions.orEmpty(), modifier = Modifier.heightIn(min = 48.dp).testTag("goal-edit")) { Text(stringResource(R.string.goal_edit_action)) }
                TextButton(onClick = { removeRevision = page!!.revision }, enabled = enabled && "remove" in page?.actions.orEmpty(), modifier = Modifier.heightIn(min = 48.dp).testTag("goal-remove")) { Text(stringResource(R.string.goal_remove_action)) }
            }
        } }, confirmButton = { TextButton(onClick = controller::closeGoal, modifier = Modifier.testTag("goal-close")) { Text(stringResource(R.string.goal_close)) } })
    removeRevision?.let { expected -> AlertDialog(onDismissRequest = { removeRevision = null },
        title = { Text(stringResource(R.string.goal_remove_action)) }, text = { Text(goal?.objective.orEmpty().take(500)) },
        confirmButton = { TextButton(onClick = { controller.mutateGoal("remove", expectedRevision = expected); removeRevision = null }, enabled = enabled && page != null && page.revision == expected && "remove" in page.actions, modifier = Modifier.testTag("goal-remove-confirm")) { Text(stringResource(R.string.goal_remove_action)) } },
        dismissButton = { TextButton(onClick = { removeRevision = null }) { Text(stringResource(R.string.goal_close)) } }) }
}
