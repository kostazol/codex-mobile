package dev.codex.mobile

internal const val TIMELINE_PROJECTION_VERSION = 10
internal const val TIMELINE_WINDOW_BYTES = 64 * 1024 * 1024
internal const val HISTORY_RESPONSE_BYTES = 16 * 1024 * 1024

internal fun validateTimeline(page: TimelinePage, threadId: String, turnId: String) {
    require(page.schemaVersion == 1 && page.threadId == threadId && page.turnId == turnId) { "The PC returned events for another conversation." }
    require(page.events.size <= (if (page.grouped && page.groupId != null) 512 else 60) && page.events.map { it.id }.distinct().size == page.events.size) { "The PC returned an invalid event page." }
    require(page.olderCursor == null || page.olderCursor.length <= 4096)
    require(page.groupId == null || page.grouped && page.groupId.matches(Regex("[a-f0-9]{64}")))
    val groupKeys = page.events.mapNotNull { it.group?.key }
    require(groupKeys.distinct().size == groupKeys.size)
    require(WireJson.encodeToString(page).toByteArray(Charsets.UTF_8).size <= HISTORY_RESPONSE_BYTES) { "Events exceeded the mobile byte limit." }
    page.events.forEach { event ->
        require(event.id.isNotBlank() && event.id.length <= 1024)
        require(listOfNotNull(event.message, event.activity, event.participant, event.group).size == 1)
        require(event.foldedBy == null || page.grouped && event.foldedBy.matches(Regex("[a-f0-9]{64}")))
        when (event.kind) {
            "message" -> { require(event.message != null && event.message.role in setOf("user", "assistant", "tool")); validateMessageAttachments(event.message) }
            "activity" -> { require(event.activity != null && event.activity.kind in setOf("tool", "reasoning", "plan")); validateActivityImage(event.activity) }
            "subagent" -> require(event.participant != null && event.participant.agent.parentThreadId == threadId && event.participant.agent.id != threadId && event.participant.agent.readOnly)
            "group" -> {
                val group = requireNotNull(event.group)
                require(page.grouped && group.id == event.id && group.id.matches(Regex("[a-f0-9]{64}")))
                require(group.id != page.groupId)
                require(group.kind in setOf("work", "actions") && group.key.startsWith(if (group.kind == "work") "previous:$turnId:" else "work:$turnId:") && group.key.length <= 1280)
                require(group.count == null && group.partial || group.count != null && group.count >= 0)
                require(group.categories.size <= 4 && group.categories.distinct().size == group.categories.size && group.categories.all { it in setOf("files", "commands", "web", "tools") })
            }
            else -> throw IllegalArgumentException("The PC returned an unsupported event kind.")
        }
    }
}

/** Keep source page order. Refresh replaces overlapping IDs without moving older events. */
internal fun mergeTimelineLatest(current: TimelinePage?, latest: TimelinePage): TimelinePage? {
    if (current == null || current.events.isEmpty()) return latest
    val oldIds = current.events.map { it.id }.toSet()
    val oldGroups = current.events.mapNotNull { it.group?.key }.toSet()
    if (latest.events.isEmpty()) return if (latest.olderCursor == null) latest else null
    val firstOverlap = latest.events.firstOrNull { it.id in oldIds || it.group?.key?.let(oldGroups::contains) == true } ?: return null
    val prefix = current.events.takeWhile { it.id != firstOverlap.id && (firstOverlap.group == null || it.group?.key != firstOverlap.group.key) }
    val latestIds = latest.events.map { it.id }.toSet()
    val latestGroups = latest.events.mapNotNull { it.group?.key }.toSet()
    return latest.copy(events = prefix.filter { it.id !in latestIds && (it.group == null || it.group.key !in latestGroups) } + latest.events,
        olderCursor = current.olderCursor, truncated = current.truncated || latest.truncated)
}

/** A new root tail may be disjoint from a currently readable window. */
internal fun TimelineWindow.admitLatest(page: TimelinePage, followLatest: Boolean, reset: Boolean = false): TimelineWindow {
    val displayed = when {
        reset -> page
        latest?.revision == page.revision && !newerAvailable -> this.page ?: page
        else -> mergeTimelineLatest(this.page, page) ?: page.takeIf { followLatest }
    }
    return if (displayed == null) copy(latest = page, busy = false, current = false, newerAvailable = true, error = null, backgroundRetry = false)
    else TimelineWindow(displayed, page, current = true)
}

internal fun mergeTimelineEarlier(current: TimelinePage, older: TimelinePage): TimelinePage {
    val currentIds = current.events.map { it.id }.toSet()
    return current.copy(events = older.events.filter { it.id !in currentIds } + current.events,
        olderCursor = older.olderCursor, truncated = current.truncated || older.truncated)
}

internal fun timelineEventKey(turnId: String, eventId: String) = "event:$turnId:$eventId"

internal fun turnEvents(state: ScreenState, turnId: String): List<TimelineEvent> =
    turnEvents(state.selectedId, state.timelines, state.historyGroups, turnId)

internal fun turnEvents(threadId: String?, timelines: Map<String, TimelineWindow>, groups: Map<String, TimelineWindow>, turnId: String): List<TimelineEvent> =
    (timelines[turnId]?.page?.takeIf { it.threadId == threadId && it.turnId == turnId }?.events.orEmpty() + groups.values.mapNotNull { it.page?.takeIf { page -> page.threadId == threadId && page.turnId == turnId } }.flatMap { it.events }).distinctBy { it.id }

internal fun knownHistoryGroup(state: ScreenState, turnId: String, id: String): HistoryGroup? = turnEvents(state, turnId).firstOrNull { it.group?.id == id }?.group

/** Content-version references change only for the groups whose bodies changed.
 * Keep unchanged siblings/nested bodies instead of clearing every open group
 * whenever an active outline gets a new message. */
internal fun retainHistoryGroups(groups: Map<String, TimelineWindow>, outline: TimelinePage, previous: TimelinePage? = null): Map<String, TimelineWindow> {
    val reachable = mutableSetOf<String>(); val former = mutableSetOf<String>()
    val currentDescriptors = mutableMapOf<String, HistoryGroup>(); val formerDescriptors = mutableMapOf<String, HistoryGroup>()
    fun visit(nodes: List<TimelineEvent>, target: MutableSet<String>, descriptors: MutableMap<String, HistoryGroup>, depth: Int) {
        if (depth > 4) return
        nodes.mapNotNull { it.group }.forEach { group ->
            descriptors[group.key] = group
            if (target.add(group.id)) groups[group.id]?.page?.takeIf { it.threadId == outline.threadId && it.turnId == outline.turnId }?.let { visit(it.events, target, descriptors, depth + 1) }
        }
    }
    visit(outline.events, reachable, currentDescriptors, 0)
    previous?.let { visit(it.events, former, formerDescriptors, 0) }
    // Pending/error windows have no body to identify their turn. Invalidate
    // only references belonging to this turn; unrelated in-flight loads keep
    // their busy/error state through other turns' five-second refreshes.
    val retained = groups.filter { (id, window) -> id in reachable || id !in former && window.page?.turnId != outline.turnId }.toMutableMap()
    // A live action run keeps its source key while its content reference grows.
    // Carry already-rendered flat children as explicitly stale until refresh;
    // replacing them with an empty loading row would move the reader's anchor.
    currentDescriptors.values.filter { it.kind == "actions" && it.id !in retained }.forEach { next ->
        val old = formerDescriptors[next.key]?.takeIf { it.kind == next.kind }?.let { groups[it.id] }
        if (old?.page?.threadId == outline.threadId && old.page.turnId == outline.turnId)
            retained[next.id] = old.copy(current = false, busy = false, olderBusy = false, error = null, failedOlder = false)
    }
    return retained.mapValues { (id, window) -> if (id in reachable && window.page != null) window.copy(current = window.page.groupId == id) else window }
}
