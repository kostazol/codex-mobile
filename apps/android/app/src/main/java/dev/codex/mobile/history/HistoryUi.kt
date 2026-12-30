package dev.codex.mobile

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember

/** A disclosure needs load state, not the other events in its cached body. */
internal data class HistoryGroupUiState(val hasPage: Boolean, val hasOlder: Boolean,
    val busy: Boolean, val olderBusy: Boolean, val failedOlder: Boolean, val error: String?)

private fun TimelineWindow?.groupUi() = HistoryGroupUiState(this?.page != null, this?.page?.olderCursor != null,
    this?.busy == true, this?.olderBusy == true, this?.failedOlder == true, this?.error)

internal data class HistoryRowUiState(val selectedId: String?, val theme: String, val turnCurrent: Boolean?,
    val eventCurrent: Boolean, val group: HistoryGroupUiState, val control: HistoryGroupUiState,
    val activity: ActivityUiState, val message: HistoryMessageUiState?, val messages: List<HistoryMessageUiState>,
    val runningSubagentEvents: Set<String>, val historyModelNames: Map<String, String> = emptyMap())

/** Dynamic controls are separate from the source projection. A viewport-only state update
 * cannot invalidate them; source, authority, questions, media and editor transitions can. */
internal class HistoryRowPresentation(private val state: ScreenState, private val source: HistorySourceIndex) {
    fun row(row: ConversationRow): HistoryRowUiState = state.historyRowUi(row, source)
}

@Composable internal fun rememberHistoryRowPresentation(state: ScreenState, source: HistorySourceIndex): HistoryRowPresentation =
    remember(source, state.historyThreadOwner(), state.activityUi(), state.activity, state.activityCurrent,
        state.composer?.models, state.questionAnswerReceipts, state.questions, state.questionsCurrent,
        state.answering, state.pendingAnswer, state.answerUncertain, state.recordedDictation,
        state.session?.capabilities?.messageBranching, state.isSubagent, state.branch?.busy,
        state.sending, state.pendingSend, state.pendingStop, state.commandUncertain, state.continuingInterruptedTurn,
        state.pendingQueueMutation, state.queueMutating, state.queueMutationUncertain, state.messageEdit) {
        HistoryRowPresentation(state, source)
    }

internal fun ScreenState.historyRowUi(row: ConversationRow, source: HistorySourceIndex = HistorySourceIndex(this)): HistoryRowUiState {
    val window = timelines[row.turn.id]
    val events = row.subagentEvents.ifEmpty { listOfNotNull(row.event) }
    val eventCurrent = events.isNotEmpty() && events.all { event ->
        source.isCurrent(row.turn.id, event.id)
    }
    val runningSubagentEvents = if (eventCurrent && row.turn.status == "inProgress") {
        val live = activity?.takeIf { activityCurrent && it.threadId == selectedId && it.turnId == row.turn.id }
        events.mapNotNull { event ->
            val participant = event.participant ?: return@mapNotNull null
            if (participant.event != "started" && participant.event != "updated") return@mapNotNull null
            val latestEvent = source.latestParticipant(row.turn.id, participant.agent.id)
            if (latestEvent != null && latestEvent.id != event.id) return@mapNotNull null
            val observed = live?.participants?.firstOrNull { it.agent.id == participant.agent.id }
            val running = if (observed != null) {
                observed.eventId == participant.eventId && observed.agent.phase == "running"
            } else {
                latestEvent != null && participant.agent.phase == "running"
            }
            event.id.takeIf { running }
        }.toSet()
    } else emptySet()
    val modelNames = row.settingsChanges.firstOrNull { it.setting == HistorySetting.Model }?.let { change ->
        composer?.models?.filter { it.label.isNotBlank() && (it.id == change.from || it.id == change.to) }
            ?.associate { it.id to it.label }
    }.orEmpty()
    val fallback = row.settingsChanges.isEmpty() && row.remoteControl == null && row.previousCount <= 0 && row.remoteGroup?.kind != "work" &&
        row.work.isEmpty() && row.remoteGroup?.kind != "actions" && row.event == null
    return HistoryRowUiState(selectedId, theme, window?.current, eventCurrent,
        row.remoteGroup?.let { historyGroups[it.id] }.groupUi(), row.remoteControl?.let { historyGroups[it.id] }.groupUi(),
        activityUi(), row.event?.message?.let { historyMessageUi(row.turn.id, it, source) },
        if (fallback) row.turn.messages.map { historyMessageUi(row.turn.id, it, source) } else emptyList(), runningSubagentEvents, modelNames)
}

internal data class HistoryTimelineRetry(val turnId: String, val error: String)
internal data class HistoryPagingUiState(val canLoadEarlier: Boolean, val busy: Boolean, val error: String?,
    val beginning: Boolean, val newerTurnId: String?, val timelineRetry: HistoryTimelineRetry?)

internal fun ScreenState.historyPagingUi(reading: HistorySlice = historySlice(this)): HistoryPagingUiState {
    val target = reading.earlier
    val readableTurns = reading.turns.map { it.id }.toSet()
    val retry = timelines.entries.firstOrNull { it.key != target?.turnId && it.key in readableTurns && it.value.error != null }
        ?.let { HistoryTimelineRetry(it.key, it.value.error!!) }
    return HistoryPagingUiState(target != null, earlierHistoryBusy(this, target), earlierHistoryError(this, target),
        history?.turns?.isNotEmpty() == true,
        reading.turns.lastOrNull { timelines[it.id]?.newerAvailable == true }?.id, retry)
}

internal data class ConversationProblemsUiState(val selectedId: String?, val serverSelectionGeneration: Int,
    val readRecoveryPending: Boolean, val messages: List<String>, val requiresPcServerChanges: Boolean,
    val backgroundRetryOnly: Boolean, val earlierOnly: Boolean = false,
    val failedArea: ConversationReadArea? = null, val activityConfirmedAt: Long? = null)
internal fun ScreenState.conversationProblemsUi(expandedWork: Set<String> = historyPosition.expandedWork.toSet(),
    projection: HistoryProjection? = null): ConversationProblemsUiState {
    val compatibility = currentDesktopCompatibilityIssues()
    val failures = conversationReadFailures(this, expandedWork, projection)
    val messages = conversationProblemMessages(failures) + compatibility.map { it.message }
    val backgroundRetryOnly = selectedId != null && history?.threadId == selectedId && compatibility.isEmpty() &&
        failures.isNotEmpty() && failures.all { it.backgroundRetry }
    return ConversationProblemsUiState(selectedId, serverSelectionGeneration, readRecoveryPending,
        messages.map { it.trim().replace(Regex("\\s+"), " ") }.distinct(), compatibility.isNotEmpty(), backgroundRetryOnly,
        earlierOnly = onlyEarlierReadsFailed(failures),
        failedArea = failures.map { it.area }.distinct().singleOrNull(),
        activityConfirmedAt = selectedActivitySync()?.confirmedAt?.takeIf {
            !activityCurrent && (activityError != null || historyError != null) && it in 1..253402300799999L
        })
}

@Composable internal fun rememberConversationProblemsUi(state: ScreenState, projection: HistoryProjection): ConversationProblemsUiState =
    remember(projection, state.selectedId, state.serverSelectionGeneration, state.readRecoveryPending, state.backgroundReadErrors,
        state.historyError, state.listError, state.activityError, state.composerError, state.composerErrorIsLoad,
        state.pendingSend, state.pendingStop, state.commandUncertain, state.questionsError, state.queueError, state.olderError,
        state.messageMedia, state.mediaPreview, state.activityDetailTarget, state.activityDetailError, state.freshness,
        state.currentDesktopCompatibilityIssues(), state.activityCurrent, state.selectedActivitySync()?.confirmedAt) {
        state.conversationProblemsUi(expandedWork = emptySet(), projection = projection)
    }

internal interface HistoryTimelineUiActions {
    val activity: ActivityUiActions
    val messages: HistoryMessageUiActions
    fun loadHistoryGroup(turnId: String, group: HistoryGroup, older: Boolean = false, retry: Boolean = false)
    fun openTimelineChild(turnId: String, eventId: String)
}

internal class ControllerHistoryTimelineUiActions(private val controller: MobileController) : HistoryTimelineUiActions {
    override val activity get() = controller.activityUiActions
    override val messages get() = controller.historyMessageUiActions
    override fun loadHistoryGroup(turnId: String, group: HistoryGroup, older: Boolean, retry: Boolean) { controller.loadHistoryGroup(turnId, group, older, retry) }
    override fun openTimelineChild(turnId: String, eventId: String) { controller.openTimelineChild(turnId, eventId) }
}

internal interface HistoryPagingUiActions {
    fun loadEarlierHistory()
    fun reloadTimeline(turnId: String)
    fun refreshTimeline(turnId: String)
}

internal class ControllerHistoryPagingUiActions(private val controller: MobileController) : HistoryPagingUiActions {
    override fun loadEarlierHistory() { controller.loadEarlierHistory() }
    override fun reloadTimeline(turnId: String) { controller.reloadTimeline(turnId) }
    override fun refreshTimeline(turnId: String) { controller.refreshTimeline(turnId) }
}
