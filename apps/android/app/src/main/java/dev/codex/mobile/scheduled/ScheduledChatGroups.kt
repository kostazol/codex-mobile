package dev.codex.mobile

internal data class GroupedChatRow(
    val origin: String,
    val chat: Chat,
    val runs: List<Chat> = emptyList()
) {
    val automationId: String? get() = if (runs.isEmpty()) null else chat.automationId
}

internal data class GroupedChatRows(val priority: List<GroupedChatRow>, val recent: List<GroupedChatRow>)

internal fun Chat.matchesCatalogQuery(query: String): Boolean =
    query.isBlank() || title.contains(query, true) || (projectId != null && project?.contains(query, true) == true) ||
        automationName?.contains(query, true) == true

internal fun groupChatRows(
    origin: String,
    priority: List<Chat>,
    recent: List<Chat>,
    query: String = ""
): GroupedChatRows {
    val seen = hashSetOf<String>()
    fun collect(chats: List<Chat>) = chats.mapNotNull { chat ->
        if (seen.add(chat.id) && chat.matchesCatalogQuery(query)) origin to chat else null
    }
    return groupedRows(collect(priority), collect(recent))
}

internal fun groupQuickServerChatRows(
    sources: List<CrossServerActiveSource>,
    matches: (Pair<String, Chat>) -> Boolean = { true }
): GroupedChatRows {
    // The limit counts visible top-level rows. Keep every loaded run of a visible task.
    val rows = quickServerChatRows(sources, recentLimit = Int.MAX_VALUE, matches = matches)
    val grouped = groupedRows(rows.active, rows.recent)
    return grouped.copy(recent = grouped.recent.take(10))
}

private fun groupedRows(priority: List<Pair<String, Chat>>, recent: List<Pair<String, Chat>>): GroupedChatRows {
    val runs = mutableMapOf<Pair<String, String>, MutableList<Chat>>()
    for ((origin, chat) in priority + recent) {
        val id = chat.automationId?.takeIf(String::isNotBlank) ?: continue
        runs.getOrPut(origin to id) { mutableListOf() }.add(chat)
    }
    // Consume each group at its first occurrence, so priority always wins over recent.
    fun rows(entries: List<Pair<String, Chat>>) = entries.mapNotNull { (origin, chat) ->
        val id = chat.automationId
        if (id.isNullOrBlank()) return@mapNotNull GroupedChatRow(origin, chat)
        val children = runs.remove(origin to id) ?: return@mapNotNull null
        val newest = children.maxBy { it.updatedAt }
        val summary = newest.copy(
            automationName = newest.automationName?.takeIf(String::isNotBlank)
                ?: children.firstNotNullOfOrNull { it.automationName?.takeIf(String::isNotBlank) },
            phase = when {
                children.any { it.phase == "waiting" } -> "waiting"
                children.any { it.phase == "running" } -> "running"
                else -> newest.phase
            },
            queued = children.any { it.queued },
            project = newest.project.takeIf { name -> children.all { it.project == name } }
        )
        GroupedChatRow(origin, summary, children)
    }
    return GroupedChatRows(rows(priority), rows(recent))
}
