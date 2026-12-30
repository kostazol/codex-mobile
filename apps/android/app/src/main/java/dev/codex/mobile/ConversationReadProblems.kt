package dev.codex.mobile

enum class ConversationReadArea { History, Catalog, Activity, Composer, Questions, Queue, Older, Timeline, Group, Media, Detail }
internal data class ConversationReadFailure(val area: ConversationReadArea, val message: String,
    val turnId: String? = null, val group: HistoryGroup? = null, val media: MessageMediaTarget? = null,
    val backgroundRetry: Boolean = false)

internal fun ScreenState.backgroundReadErrorsWith(area: ConversationReadArea, message: String?): Map<ConversationReadArea, String> =
    if (message == null) backgroundReadErrors - area else backgroundReadErrors + (area to message)

/** Current failed observations only. Never turn this plan into a write retry. */
internal fun conversationReadFailures(state: ScreenState, expandedWork: Set<String> = state.historyPosition.expandedWork.toSet()): List<ConversationReadFailure> = buildList {
    if (state.selectedId == null) return@buildList
    fun error(area: ConversationReadArea, message: String?) {
        if (!message.isNullOrBlank()) add(ConversationReadFailure(area, message, backgroundRetry = state.backgroundReadErrors[area] == message))
    }
    error(ConversationReadArea.History, state.historyError)
    error(ConversationReadArea.Catalog, state.listError)
    error(ConversationReadArea.Activity, state.activityError)
    error(ConversationReadArea.Composer, state.composerError.takeIf { state.composerErrorIsLoad && !state.pendingSend && !state.pendingStop && !state.commandUncertain })
    error(ConversationReadArea.Questions, state.questionsError)
    error(ConversationReadArea.Queue, state.queueError)
    error(ConversationReadArea.Older, state.olderError.takeIf { state.history?.nextCursor != null })
    val rows = conversationRows(state, expandedWork)
    val readable = historySlice(state).turns.map { it.id }.toSet()
    state.timelines.filterKeys { it in readable }.forEach { (turnId, window) ->
        window.error?.let { add(ConversationReadFailure(ConversationReadArea.Timeline, it, turnId, backgroundRetry = window.backgroundRetry)) }
    }
    rows.filter { it.expanded && it.remoteGroup != null }.forEach { row ->
        val group = row.remoteGroup!!
        state.historyGroups[group.id]?.error?.let { add(ConversationReadFailure(ConversationReadArea.Group, it, row.turn.id, group)) }
    }
    val messages = rows.flatMap { row -> listOfNotNull(row.event?.message?.id) + if (row.event == null && row.remoteGroup == null && row.remoteControl == null) row.turn.messages.map { it.id } else emptyList() }.toSet()
    state.messageMedia.forEach { (target, media) ->
        if (target.threadId == state.selectedId && (target.messageId in messages || target == state.mediaPreview)) media.error?.let { add(ConversationReadFailure(ConversationReadArea.Media, it, media = target)) }
    }
    if (state.activityDetailTarget?.threadId == state.selectedId) error(ConversationReadArea.Detail, state.activityDetailError)
    if (isEmpty() && state.freshness.startsWith("Offline")) error(ConversationReadArea.History, state.freshness)
}

internal fun ScreenState.onlyEarlierReadsFailed(failures: List<ConversationReadFailure>): Boolean =
    failures.isNotEmpty() && failures.all {
        it.area == ConversationReadArea.Older ||
            (it.area == ConversationReadArea.Timeline && it.turnId != null && timelines[it.turnId]?.failedOlder == true)
    } && currentDesktopCompatibilityIssues().isEmpty()

internal fun conversationProblemMessages(failures: List<ConversationReadFailure>): List<String> =
    failures.map { it.message.trim().replace(Regex("\\s+"), " ") }.distinct()
