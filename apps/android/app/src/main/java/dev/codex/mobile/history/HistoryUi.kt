package dev.codex.mobile

/** A disclosure needs load state, not the other events in its cached body. */
internal data class HistoryGroupUiState(val hasPage: Boolean, val hasOlder: Boolean,
    val busy: Boolean, val olderBusy: Boolean, val failedOlder: Boolean, val error: String?)

private fun TimelineWindow?.groupUi() = HistoryGroupUiState(this?.page != null, this?.page?.olderCursor != null,
    this?.busy == true, this?.olderBusy == true, this?.failedOlder == true, this?.error)

internal data class HistoryRowUiState(val selectedId: String?, val theme: String, val turnCurrent: Boolean?,
    val eventCurrent: Boolean, val group: HistoryGroupUiState, val control: HistoryGroupUiState,
    val activity: ActivityUiState, val message: HistoryMessageUiState?, val messages: List<HistoryMessageUiState>,
    val runningSubagentEvents: Set<String>, val historyModelNames: Map<String, String> = emptyMap())

internal fun ScreenState.historyRowUi(row: ConversationRow): HistoryRowUiState {
    val window = timelines[row.turn.id]
    val events = row.subagentEvents.ifEmpty { listOfNotNull(row.event) }
    val eventCurrent = events.isNotEmpty() && events.all { event ->
        (listOfNotNull(window) + historyGroups.values).any { it.current && it.latest?.events?.any { next -> next.id == event.id } == true }
    }
    val runningSubagentEvents = if (eventCurrent && row.turn.status == "inProgress") {
        val live = activity?.takeIf { activityCurrent && it.threadId == selectedId && it.turnId == row.turn.id }
        val latest = window?.takeIf { it.current }?.latest?.events.orEmpty()
        events.mapNotNull { event ->
            val participant = event.participant ?: return@mapNotNull null
            if (participant.event != "started" && participant.event != "updated") return@mapNotNull null
            val latestEvent = latest.lastOrNull { it.participant?.agent?.id == participant.agent.id }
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
        activityUi(), row.event?.message?.let { historyMessageUi(row.turn.id, it) },
        if (fallback) row.turn.messages.map { historyMessageUi(row.turn.id, it) } else emptyList(), runningSubagentEvents, modelNames)
}

internal data class HistoryTimelineRetry(val turnId: String, val error: String)
internal data class HistoryPagingUiState(val canLoadEarlier: Boolean, val busy: Boolean, val error: String?,
    val beginning: Boolean, val newerTurnId: String?, val timelineRetry: HistoryTimelineRetry?)

internal fun ScreenState.historyPagingUi(): HistoryPagingUiState {
    val reading = historySlice(this)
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
internal fun ScreenState.conversationProblemsUi(expandedWork: Set<String> = historyPosition.expandedWork.toSet()): ConversationProblemsUiState {
    val compatibility = currentDesktopCompatibilityIssues()
    val failures = conversationReadFailures(this, expandedWork)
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
