package dev.codex.mobile

/** Volatile parent/branch reading windows; no credentials or navigation mutation. */
internal class RetainedHistoryWindows {
    private val history = linkedMapOf<String, HistoryPage>()
    private val timelines = linkedMapOf<String, Map<String, TimelineWindow>>()
    fun clear() { history.clear(); timelines.clear() }
    fun forget(threadId: String) { history.remove(threadId); timelines.remove(threadId) }
    fun retainOnly(threadIds: Set<String>) { history.keys.retainAll(threadIds); timelines.keys.retainAll(threadIds) }
    fun takeHistory(threadId: String) = history.remove(threadId)
    fun takeTimelines(threadId: String?) = threadId?.let { timelines.remove(it) }
    private fun bytes(page: HistoryPage) = WireJson.encodeToString(page).toByteArray(Charsets.UTF_8).size
    private fun bytes(windows: Collection<TimelineWindow>) = windows.sumOf { it.page?.let { page -> WireJson.encodeToString(page).toByteArray(Charsets.UTF_8).size } ?: 0 }
    private fun joined(events: Map<String, TimelineWindow>, groups: Map<String, TimelineWindow>) = events + groups.mapKeys { "group:${it.key}" }
    fun rememberChild(threadId: String, page: HistoryPage, events: Map<String, TimelineWindow>, groups: Map<String, TimelineWindow>): Boolean {
        val windows = joined(events, groups)
        val currentBytes = bytes(page) + bytes(windows.values)
        val retainedBytes = history.values.sumOf(::bytes) + bytes(timelines.values.flatMap { it.values })
        if (currentBytes > 2 * 1024 * 1024 || retainedBytes + currentBytes > 8 * 1024 * 1024) return false
        history[threadId] = page; timelines[threadId] = windows
        return true
    }
    fun rememberBranch(threadId: String, page: HistoryPage?, events: Map<String, TimelineWindow>, groups: Map<String, TimelineWindow>) {
        if (page != null) history[threadId] = page
        timelines[threadId] = joined(events, groups)
    }
}
