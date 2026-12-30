package dev.codex.mobile

/** A group descriptor is an explicit collapsed span, not a missing event page. */
internal fun lazyHistoryRows(turn: Turn, page: TimelinePage, state: ScreenState, expanded: Set<String>, cachedSnapshot: Boolean = false,
    source: HistorySourceIndex = HistorySourceIndex(state)): List<ConversationRow> = buildList {
    val firstUser = page.events.firstOrNull { it.message?.role == "user" }?.id
    fun append(nodes: List<TimelineEvent>, nested: Boolean, path: Set<String>) {
        fun emit(event: TimelineEvent) {
            val shadow = event.foldedBy
            if (shadow != null && state.historyGroups[shadow]?.page != null && source.group(turn.id, shadow)?.key in expanded) return
            val group = event.group
            if (group != null) {
                val open = group.key in expanded
                add(ConversationRow(group.key, turn, previousCount = if (group.kind == "work") group.count ?: 0 else 0, expanded = open, partial = group.partial,
                    remoteGroup = group, serverProjected = true, nested = nested, cachedSnapshot = cachedSnapshot))
                if (open && group.id !in path && path.size < 4) {
                    val window = state.historyGroups[group.id]
                    if (window?.error != null || window?.page?.olderCursor != null)
                        add(ConversationRow("group-controls:${group.id}", turn, remoteControl = group, serverProjected = true, nested = nested))
                    // A tail page may not contain earlier persistent boundaries yet.
                    // Keep those already-known messages before the loaded tail until
                    // their original rows arrive, then reuse the same source keys.
                    window?.page?.let { body ->
                        val present = body.events.map { it.id }.toSet()
                        append(nodes.filter { it.foldedBy == group.id && it.id !in present }.map { it.copy(foldedBy = null) }, nested, path + group.id)
                    }
                    append(window?.page?.events.orEmpty(), nested || group.kind == "actions", path + group.id)
                }
            } else add(ConversationRow(timelineEventKey(turn.id, event.id), turn, event, lastInTurn = event.id == page.events.lastOrNull()?.id,
                showCopy = turn.status == "completed" && event.id == page.events.lastOrNull()?.id && event.message?.role == "assistant",
                timestamp = turn.startedAt?.takeIf { event.id == firstUser && it in 1..253402300799999L }, serverProjected = true, nested = nested,
                sourceGroupId = path.lastOrNull()))
        }
        if (nested) nodes.forEach(::emit)
        else appendCompactWork(turn, nodes, expanded, page.events.lastOrNull()?.id, ::emit)
    }
    append(page.events, false, emptySet())
}
