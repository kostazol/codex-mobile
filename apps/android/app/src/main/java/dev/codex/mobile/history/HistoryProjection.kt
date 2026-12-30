package dev.codex.mobile

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember

/** Index only the admitted source windows. Cached bodies remain independent of disclosure. */
internal class HistorySourceIndex(state: ScreenState) {
    private val threadId = state.selectedId
    val timelines = state.timelines
    val groups = state.historyGroups
    private val history = state.history
    private val rootFallbacks = history?.turns.orEmpty().mapNotNull { turn -> turn.outline?.let { turn.id to it } }.toMap()

    private val rootKeys = (rootFallbacks + timelines.mapNotNull { (turnId, window) ->
        window.page?.let { turnId to it }
    }.toMap()).mapValues { (turnId, page) -> page.events.map { it.group?.key ?: timelineEventKey(turnId, it.id) }.toSet() }

    private val groupDescriptors = buildMap<Pair<String, String>, HistoryGroup> {
        // Prefer the root descriptor when the same source event also has a cached body.
        for (page in displayedPages()) for (event in page.events) event.group?.let { group ->
            if (page.threadId == threadId) putIfAbsent(page.turnId to group.id, group)
        }
    }

    private val currentEvents = buildMap<String, MutableSet<String>> {
        for (window in timelines.values + groups.values) {
            val page = window.latest?.takeIf { window.current && it.threadId == threadId } ?: continue
            getOrPut(page.turnId) { mutableSetOf() }.addAll(page.events.map { it.id })
        }
    }

    private val latestParticipants = timelines.mapValues { (_, window) ->
        window.latest?.takeIf { window.current && it.threadId == threadId }?.events.orEmpty()
            .mapNotNull { event -> event.participant?.agent?.id?.let { it to event } }.toMap()
    }

    private val sourceAnswers by lazy {
        buildMap<String, String> {
            // Preserve the existing source precedence: summary, ordered roots, then known bodies.
            fun add(message: Message) { for (reply in questionHistoryMessage(message).questionReplies) put(reply.questionId, reply.answer) }
            history?.turns.orEmpty().forEach { turn -> turn.messages.forEach(::add) }
            for (page in displayedPages()) page.events.forEach { event -> event.message?.let(::add) }
        }
    }

    private fun displayedPages(): Sequence<TimelinePage> = sequence {
        for (window in timelines.values) window.page?.let { yield(it) }
        for (window in groups.values) window.page?.let { yield(it) }
    }

    fun group(turnId: String, id: String): HistoryGroup? = groupDescriptors[turnId to id]
    fun isRootAnchor(turnId: String, key: String): Boolean = key in rootKeys[turnId].orEmpty()
    fun isCurrent(turnId: String, eventId: String): Boolean = eventId in currentEvents[turnId].orEmpty()
    fun latestParticipant(turnId: String, agentId: String): TimelineEvent? = latestParticipants[turnId]?.get(agentId)
    fun sourceAnswer(questionId: String): String? = sourceAnswers[questionId]
}

/** The single display plan for the readable interval, regardless of viewport offset. */
internal class HistoryProjection(val source: HistorySourceIndex, val slice: HistorySlice, val rows: List<ConversationRow>,
    val savedUngrouped: Boolean) {
    val newestFirst = rows.asReversed()
    private val reversedIndices = buildMap<String, Int> {
        newestFirst.forEachIndexed { index, row -> putIfAbsent(row.key, index) }
    }
    private val reversedAnchorIndices = buildMap<String, Int> {
        newestFirst.forEachIndexed { index, row -> row.historyAnchorKeys().forEach { putIfAbsent(it, index) } }
    }
    private val nearestRootAnchors = arrayOfNulls<String>(newestFirst.size).apply {
        var known: String? = null
        for (index in newestFirst.indices.reversed()) {
            val row = newestFirst[index]
            if (source.isRootAnchor(row.turn.id, row.key)) known = row.key
            this[index] = known
        }
    }
    val openGroups = rows.filter { it.expanded && it.remoteGroup != null }
    val visibleMessageIds = buildSet {
        for (row in rows) {
            row.event?.message?.id?.let(::add)
            if (row.event == null && row.remoteGroup == null && row.remoteControl == null)
                row.turn.messages.forEach { add(it.id) }
        }
    }
    val readableTurnIds = slice.turns.map { it.id }.toSet()
    val serverProjectedTurnIds = rows.filter { it.serverProjected }.map { it.turn.id }.toSet()
    val latestResultRow = newestFirst.firstOrNull { it.settingsChanges.isEmpty() }
    val hasNewerRoot = slice.turns.any { source.timelines[it.id]?.newerAvailable == true }

    fun indexOf(key: String): Int? = reversedIndices[key]
    fun restoredIndex(key: String): Int? = reversedAnchorIndices[key]
    fun nearestRootAnchor(index: Int): String? = nearestRootAnchors.getOrNull(index)
}

internal fun historyProjection(state: ScreenState, expandedWork: Set<String> = emptySet(),
    source: HistorySourceIndex = HistorySourceIndex(state), slice: HistorySlice = historySlice(state, source)): HistoryProjection =
    HistoryProjection(source, slice, projectConversationRows(state, expandedWork, source, slice), state.displaysSavedUngroupedHistory())

@Composable internal fun rememberHistoryProjection(state: ScreenState, expandedWork: Set<String>): HistoryProjection {
    val source = remember(state.selectedId, state.history, state.timelines, state.historyGroups) { HistorySourceIndex(state) }
    val savedUngrouped = remember(source, state.retainedHistory) { state.displaysSavedUngroupedHistory() }
    val savedActivity = state.savedHistoryActivity().takeIf { savedUngrouped }
    val liveTurn = state.activity?.takeIf { it.threadId == state.selectedId }?.turnId
    val anchor = remember(source, liveTurn, state.historyPosition.followLatest, state.historyPosition.anchorKey) { state.historyReadAnchor(source) }
    val slice = remember(source, anchor, liveTurn, savedUngrouped) { historySlice(state, source, anchor) }
    // When the reader scrolls within a connected interval, even across turns,
    // the same slice remains equal. Only disclosure or source changes rebuild rows.
    return remember(source, slice, savedUngrouped, savedActivity, state.questionAnswerReceipts,
        state.questions?.threadId, state.questions?.questions, state.speedChanges, expandedWork) {
        historyProjection(state, expandedWork, source, slice)
    }
}
