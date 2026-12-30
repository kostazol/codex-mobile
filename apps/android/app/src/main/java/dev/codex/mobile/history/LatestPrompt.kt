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
    val history: HistoryPage, val timelines: Map<String, TimelineWindow>)

private fun Message.isStandalonePrompt(): Boolean {
    if (role != "user") return false
    val message = questionHistoryMessage(this)
    return message.questionReplies.isEmpty() || message.attachments.isNotEmpty() ||
        message.text != message.questionReplies.joinToString("\n\n") { it.answer }
}

private fun TimelinePage.latestPrompt(): LatestPromptTarget? = events.lastOrNull { it.message?.isStandalonePrompt() == true }
    ?.let { LatestPromptTarget(turnId, it.id) }

private fun TimelinePage.unavailableOutline(): Boolean = events.any { it.group?.let { group -> group.partial && group.count == null } == true }

/** Use the already rendered prompt only when no newer unread interval can hide one. */
internal fun visibleLatestPrompt(state: ScreenState, rows: List<ConversationRow>): LatestPromptTarget? {
    if (state.historyNewerAvailable) return null
    val history = state.history?.takeIf { it.threadId == state.selectedId } ?: return null
    val active = state.activity?.takeIf { state.activityCurrent && it.threadId == state.selectedId && it.phase in setOf("running", "waiting") }?.turnId
    if (active != null && history.turns.none { it.id == active }) return null
    val offline = state.freshness.startsWith("Offline")
    if (!offline && (state.retainedHistory || state.freshness != "Up to date")) return null
    for (turn in history.turns.asReversed()) {
        val window = state.timelines[turn.id] ?: return null
        val page = window.page ?: return null
        if (window.newerAvailable || !offline && !window.current || page.unavailableOutline()) return null
        val target = page.latestPrompt()
        if (target != null) return target.takeIf { rows.any { row -> row.key == it.key } }
        if (page.olderCursor != null || page.truncated) return null
    }
    return null
}

/** An explicit search walks the latest root and its continuation before looking at older turns.
 * It prepares a private candidate; only its selected owner may publish the result. */
internal class LatestPromptFinder(private val sessions: AuthorizedSession, private val computation: ReadingComputation) {
    suspend fun find(threadId: String, activeTurn: () -> String?, verify: () -> Unit): LatestPromptWindow? {
        var requests = 0
        fun beforeRead() {
            verify()
            if (++requests > PROMPT_SEARCH_REQUESTS)
                throw ApiFailure(413, "The search reached its history page limit.", code = "latest_prompt_limit")
        }
        try {
            return withTimeout(PROMPT_SEARCH_TIMEOUT_MS) {
                try { scan(threadId, activeTurn, verify, ::beforeRead) }
                catch (failure: ApiFailure) {
                    if (failure.code != "group_changed") throw failure
                    verify()
                    scan(threadId, activeTurn, verify, ::beforeRead)
                }
            }
        } catch (_: TimeoutCancellationException) {
            currentCoroutineContext().ensureActive()
            throw ApiFailure(408, "The search for the last request timed out.", code = "latest_prompt_timeout")
        }
    }

    private suspend fun scan(threadId: String, activeTurn: () -> String?, verify: () -> Unit, beforeRead: () -> Unit): LatestPromptWindow? {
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
        fun knowsActive(page: HistoryPage) = activeTurn()?.let { id -> page.turns.any { it.id == id } } != false
        var latest = history(null)
        if (!knowsActive(latest)) latest = history(null)
        if (!knowsActive(latest)) throw ApiFailure(409, "The latest turn is not available yet. Try again.", code = "latest_prompt_changed")
        var combined = latest
        var metadata = latest
        val windows = linkedMapOf<String, TimelineWindow>()
        val seenHistory = mutableSetOf<String>()
        val seenTurns = mutableSetOf<String>()
        suspend fun admit() = computation.calculate {
            val pages = windows.values.mapNotNull { it.page }
            val size = bytes(combined) + pages.sumOf { bytes(it) }
            if (size > TIMELINE_WINDOW_BYTES || pages.sumOf { it.events.size } > 2000)
                throw ApiFailure(413, "The reading window is full. The last request could not be located.", code = "latest_prompt_window_full")
        }
        while (true) {
            for (turn in metadata.turns.asReversed()) {
                if (!seenTurns.add(turn.id)) continue
                val root = turn.outline?.takeUnless { it.unavailableOutline() } ?: timeline(turn.id, null)
                if (root.unavailableOutline()) throw ApiFailure(503, "The history for this turn is unavailable. Try again.", code = "latest_prompt_incomplete")
                var displayed = root
                val cursors = mutableSetOf<String>()
                while (true) {
                    windows[turn.id] = TimelineWindow(displayed, root, current = true)
                    admit()
                    verify()
                    displayed.latestPrompt()?.let { target ->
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
                    val older = timeline(turn.id, cursor)
                    if (older.unavailableOutline() || older.grouped != root.grouped) throw ApiFailure(409, "The history window changed. Try again.", code = "group_changed")
                    displayed = computation.calculate { mergeTimelineEarlier(displayed, older) }
                }
                if (displayed.truncated) throw ApiFailure(409, "The history is incomplete. The last request could not be located.", code = "latest_prompt_incomplete")
            }
            val cursor = metadata.nextCursor ?: return null
            if (!seenHistory.add(cursor)) throw ApiFailure(502, "The PC returned a repeated history page.", code = "latest_prompt_invalid_cursor")
            metadata = history(cursor)
            combined = computation.calculate { mergeOlder(combined, metadata) }
            admit()
        }
    }
}
