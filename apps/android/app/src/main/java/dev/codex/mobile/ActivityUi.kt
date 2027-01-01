package dev.codex.mobile

internal data class ActivityUiState(
    val selectedId: String?, val activityDetailTarget: ActivityDetailTarget?, val activityDetail: ActivityDetail?,
    val activityDetailBusy: Boolean, val activityDetailError: String?, val activityDetailCurrent: Boolean,
    val detailsSupported: Boolean, val media: MessageMediaUiState
)

internal fun ScreenState.activityUi() = ActivityUiState(selectedId, activityDetailTarget, activityDetail,
    activityDetailBusy, activityDetailError, activityDetailCurrent, session?.capabilities?.activityDetails == true, messageMediaUi())

data class TurnRetryState(val threadId: String, val turnId: String, val busy: Boolean, val locked: Boolean = false,
    val uncertain: Boolean = false, val failed: Boolean = false, val continuingInterrupted: Boolean = false)

internal data class InterruptedContinuationUiState(val owner: HistoryThreadOwner, val turnId: String,
    val enabled: Boolean, val attempt: TurnRetryState?, val afterUsageLimit: Boolean = false)

internal val ScreenState.continuingInterruptedTurn: Boolean
    get() = turnRetry?.let { it.threadId == selectedId && it.continuingInterrupted && it.busy } == true

internal fun ScreenState.interruptedContinuationUi(): InterruptedContinuationUiState? {
    val page = activity?.takeIf { activityCurrent && it.threadId == selectedId && it.canContinue }
        ?: return null
    val turnId = page.turnId?.takeIf { it.isNotBlank() } ?: return null
    val capabilities = session?.capabilities ?: return null
    if (!capabilities.commands || isSubagent) return null
    val afterUsageLimit = page.failure?.kind == "usage_limit"
    if (afterUsageLimit && (!capabilities.usageLimitAutoSettings || page.failure?.turnId != turnId)) return null
    // The Bridge can confirm continuation for an unloaded chat whose phase is unknown.
    if (page.phase != "idle" && page.phase != "unknown") return null
    val attempt = turnRetry?.takeIf { it.threadId == page.threadId && it.turnId == turnId && it.continuingInterrupted }
    val enabled = attempt?.let { it.busy || it.locked } != true && !continuingInterruptedTurn &&
        !sending && !settingsBusy && !pendingSend && !pendingStop && !commandUncertain &&
        !queueMutating && !pendingQueueMutation && !queueMutationUncertain &&
        queueEdit == null && goalEditor == null && recordedDictation == null && messageEdit?.saving != true
    return InterruptedContinuationUiState(historyThreadOwner(), turnId, enabled, attempt, afterUsageLimit)
}

internal data class ActivityProgressUiState(val phase: String?, val activityCurrent: Boolean,
    val currentItem: ActivityItem?, val progress: ActivityProgress?, val activityError: String?, val failure: TurnFailure? = null,
    val retry: TurnRetryState? = null, val timing: ActivityTiming? = null, val lastKnownPhase: String? = null,
    val usageLimitContinuation: UsageLimitContinuationObservation? = null, val usageStatusAvailable: Boolean = false)

internal fun ScreenState.activityProgressUi(): ActivityProgressUiState {
    val activity = this.activity?.takeIf { it.threadId == selectedId }
    val currentChat = if (catalogCurrent) catalog?.let { (it.priority + it.recent).find { chat -> chat.id == selectedId } } else null
    val currentProjectChat = if (projectChatsCurrent) projectChats?.let { (it.priority + it.recent).find { chat -> chat.id == selectedId } } else null
    // A cached phase is display evidence only. Keep the current catalog or
    // project authoritative when the direct status read is unavailable.
    val phase = if (activityCurrent) activity?.phase else (currentChat ?: currentProjectChat)?.phase
    val lastKnownPhase = activity?.phase?.takeIf {
        !activityCurrent && (activityError != null || historyError != null) && (it == "running" || it == "waiting")
    }
    return ActivityProgressUiState(phase, activityCurrent,
        if (activityCurrent) activity?.items?.lastOrNull { it.status == "running" } else null,
        activity?.progress?.takeIf { it.text.isNotBlank() }, activityError,
        activity?.failure?.takeUnless { phase == "running" }?.let { it.copy(canRetry = it.canRetry && activityCurrent && !isSubagent) },
        turnRetry?.takeIf { it.threadId == selectedId && it.turnId == activity?.failure?.turnId && !it.continuingInterrupted },
        activeTiming(), lastKnownPhase, usageLimitContinuationUi(), !isSubagent && session?.capabilities?.sessionStatus == true)
}

internal interface ActivityUiActions {
    val media: MessageMediaUiActions
    fun openActivityDetail(turnId: String, itemId: String)
    fun closeActivityDetail()
    fun retryActivityDetail()
}

internal class ControllerActivityUiActions(private val controller: MobileController) : ActivityUiActions {
    override val media get() = controller.messageMediaUiActions
    override fun openActivityDetail(turnId: String, itemId: String) { controller.openActivityDetail(turnId, itemId) }
    override fun closeActivityDetail() { controller.closeActivityDetail() }
    override fun retryActivityDetail() { controller.retryActivityDetail() }
}
