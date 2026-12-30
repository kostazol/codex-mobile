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

private fun ScreenState.anchorBelongsTo(turnId: String, source: HistorySourceIndex?): Boolean {
    val anchor = historyPosition.anchorKey ?: return false
    return anchor == "summary:$turnId" || anchor.startsWith("event:$turnId:") || anchor.startsWith("previous:$turnId:") ||
        anchor.startsWith("work:$turnId:") || anchor == "turn-settings:$turnId" || anchor.startsWith("speed-change:$turnId:") ||
        anchor.startsWith("group-controls:") && (if (source != null) source.group(turnId, anchor.removePrefix("group-controls:"))
            else knownHistoryGroup(this, turnId, anchor.removePrefix("group-controls:"))) != null
}

/** Only this semantic anchor can affect which interval is readable. Pixel offsets and list indices cannot. */
internal data class HistoryReadAnchor(val followsLatest: Boolean, val turnId: String?)
internal fun ScreenState.historyReadAnchor(source: HistorySourceIndex? = null): HistoryReadAnchor {
    if (historyPosition.followLatest) return HistoryReadAnchor(true, null)
    val live = activity?.takeIf { it.threadId == selectedId }?.turnId
    val turnId = live?.takeIf { anchorBelongsTo(it, source) }
        ?: history?.turns?.lastOrNull { anchorBelongsTo(it.id, source) }?.id
    return HistoryReadAnchor(false, turnId)
}

/** A readable source interval never crosses missing pages in either direction. */
internal fun historySlice(state: ScreenState, source: HistorySourceIndex? = null,
    anchor: HistoryReadAnchor = state.historyReadAnchor(source)): HistorySlice {
    val turns = state.history?.turns.orEmpty().toMutableList()
    val live = state.activity?.takeIf { it.threadId == state.selectedId }?.turnId
    val unlistedLive = live != null && turns.none { it.id == live } && state.timelines[live]?.page != null
    if (state.displaysSavedUngroupedHistory()) {
        if (live != null && unlistedLive && state.timelines[live]?.page?.grouped == true)
            turns.add(Turn(live, "inProgress", messages = emptyList()))
        val earlier = state.history?.nextCursor?.let { EarlierHistory(refreshLatest = true) }
        return HistorySlice(turns, earlier)
    }
    if (unlistedLive && (anchor.followsLatest || anchor.turnId == live)) {
        val page = state.timelines.getValue(live!!).page!!
        return HistorySlice(listOf(Turn(live, "inProgress", messages = emptyList())), page.olderCursor?.let { EarlierHistory(live, it) } ?: EarlierHistory(refreshLatest = true))
    }
    val anchored = if (anchor.followsLatest) -1 else turns.indexOfLast { it.id == anchor.turnId }
    var end = if (anchored >= 0) anchored else turns.lastIndex
    if (anchored >= 0) while (end < turns.lastIndex) {
        if (state.timelines[turns[end].id]?.newerAvailable == true) break
        val next = state.timelines[turns[end + 1].id]?.page ?: break
        if (next.olderCursor != null) break
        end++
    }
    val readable = turns.take(end + 1)
    for (index in readable.indices.reversed()) {
        val turn = readable[index]
        val window = state.timelines[turn.id]
        if (index != readable.lastIndex && window?.newerAvailable == true)
            return HistorySlice(readable.drop(index + 1), EarlierHistory(turn.id))
        val page = window?.page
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
