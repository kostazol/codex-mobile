package dev.codex.mobile

/** Volatile read evidence for one selection. The PC timestamps its observations,
 * the phone timestamps successful responses, including an unchanged response. */
@ConsistentCopyVisibility
data class ActivitySync internal constructor(
    val threadId: String,
    val turnId: String?,
    val confirmedAt: Long,
    val progressAt: Long?,
    val sourceAt: Long?,
    val receivedNanos: Long,
)

internal fun ActivityObservation.confirmActivity(
    next: ActivityPage, notModified: Boolean, confirmedAt: Long, receivedNanos: Long,
): ActivitySync {
    val prior = sync?.takeIf { it.threadId == next.threadId && it.turnId == next.turnId }
    val sourceAt = if (notModified) prior?.sourceAt?.let {
        statusObservationNow(it, prior.receivedNanos, receivedNanos)
    } else next.observedAt.takeIf { it in 1..253402300799999L }
    // Revision changes can be unrelated to the agent (for example a goal
    // update). The compact API timestamps observations, not the action itself.
    val changed = !notModified && when {
        next.progress != null && next.progress != page?.progress -> true
        next.items.isNotEmpty() && next.items != page?.items -> true
        next.participants.isNotEmpty() && next.participants.last().eventId != page?.participants?.lastOrNull()?.eventId -> true
        else -> prior != null && page?.phase != next.phase && next.phase == "waiting"
    }
    return ActivitySync(next.threadId, next.turnId, confirmedAt,
        if (changed) sourceAt else prior?.progressAt, sourceAt, receivedNanos)
}

internal fun ScreenState.selectedActivitySync(): ActivitySync? = activitySync?.takeIf {
    it.threadId == selectedId && activity?.threadId == selectedId && it.turnId == activity?.turnId
}

internal data class ActivityTiming(val progressAt: Long?, val elapsedMs: Long?, val receivedNanos: Long)

// Compact activity may omit tool steps. The displayed outline is retained
// across unchanged reads, whereas latest can have a newer observation time.
private fun ScreenState.lastStepSeen(live: ActivityPage): Long? {
    val id = live.turnId ?: return null
    val page = timelines[id]?.takeIf { it.current }?.page ?: return null
    if (page.threadId != live.threadId || page.turnId != id || page.groupId != null) return null
    val last = page.events.lastOrNull() ?: return null
    if (last.message?.role == "user") return null
    return page.observedAt.takeIf { it in 1..253402300799999L }
}

internal fun ScreenState.activeTiming(): ActivityTiming? {
    val live = activity?.takeIf { activityCurrent && (it.phase == "running" || it.phase == "waiting") } ?: return null
    val sync = selectedActivitySync() ?: return null
    val turn = history?.takeIf { it.threadId == live.threadId && !retainedHistory && historyError == null }
        ?.turns?.lastOrNull()?.takeIf { it.id == live.turnId && it.status == "inProgress" }
    val elapsed = sync.sourceAt?.let { now -> turn?.startedAt?.takeIf { it in 1..now }?.let { now - it } }
    val progressAt = listOfNotNull(sync.progressAt, lastStepSeen(live)).maxOrNull()
    if (elapsed == null && progressAt == null) return null
    return ActivityTiming(progressAt, elapsed, sync.receivedNanos)
}
