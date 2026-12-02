package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
internal fun ScreenState.visibleGoal() = activity?.takeIf { it.threadId == selectedId && it.goalKnown }?.goal
internal fun ScreenState.hasGoalTray() = visibleGoal() != null || goalPending

@Composable internal fun goalStatus(status: String) = stringResource(when (status) {
    "active" -> R.string.goal_active; "paused" -> R.string.goal_paused; "blocked" -> R.string.goal_blocked
    "complete" -> R.string.goal_complete; "budgetLimited" -> R.string.goal_budget; "usageLimited" -> R.string.goal_usage
    else -> R.string.goal_unknown
})

@Composable internal fun ChatGoal(state: GoalUiState, controller: GoalUiActions) {
    if (!state.hasGoalTray()) return
    val goal = state.visibleGoal() ?: ThreadGoal("", status = "unknown", tokensUsed = 0)
    val page = state.currentPage
    val current = page?.goal ?: goal




    val enabled = !state.goalBusy && !state.goalPending && !state.isSubagent
    val status = goalStatus(current.status)
    LaunchedEffect(state.selectedId, goal.objective, goal.status, state.activityCurrent) {
        if (state.activityCurrent) controller.refreshGoal()
    }
    Row(Modifier.fillMaxWidth().testTag("chat-goal").padding(start = 12.dp, end = 2.dp), verticalAlignment = Alignment.CenterVertically) {
        Row(Modifier.weight(1f).clickable { controller.openGoal() }.heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            ChatIcon(ChatGlyph.Goal, modifier = Modifier.size(20.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
            Text(if (state.goalPending) stringResource(R.string.goal_pending_short) else "$status: ${current.objective}", style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        val toggle = if (current.status == "active") "pause" else "resume"
        IconButton(onClick = { controller.mutateGoal(toggle) }, enabled = enabled && toggle in page?.actions.orEmpty(), modifier = Modifier.size(48.dp).testTag("goal-$toggle").semantics { stateDescription = status }) {
                ChatIcon(if (toggle == "pause") ChatGlyph.Pause else ChatGlyph.Play, stringResource(if (toggle == "pause") R.string.goal_pause_action else R.string.goal_resume_action))
        }
        IconButton(onClick = controller::openGoal, modifier = Modifier.size(48.dp).testTag("goal-details")) { ChatIcon(ChatGlyph.More, stringResource(R.string.chat_goal)) }
    }
    if (!state.goalVisible && state.goalEditor == null) state.goalError?.let { Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(horizontal = 12.dp, vertical = 4.dp).testTag("goal-row-error")) }
}
