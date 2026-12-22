package dev.codex.mobile

import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

internal const val OVERVIEW_RECENT_LIMIT = 5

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
    val recentLimit = if (prompt == null) OVERVIEW_RECENT_LIMIT else OVERVIEW_RECENT_LIMIT - 1
    return OverviewSummary(prompt, rows.take(recentLimit), projectStatus, count)
}

internal fun overviewProjectRows(state: ScreenState): List<GroupedChatRow> {
    val page = state.projectChats ?: return emptyList()
    val grouped = groupChatRows(state.serverUrl, page.priority.map { displayChatSummary(state, it) },
        page.recent.map { displayChatSummary(state, it) })
    return (grouped.priority + grouped.recent).take(3)
}

internal fun overviewProjects(state: ScreenState): List<Project> {
    val page = state.projects?.takeIf { state.projectQuery.isEmpty() }
    val known = page?.projects.orEmpty().associateBy { it.id }
    val complete = page != null && page.nextCursor == null && state.projectsError == null
    val pinned = state.pinnedProjects.mapNotNull { project ->
        known[project.id] ?: project.takeUnless { complete }
    }
    val catalog = state.catalog
    val recent = (catalog?.priority.orEmpty() + catalog?.recent.orEmpty())
        .filter { it.updatedAt > 0 }
        .sortedByDescending { it.updatedAt }
        .mapNotNull { chat ->
            val id = chat.projectId?.takeIf { it.isNotBlank() && it != PROJECTLESS_FILTER } ?: return@mapNotNull null
            known[id] ?: chat.project?.takeIf { !complete && it.isNotBlank() }?.let { Project(id, it) }
        }
    return (pinned + recent).distinctBy { it.id }
}

internal fun overviewProjectCapacity(area: Dp, rowHeight: Dp): Int {
    val heading = 48.dp
    val topPadding = 6.dp
    val rowPadding = 4.dp
    val divider = 1.dp
    val rows = (area - heading - topPadding + divider) / (rowHeight + rowPadding + divider)
    return rows.toInt().coerceAtLeast(1)
}
