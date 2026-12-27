package dev.codex.mobile

internal data class EarlierHistory(val turnId: String? = null, val cursor: String? = null, val refreshLatest: Boolean = false)
internal data class HistorySlice(val turns: List<Turn>, val earlier: EarlierHistory?)

internal fun ScreenState.groupedHistoryPage(turn: Turn): TimelinePage? =
    timelines[turn.id]?.page?.takeIf { it.grouped } ?: turn.outline?.takeIf { it.grouped }

/** Current HTTP history always supplies grouped outlines. Only retained history can lack them. */
internal fun ScreenState.displaysSavedUngroupedHistory(): Boolean =
    retainedHistory && history?.takeIf { it.threadId == selectedId }?.turns?.any { groupedHistoryPage(it) == null } == true

internal fun ScreenState.savedHistoryActivity(): ActivityPage? =
    activity?.takeIf { it.threadId == selectedId && !activityCurrent }

/** A readable source interval never crosses missing pages in either direction. */
internal fun historySlice(state: ScreenState): HistorySlice {
    val turns = state.history?.turns.orEmpty().toMutableList()
    val live = state.activity?.takeIf { it.threadId == state.selectedId }?.turnId
    val unlistedLive = live != null && turns.none { it.id == live } && state.timelines[live]?.page != null
    if (state.displaysSavedUngroupedHistory()) {
        if (live != null && unlistedLive && state.timelines[live]?.page?.grouped == true)
            turns.add(Turn(live, "inProgress", messages = emptyList()))
        val earlier = state.history?.nextCursor?.let { EarlierHistory(refreshLatest = true) }
        return HistorySlice(turns, earlier)
    }
    if (unlistedLive && state.historyPosition.followLatest) {
        val page = state.timelines.getValue(live!!).page!!
        return HistorySlice(listOf(Turn(live, "inProgress", messages = emptyList())), page.olderCursor?.let { EarlierHistory(live, it) } ?: EarlierHistory(refreshLatest = true))
    }
    val anchor = state.historyPosition.anchorKey
    val anchored = if (state.historyPosition.followLatest || anchor == null) -1 else turns.indexOfLast { turn ->
        anchor == "summary:${turn.id}" || anchor.startsWith("event:${turn.id}:") || anchor.startsWith("previous:${turn.id}:") ||
            anchor.startsWith("work:${turn.id}:") || anchor == "turn-settings:${turn.id}" || anchor.startsWith("speed-change:${turn.id}:")
    }
    var end = if (anchored >= 0) anchored else turns.lastIndex
    if (anchored >= 0) while (end < turns.lastIndex) {
        val next = state.timelines[turns[end + 1].id]?.page ?: break
        if (next.olderCursor != null) break
        end++
    }
    val readable = turns.take(end + 1)
    for (index in readable.indices.reversed()) {
        val turn = readable[index]
        val page = state.timelines[turn.id]?.page
        if (page == null) return HistorySlice(readable.drop(if (index == readable.lastIndex) index else index + 1), EarlierHistory(turn.id))
        if (page.olderCursor != null) return HistorySlice(readable.drop(index), EarlierHistory(turn.id, page.olderCursor))
    }
    return HistorySlice(readable, state.history?.nextCursor?.let { EarlierHistory(cursor = it) })
}

internal fun earlierHistoryBusy(state: ScreenState, target: EarlierHistory?): Boolean =
    if (target?.turnId != null) state.timelines[target.turnId]?.let { it.busy || it.olderBusy } == true
    else state.olderBusy || target?.refreshLatest == true && state.historyBusy

internal fun earlierHistoryError(state: ScreenState, target: EarlierHistory?): String? =
    if (target?.turnId != null) state.timelines[target.turnId]?.error else if (target?.refreshLatest == true) state.historyError else state.olderError
