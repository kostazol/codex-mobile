package dev.codex.mobile

import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withTimeout

private const val PROMPT_SEARCH_REQUESTS = 48
internal const val PROMPT_SEARCH_TIMEOUT_MS = 30_000L

internal data class LatestPromptTarget(val turnId: String, val eventId: String) {
    val key get() = timelineEventKey(turnId, eventId)
}

internal data class LatestPromptWindow(val target: LatestPromptTarget, val latestHistory: HistoryPage,
    val history: HistoryPage, val timelines: Map<String, TimelineWindow>, val newerAvailable: Boolean = false)

internal fun Message.isStandalonePrompt(): Boolean {
    if (role != "user") return false
    val message = questionHistoryMessage(this)
    return message.questionReplies.isEmpty() || message.attachments.isNotEmpty() ||
        message.text != message.questionReplies.joinToString("\n\n") { it.answer }
}

internal enum class HistorySeekDirection { Older, Newer }

/** A null query selects standalone user requests. A null anchor starts at the newest edge. */
internal data class HistorySeek(val query: String? = null, val direction: HistorySeekDirection = HistorySeekDirection.Older,
    val anchorKey: String? = null, val selection: MyMessageSelection? = null) {
    init { require(query == null || query.isNotBlank()) }
    fun matches(message: Message): Boolean = if (query == null) message.isStandalonePrompt()
        else (message.role == "assistant" || message.isStandalonePrompt()) && message.text.contains(query, ignoreCase = true)
}

/** Visit the root in descending source order, preserving strict adjacency to the requested anchor. */
private class HistorySeekCursor(private val request: HistorySeek) {
    private val visited = mutableSetOf<String>()
    private var anchored = request.anchorKey == null
    val hasAnchor get() = anchored
    private var newer: LatestPromptTarget? = null
    var finished = request.direction == HistorySeekDirection.Newer && anchored
        private set
    var target: LatestPromptTarget? = null
        private set

    fun visit(page: TimelinePage) {
        if (finished) return
        for (event in page.events.asReversed()) {
            val candidate = LatestPromptTarget(page.turnId, event.id)
            if (!visited.add(candidate.key)) continue
            if (candidate.key == request.anchorKey || event.group?.key == request.anchorKey && request.anchorKey != null) {
                anchored = true
                if (request.direction == HistorySeekDirection.Newer) { target = newer; finished = true; return }
                continue
            }
            if (event.message?.let(request::matches) != true) continue
            if (request.direction == HistorySeekDirection.Newer) newer = candidate
            else if (anchored) { target = candidate; finished = true; return }
        }
    }

    fun end() {
        if (!anchored) throw ApiFailure(409, "The search position changed. Try again.", code = "latest_prompt_changed")
    }
}

internal fun TimelinePage.unavailableOutline(): Boolean = events.any { it.group?.let { group -> group.partial && group.count == null } == true }

/** Use the already rendered prompt only when no newer unread interval can hide one. */
internal fun visibleLatestPrompt(state: ScreenState, rows: List<ConversationRow>): LatestPromptTarget? =
    visibleHistorySearch(state, state.timelines, { key -> rows.any { it.key == key } }, HistorySeek())?.target

internal data class VisibleHistorySearch(val target: LatestPromptTarget?)

/** Null means the local window could not establish the result, including a negative result. */
internal fun visibleHistorySearch(state: ScreenState, projection: HistoryProjection, request: HistorySeek): VisibleHistorySearch? =
    if (request.selection != null) {
        val target = request.selection.entry.target
        val row = projection.indexOf(target.key)?.let { projection.newestFirst[it] }
        VisibleHistorySearch(target).takeIf { row?.event?.message?.isStandalonePrompt() == true &&
            projection.source.isRootAnchor(target.turnId, target.key) }
    } else visibleHistorySearch(state, projection.source.timelines, { projection.indexOf(it) != null }, request)

private fun visibleHistorySearch(state: ScreenState, timelines: Map<String, TimelineWindow>, containsRow: (String) -> Boolean,
    request: HistorySeek): VisibleHistorySearch? {
    if (request.direction == HistorySeekDirection.Newer && request.anchorKey == null) return VisibleHistorySearch(null)
    if (state.historyNewerAvailable) return null
    val history = state.history?.takeIf { it.threadId == state.selectedId } ?: return null
    val active = state.activity?.takeIf { state.activityCurrent && it.threadId == state.selectedId && it.phase in setOf("running", "waiting") }?.turnId
    if (active != null && history.turns.none { it.id == active }) return null
    val offline = state.freshness.startsWith("Offline")
    if (!offline && (state.retainedHistory || state.freshness != "Up to date")) return null
    val search = HistorySeekCursor(request)
    for (turn in history.turns.asReversed()) {
        val window = timelines[turn.id] ?: return null
        val page = window.page ?: return null
        if (window.newerAvailable || !offline && !window.current || page.unavailableOutline()) return null
        search.visit(page)
        if (search.finished) {
            val target = search.target
            return VisibleHistorySearch(target).takeIf { target == null || containsRow(target.key) }
        }
        if (page.olderCursor != null || page.truncated) return null
    }
    return VisibleHistorySearch(null).takeIf { search.hasAnchor && history.nextCursor == null }
}

/** Both search and the request list use the same authenticated, root-only
 * reads and validate ownership before and after each network operation. */
internal class PromptPageReader(private val sessions: AuthorizedSession, private val computation: ReadingComputation,
    private val threadId: String, private val verify: () -> Unit, private val beforeRead: () -> Unit = verify) {
    suspend fun history(cursor: String?): HistoryPage {
        beforeRead()
        val page = sessions.authorized { this.history(it, threadId, cursor) }.body ?: throw ApiFailure(502, "Server returned no history snapshot.", code = "latest_prompt_incomplete")
        verify()
        computation.calculate {
            require(page.schemaVersion == 1 && page.threadId == threadId)
            page.turns.flatMap { it.messages }.forEach(::validateMessageAttachments)
            page.turns.flatMap { it.activity }.forEach(::validateActivityImage)
            page.turns.forEach { turn -> turn.outline?.let { validateTimeline(it, threadId, turn.id); require(it.grouped && it.groupId == null) } }
        }
        return page
    }
    suspend fun timeline(turnId: String, cursor: String?): TimelinePage {
        beforeRead()
        val page = sessions.authorized { this.timeline(it, threadId, turnId, cursor) }.body ?: throw ApiFailure(502, "The PC returned no event page.", code = "latest_prompt_incomplete")
        verify()
        computation.calculate { validateTimeline(page, threadId, turnId); require(page.groupId == null) }
        return page
    }

    suspend fun myMessages(cursor: MyMessagesCursor): MyMessagesPage {
        val history = cursor.history ?: history(cursor.historyCursor)
        require(history.threadId == threadId)
        val root = if (cursor.history != null) timeline(history.turns[cursor.turnIndex].id, cursor.rootCursor) else null
        return computation.calculate { myMessagesPage(history, cursor, root) }.also { verify() }
    }

    /** Reopen just the chosen interval, even when it is many history pages
     * away. Never splice a detached window onto the current tail. */
    suspend fun locate(latest: HistoryPage, selection: MyMessageSelection): LatestPromptWindow {
        val entry = selection.entry
        val target = entry.target
        fun changed(): Nothing = throw ApiFailure(409, "The selected message changed.", code = "latest_prompt_changed")
        val history = entry.historyCursor?.let { history(it) } ?: latest
        val turn = history.turns.firstOrNull { it.id == target.turnId } ?: changed()
        val root = turn.outline?.takeUnless { it.unavailableOutline() } ?: timeline(turn.id, null)
        if (root.unavailableOutline()) changed()
        val address = entry.rootCursor
        val window = if (address == null || root.events.any { it.id == target.eventId }) {
            TimelineWindow(root, root, current = true)
        } else {
            // The refreshed root proves if the just-read continuation is
            // still adjacent. A deeper destination keeps its own latest edge.
            val adjacent = root.olderCursor == address
            val earlier = selection.cachedRoot?.takeIf { adjacent && it.threadId == threadId && it.turnId == turn.id }
                ?: timeline(turn.id, address)
            if (earlier.unavailableOutline() || earlier.grouped != root.grouped) changed()
            if (adjacent) TimelineWindow(mergeTimelineEarlier(root, earlier), root, current = true)
            else TimelineWindow(earlier, root, newerAvailable = true)
        }
        val destination = window.page?.events?.firstOrNull { it.id == target.eventId }
        if (destination?.message?.isStandalonePrompt() != true) changed()
        val windows = history.turns.mapNotNull { item ->
            item.outline?.takeUnless { it.unavailableOutline() }?.let { item.id to TimelineWindow(it, it, current = true) }
        }.toMap() + (turn.id to window)
        verify()
        return LatestPromptWindow(target, latest, history, windows, newerAvailable = entry.historyCursor != null)
    }
}

/** An explicit search walks the latest root and its continuation before looking at older turns.
 * It prepares a private candidate; only its selected owner may publish the result. */
internal class LatestPromptFinder(private val sessions: AuthorizedSession, private val computation: ReadingComputation) {
    suspend fun find(threadId: String, activeTurn: () -> String?, verify: () -> Unit, request: HistorySeek = HistorySeek()): LatestPromptWindow? {
        if (request.direction == HistorySeekDirection.Newer && request.anchorKey == null) return null
        var requests = 0
        fun beforeRead() {
            verify()
            if (++requests > PROMPT_SEARCH_REQUESTS)
                throw ApiFailure(413, "The search reached its history page limit.", code = "latest_prompt_limit")
        }
        try {
            return withTimeout(PROMPT_SEARCH_TIMEOUT_MS) {
                try { scan(threadId, activeTurn, verify, ::beforeRead, request) }
                catch (failure: ApiFailure) {
                    if (failure.code != "group_changed") throw failure
                    verify()
                    scan(threadId, activeTurn, verify, ::beforeRead, request)
                }
            }
        } catch (_: TimeoutCancellationException) {
            currentCoroutineContext().ensureActive()
            throw ApiFailure(408, "The search for the last request timed out.", code = "latest_prompt_timeout")
        }
    }

    private suspend fun scan(threadId: String, activeTurn: () -> String?, verify: () -> Unit, beforeRead: () -> Unit, request: HistorySeek): LatestPromptWindow? {
        val pages = PromptPageReader(sessions, computation, threadId, verify, beforeRead)
        fun knowsActive(page: HistoryPage) = activeTurn()?.let { id -> page.turns.any { it.id == id } } != false
        var latest = pages.history(null)
        if (!knowsActive(latest)) latest = pages.history(null)
        if (!knowsActive(latest)) throw ApiFailure(409, "The latest turn is not available yet. Try again.", code = "latest_prompt_changed")
        request.selection?.let { return pages.locate(latest, it) }
        var combined = latest
        var metadata = latest
        val windows = linkedMapOf<String, TimelineWindow>()
        val seenHistory = mutableSetOf<String>()
        val seenTurns = mutableSetOf<String>()
        val search = HistorySeekCursor(request)
        suspend fun admit() = computation.calculate {
            val pages = windows.values.mapNotNull { it.page }
            val size = bytes(combined) + pages.sumOf { bytes(it) }
            if (size > TIMELINE_WINDOW_BYTES || pages.sumOf { it.events.size } > 2000)
                throw ApiFailure(413, "The reading window is full. The last request could not be located.", code = "latest_prompt_window_full")
        }
        while (true) {
            for (turn in metadata.turns.asReversed()) {
                if (!seenTurns.add(turn.id)) continue
                val root = turn.outline?.takeUnless { it.unavailableOutline() } ?: pages.timeline(turn.id, null)
                if (root.unavailableOutline()) throw ApiFailure(503, "The history for this turn is unavailable. Try again.", code = "latest_prompt_incomplete")
                var displayed = root
                val cursors = mutableSetOf<String>()
                while (true) {
                    windows[turn.id] = TimelineWindow(displayed, root, current = true)
                    admit()
                    verify()
                    computation.calculate { search.visit(displayed) }
                    if (search.finished) {
                        val target = search.target ?: return null
                        if (!knowsActive(latest)) throw ApiFailure(409, "The latest turn changed. Try again.", code = "latest_prompt_changed")
                        for (known in combined.turns) known.outline?.takeUnless { it.unavailableOutline() }?.let { outline ->
                            windows.putIfAbsent(known.id, TimelineWindow(outline, outline, current = true))
                        }
                        admit()
                        verify()
                        return LatestPromptWindow(target, latest, combined, windows.toMap())
                    }
                    val cursor = displayed.olderCursor ?: break
                    if (!cursors.add(cursor)) throw ApiFailure(502, "The PC returned a repeated history window.", code = "latest_prompt_invalid_cursor")
                    val older = pages.timeline(turn.id, cursor)
                    if (older.unavailableOutline() || older.grouped != root.grouped) throw ApiFailure(409, "The history window changed. Try again.", code = "group_changed")
                    displayed = computation.calculate { mergeTimelineEarlier(displayed, older) }
                }
                if (displayed.truncated) throw ApiFailure(409, "The history is incomplete. The last request could not be located.", code = "latest_prompt_incomplete")
            }
            val cursor = metadata.nextCursor ?: run { search.end(); return null }
            if (!seenHistory.add(cursor)) throw ApiFailure(502, "The PC returned a repeated history page.", code = "latest_prompt_invalid_cursor")
            metadata = pages.history(cursor)
            combined = computation.calculate { mergeOlder(combined, metadata) }
            admit()
        }
    }
}
