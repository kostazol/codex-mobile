package dev.codex.mobile

internal data class GoalUiState(
    val selectedId: String?, val isSubagent: Boolean, val activityCurrent: Boolean,
    val goalPage: GoalPage?, val goalBusy: Boolean, val goalError: String?,
    val goalPending: Boolean, val goalVisible: Boolean, val goalEditor: GoalComposerDraft?,
    val goalReplacementVisible: Boolean, val recordedDictation: RecordedDictationState?,
    val goalComposerCanSubmit: Boolean, val observedGoal: ThreadGoal?, val queueOnly: Boolean = false,
)

internal fun ScreenState.goalUi() = GoalUiState(selectedId, isSubagent, activityCurrent,
    goalPage, goalBusy, goalError, goalPending, goalVisible, goalEditor, goalReplacementVisible,
    recordedDictation, goalComposerCanSubmit, visibleGoal(), composer?.queueOnly == true)
internal fun GoalUiState.visibleGoal() = observedGoal
internal fun GoalUiState.hasGoalTray() = observedGoal != null || goalPending
internal val GoalUiState.currentPage get() = goalPage?.takeIf { it.threadId == selectedId }
internal val GoalUiState.canBeginGoalComposer
    get() = currentPage?.let { if (it.goal == null) it.canCreate else "edit" in it.actions } ?: !queueOnly
internal val GoalUiState.controlsUnavailable
    get() = currentPage?.let { it.unavailableReason != null } ?: queueOnly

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
