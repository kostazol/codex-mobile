package dev.codex.mobile

internal data class OverviewSummary(
    val prompt: Chat?,
    val recent: List<GroupedChatRow>,
    val projectStatus: Map<String, Chat>,
    val activeCount: Int?
)

// Match by the Bridge's explicit project ID. Display names can repeat across directories.
internal fun overviewSummary(state: ScreenState, others: List<CrossServerActiveSource>): OverviewSummary {
    val page = state.catalog
    val current = page != null && state.catalogCurrent && state.listError == null
    val priority = page?.priority.orEmpty().map { displayChatSummary(state, it) }
    val recent = page?.recent.orEmpty().map { displayChatSummary(state, it) }
    val chats = (priority + recent).distinctBy { it.id }
    val active = if (!current) emptyList() else chats.filter {
        it.phase == "waiting" || it.phase == "running" || it.queued
    }.sortedBy { when (it.phase) { "waiting" -> 0; "running" -> 1; else -> 2 } }
    val prompt = active.firstOrNull { it.phase == "waiting" && it.automationId.isNullOrBlank() }
    // A scheduled task stays one expandable row, including when a run needs attention.
    val grouped = groupChatRows(state.serverUrl, priority, recent)
    val rows = (grouped.priority + grouped.recent).filterNot { it.chat.id == prompt?.id }
    val projectStatus = active.mapNotNull { chat -> chat.projectId?.let { it to chat } }
        .distinctBy { it.first }.toMap()
    val count = if (current && others.all { it.status == CrossServerActiveStatus.Available })
        active.size + quickServerChatRows(others, recentLimit = 0).active.size else null
    return OverviewSummary(prompt, rows.take(4), projectStatus, count)
}

internal fun overviewProjectRows(state: ScreenState): List<GroupedChatRow> {
    val page = state.projectChats ?: return emptyList()
    val grouped = groupChatRows(state.serverUrl, page.priority.map { displayChatSummary(state, it) },
        page.recent.map { displayChatSummary(state, it) })
    return (grouped.priority + grouped.recent).take(3)
}
