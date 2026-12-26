package dev.codex.mobile

import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource

internal data class GoalUiState(
    val selectedId: String?, val isSubagent: Boolean, val activityCurrent: Boolean,
    val goalPage: GoalPage?, val goalBusy: Boolean, val goalError: String?, val goalErrorCode: String?,
    val goalPending: Boolean, val goalVisible: Boolean, val goalEditor: GoalComposerDraft?,
    val goalReplacementVisible: Boolean, val recordedDictation: RecordedDictationState?,
    val goalComposerCanSubmit: Boolean, val observedGoal: ThreadGoal?, val queueOnly: Boolean = false,
)

internal fun ScreenState.goalUi() = GoalUiState(selectedId, isSubagent, activityCurrent,
    goalPage, goalBusy, goalError, goalErrorCode, goalPending, goalVisible, goalEditor, goalReplacementVisible,
    recordedDictation, goalComposerCanSubmit, activity?.takeIf { it.threadId == selectedId && it.goalKnown }?.goal,
    composer?.queueOnly == true)
internal val GoalUiState.currentPage get() = goalPage?.takeIf { it.threadId == selectedId }
internal fun GoalUiState.visibleGoal(): ThreadGoal? {
    val page = currentPage
    return if (page != null) page.goal else observedGoal
}
internal fun GoalUiState.hasGoalTray() = visibleGoal() != null || goalPending
internal val GoalUiState.canBeginGoalComposer
    get() = currentPage?.let { if (it.goal == null) it.canCreate else "edit" in it.actions } ?: !queueOnly
@Composable internal fun goalCapabilityMessage(code: String?): String? = when (code) {
    "goal_tools_disabled" -> stringResource(R.string.goal_tools_disabled)
    "goal_tools_unverified" -> stringResource(R.string.goal_tools_unverified)
    else -> null
}

@Composable internal fun GoalUiState.unavailableMessage(): String? {
    val page = currentPage
    val unavailable = page?.let { it.unavailableReason != null } ?: queueOnly
    return goalCapabilityMessage(page?.unavailableCode)
        ?: if (unavailable) stringResource(R.string.goal_connection_unavailable) else null
}

@Composable internal fun GoalUiState.errorMessage(): String? = goalCapabilityMessage(goalErrorCode) ?: goalError?.let { userErrorText(it) }

internal interface GoalUiActions {
    fun openGoal()
    fun closeGoal()
    fun refreshGoal()
    fun beginGoalComposer(edit: Boolean = false)
    fun cancelGoalComposer()
    fun reviewGoalComposer()
    fun dismissGoalReplacement()
    fun submitGoalComposer(replaceConfirmed: Boolean = false)
    fun mutateGoal(action: String, objective: String? = null, expectedRevision: String? = null)
    fun retryGoal()
    fun reviewedGoal()
}

internal class ControllerGoalUiActions(private val controller: MobileController) : GoalUiActions {
    override fun openGoal() { controller.openGoal() }
    override fun closeGoal() { controller.closeGoal() }
    override fun refreshGoal() { controller.refreshGoal() }
    override fun beginGoalComposer(edit: Boolean) { controller.beginGoalComposer(edit) }
    override fun cancelGoalComposer() { controller.cancelGoalComposer() }
    override fun reviewGoalComposer() { controller.reviewGoalComposer() }
    override fun dismissGoalReplacement() { controller.dismissGoalReplacement() }
    override fun submitGoalComposer(replaceConfirmed: Boolean) { controller.submitGoalComposer(replaceConfirmed) }
    override fun mutateGoal(action: String, objective: String?, expectedRevision: String?) { controller.mutateGoal(action, objective, expectedRevision) }
    override fun retryGoal() { controller.retryGoal() }
    override fun reviewedGoal() { controller.reviewedGoal() }
}
