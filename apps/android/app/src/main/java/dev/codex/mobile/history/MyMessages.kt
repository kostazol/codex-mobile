package dev.codex.mobile

/** Keep only compact destinations after paging past a source window. A preview is
 * never a lookup key: identical prompts and follow-ups in one turn are common. */
internal data class MyMessage(val target: LatestPromptTarget, val preview: String, val startedAt: Long?,
    val historyCursor: String?, val rootCursor: String?)

internal class MyMessageSelection(val entry: MyMessage, val cachedRoot: TimelinePage?)

/** Resume at the first unread root, before any preceding turn or metadata page. */
internal class MyMessagesCursor(val historyCursor: String? = null,
    val history: HistoryPage? = null, val turnIndex: Int = -1, val rootCursor: String? = null) {
    val key = Triple(historyCursor, history?.turns?.get(turnIndex)?.id, rootCursor)
}

internal enum class MyMessagesCoverage { Available, Uncertain, Unavailable }

internal class MyMessagesPage(val entries: List<MyMessage>, val earlier: MyMessagesCursor?,
    private val loadedRoot: TimelinePage? = null, val coverage: MyMessagesCoverage = MyMessagesCoverage.Available) {
    fun selection(entry: MyMessage) = MyMessageSelection(entry, loadedRoot?.takeIf {
        it.turnId == entry.target.turnId && entry in entries
    })
}

/** Read known root events and keep the older metadata reachable even when a
 * turn's coverage is partial. Closed bodies stay closed. */
internal fun myMessagesPage(history: HistoryPage, cursor: MyMessagesCursor, loadedRoot: TimelinePage? = null): MyMessagesPage {
    val entries = mutableListOf<MyMessage>()
    var coverage = MyMessagesCoverage.Available
    val start = if (cursor.history == null) history.turns.lastIndex else cursor.turnIndex
    for (index in start downTo 0) {
        val turn = history.turns[index]
        val root = loadedRoot?.takeIf { index == start } ?: turn.outline
        if (root == null || root.unavailableOutline()) {
            if (index == start && loadedRoot != null) {
                coverage = MyMessagesCoverage.Unavailable
                continue
            }
            return MyMessagesPage(entries, MyMessagesCursor(cursor.historyCursor, history, index), loadedRoot, coverage)
        }
        require(root.threadId == history.threadId && root.turnId == turn.id && root.groupId == null)
        // The wire flag also covers clipped command previews and attachment
        // metadata. It cannot establish that a user message failed to load.
        if (root.truncated) coverage = maxOf(coverage, MyMessagesCoverage.Uncertain)
        val firstUser = root.events.firstOrNull { it.message?.role == "user" }?.id
        for (event in root.events.asReversed()) {
            // A foldedBy root is still a visible persistent boundary. Only
            // reading the body as well would duplicate that request.
            val message = event.message?.takeIf { it.isStandalonePrompt() } ?: continue
            val preview = message.text.trim().ifBlank { message.attachments.firstOrNull()?.name.orEmpty() }
            val short = if (preview.length > 240) preview.take(240).dropLastWhile { it.isHighSurrogate() } + "…" else preview
            entries += MyMessage(LatestPromptTarget(turn.id, event.id), short,
                turn.startedAt?.takeIf { event.id == firstUser && root.olderCursor == null && it in 1..253402300799999L },
                cursor.historyCursor, cursor.rootCursor.takeIf { index == start })
        }
        if (root.olderCursor != null) {
            val earlier = MyMessagesCursor(cursor.historyCursor, history, index, root.olderCursor)
            return MyMessagesPage(entries, earlier, loadedRoot, coverage)
        }
    }
    return MyMessagesPage(entries, history.nextCursor?.let { MyMessagesCursor(it) }, loadedRoot, coverage)
}

/** Use a single snapshot while the navigator is open. Incoming tail changes
 * must not reorder a list being read or move a destination under a finger. */
internal fun ScreenState.visibleMyMessages(projection: HistoryProjection): MyMessagesPage? {
    val history = history?.takeIf { it.threadId == selectedId && !historyNewerAvailable } ?: return null
    val offline = freshness.startsWith("Offline")
    if (!offline && (retainedHistory || freshness != "Up to date")) return null
    // A merged reading window no longer has the per-page source cursors.
    // Reuse it only when every destination is local. For a partial window
    // read bounded source pages so later jumps have exact cursor provenance.
    if (!offline && history.nextCursor != null) return null
    val active = activity?.takeIf { activityCurrent && it.threadId == selectedId && it.phase in setOf("running", "waiting") }?.turnId
    if (active != null && history.turns.none { it.id == active }) return null
    val turns = history.turns.map { turn ->
        val window = timelines[turn.id]
        if (window?.newerAvailable == true || !offline && window?.current == false) return null
        turn.copy(outline = window?.page ?: turn.outline)
    }
    val page = myMessagesPage(history.copy(turns = turns), MyMessagesCursor())
    if (!offline && (page.coverage != MyMessagesCoverage.Available || page.earlier != null)) return null
    val visible = page.entries.filter { projection.indexOf(it.target.key) != null &&
        projection.source.isRootAnchor(it.target.turnId, it.target.key) }
    if (visible.size == page.entries.size && page.earlier == null) return page
    // Keep every navigable offline row. Retry starts a fresh authenticated
    // page instead of forwarding a cursor from a merged cached window.
    return if (offline) MyMessagesPage(visible, null, coverage = MyMessagesCoverage.Unavailable) else null
}
