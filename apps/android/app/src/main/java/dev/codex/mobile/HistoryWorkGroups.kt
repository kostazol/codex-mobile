package dev.codex.mobile

/** These are adapter-defined titles, never categories guessed from command text. */
internal enum class HistoryWorkKind { Files, Commands, Web, Tools }

internal fun historyWorkKind(event: TimelineEvent): HistoryWorkKind? {
    val activity = event.activity?.takeIf { event.kind == "activity" && it.kind == "tool" && it.status == "completed" && it.image == null } ?: return null
    return when (activity.title) {
        "File changes" -> HistoryWorkKind.Files
        "Terminal" -> HistoryWorkKind.Commands
        "Web search" -> HistoryWorkKind.Web
        else -> null
    }
}

/** Standalone source events are hard boundaries; singleton runs need no extra toggle. */
internal fun groupHistoryWork(rows: List<ConversationRow>, expanded: Set<String>): List<ConversationRow> = buildList {
    var index = 0
    while (index < rows.size) {
        val first = rows[index]
        if (first.serverProjected || first.event?.let(::historyWorkKind) == null) { add(first); index++; continue }
        var end = index + 1
        while (end < rows.size && !rows[end].serverProjected && rows[end].turn.id == first.turn.id && rows[end].event?.let(::historyWorkKind) != null) end++
        if (end - index == 1) add(first)
        else {
            val members = rows.subList(index, end)
            // Finished source pages prepend; live work appends. Anchor the edge
            // that stays fixed for that mode so disclosure state survives paging.
            val edge = if (first.turn.status == "completed") members.last() else first
            val key = "work:${first.turn.id}:${edge.event!!.id}"
            add(ConversationRow(key, first.turn, work = members.mapNotNull { it.event }, expanded = key in expanded,
                lastInTurn = key !in expanded && members.last().lastInTurn))
            if (key in expanded) addAll(members.map { it.copy(nested = true) })
        }
        index = end
    }
}

internal fun isHistoryDisclosureKey(key: String) = key.startsWith("previous:") || key.startsWith("work:")
