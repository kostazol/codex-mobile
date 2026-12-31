package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.sync.Semaphore
import kotlin.coroutines.ContinuationInterceptor

internal data class TimelineContext(val threadId: String?, val history: HistoryPage?, val activity: ActivityPage?,
    val position: HistoryPosition, val capabilities: Capabilities?, val visible: Boolean,
    val activityCurrent: Boolean = false, val activityConfirmedAt: Long? = null)
internal data class TimelineState(val timelines: Map<String, TimelineWindow> = emptyMap(), val historyGroups: Map<String, TimelineWindow> = emptyMap())

internal interface TimelineStorage {
    fun latestTimeline(threadId: String?): TimelineSnapshot?
    fun rememberTimeline(threadId: String, page: TimelinePage)
}

/** Owns event windows, lazy disclosure, admission, cancellation and retry state. */
internal class TimelineCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: TimelineStorage,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val context: () -> TimelineContext,
    private val persistLatest: suspend () -> Unit,
    private val revoked: suspend (String?) -> Unit,
    private val changed: (TimelineState) -> Unit,
    computationDispatcher: CoroutineDispatcher = scope.coroutineContext[ContinuationInterceptor] as? CoroutineDispatcher
        ?: MobileExecution().computation
) {
    private val computation = ReadingComputation(computationDispatcher)
    private class Owner {
        val timelineJobs = mutableMapOf<String, Job>()
        val groupJobs = mutableMapOf<String, Job>()
        val groupSlots = Semaphore(2)
        val retries = mutableMapOf<String, ReadRetryBackoff>()
        var poll: Job? = null
    }
    private var owner = Owner()
    private val mutable = MutableStateFlow(TimelineState())
    val state = mutable.asStateFlow()
    private var view: TimelineState
        get() = mutable.value
        set(value) { mutable.value = value; changed(value) }

    private fun current(request: Owner, id: String) = request === owner && context().visible && context().threadId == id
    private fun replaceOwner(except: Job? = null) {
        val prior = owner; owner = Owner()
        (prior.timelineJobs.values + prior.groupJobs.values + listOfNotNull(prior.poll)).filter { it != except }.forEach { it.cancel() }
    }
    fun stop(except: Job? = null) {
        replaceOwner(except)
        view = view.copy(timelines = view.timelines.mapValues { (_, window) -> window.copy(busy = false, olderBusy = false, current = false) },
            historyGroups = view.historyGroups.mapValues { (_, window) -> window.copy(busy = false, olderBusy = false, current = false) })
    }
    fun clear(except: Job? = null) { replaceOwner(except); view = TimelineState() }
    fun restore(timelines: Map<String, TimelineWindow>, groups: Map<String, TimelineWindow>) {
        replaceOwner(); view = TimelineState(timelines, groups)
    }
    suspend fun awaitCurrentReads() { (owner.timelineJobs.values + owner.groupJobs.values).toList().joinAll() }
    /** Recompute concurrent admissions from their new snapshot; publish only on the owner dispatcher. */
    private suspend fun <T> computeStable(selected: () -> Boolean,
        calculate: ReadingComputation.(TimelineState, TimelineContext) -> T): T {
        while (true) {
            if (!selected()) throw CancellationException("Reading owner changed.")
            val before = view
            val reading = context()
            val result = try { Result.success(computation.calculate { calculate(before, reading) }) }
                catch (cancelled: CancellationException) { throw cancelled }
                catch (error: Exception) { Result.failure(error) }
            if (!selected()) throw CancellationException("Reading owner changed.")
            val current = context()
            if (view === before && current.history === reading.history && current.position == reading.position) return result.getOrThrow()
        }
    }
    suspend fun windowBytes(): Int {
        val requestOwner = owner
        val id = context().threadId
        return computeStable({ requestOwner === owner && context().threadId == id }) { windows, _ ->
            (windows.timelines.values + windows.historyGroups.values).sumOf { it.page?.let { page -> bytes(page) } ?: 0 }
        }
    }
    private fun knownGroup(turnId: String, id: String): HistoryGroup? =
        turnEvents(context().threadId, view.timelines, view.historyGroups, turnId).firstOrNull { it.group?.id == id }?.group

    private fun containsReadingAnchor(windows: TimelineState, turnId: String, position: HistoryPosition): Boolean {
        val anchor = position.anchorKey ?: return false
        val expanded = position.expandedWork.toSet()
        fun contains(events: List<TimelineEvent>, visited: Set<String>): Boolean = events.any { event ->
            val group = event.group
            anchor == timelineEventKey(turnId, event.id) || anchor == group?.key ||
                anchor == "work:$turnId:${event.id}" || anchor == "previous:$turnId:${event.id}" ||
                group != null && group.key in expanded && group.id !in visited && visited.size < 4 &&
                (anchor == "group-controls:${group.id}" || contains(windows.historyGroups[group.id]?.page?.events.orEmpty(), visited + group.id))
        }
        return contains(windows.timelines[turnId]?.page?.events.orEmpty(), emptySet())
    }

    private fun admitLatestRoot(windows: TimelineState, turnId: String, page: TimelinePage, position: HistoryPosition,
                                reset: Boolean = false, keepBusy: Boolean = false): TimelineState {
        val previous = windows.timelines[turnId] ?: TimelineWindow()
        val admitted = previous.admitLatest(page, position.followLatest, reset)
        val groups = when {
            admitted.newerAvailable -> windows.historyGroups.mapValues { (_, body) ->
                if (body.page?.turnId == turnId) body.copy(current = false) else body
            }
            admitted.page?.grouped == true && (previous.latest?.revision != page.revision || previous.newerAvailable || reset) ->
                retainHistoryGroups(windows.historyGroups, admitted.page, previous.page)
            else -> windows.historyGroups.mapValues { (id, body) ->
                if (body.page?.turnId == turnId) body.copy(current = body.page.groupId == id) else body
            }
        }
        val next = if (keepBusy) admitted.copy(busy = previous.busy, olderBusy = previous.olderBusy) else admitted
        val candidate = windows.copy(timelines = windows.timelines + (turnId to next), historyGroups = groups)
        if (reset || position.followLatest || admitted.newerAvailable || !containsReadingAnchor(windows, turnId, position) ||
            containsReadingAnchor(candidate, turnId, position)) return candidate
        // A completed outline may regroup formerly visible actions even when a
        // user message overlaps. A closed replacement must not hide the reader.
        val retained = previous.copy(latest = page, current = false, newerAvailable = true,
            busy = keepBusy && previous.busy, olderBusy = keepBusy && previous.olderBusy, error = null, backgroundRetry = false)
        return windows.copy(timelines = windows.timelines + (turnId to retained), historyGroups = windows.historyGroups.mapValues { (_, body) ->
            if (body.page?.turnId == turnId) body.copy(current = false) else body
        })
    }

    fun startPolling() {
        val requestOwner = owner
        requestOwner.retries.clear()
        if (context().capabilities?.timeline != true || requestOwner.poll?.isActive == true) return
        requestOwner.poll = scope.launch {
            while (requestOwner === owner && context().visible && context().capabilities?.timeline == true) {
                val reading = context()
                val turnId = reading.activity?.takeIf { it.threadId == reading.threadId }?.turnId ?: reading.history?.turns?.lastOrNull()?.id ?: view.timelines.values.lastOrNull()?.page?.turnId
                val status = reading.history?.turns?.find { it.id == turnId }?.status
                // A just-started turn can be confirmed by the independent activity
                // observer before the heavier history metadata window arrives.
                val unlistedLive = status == null && reading.activityCurrent && reading.activity?.let {
                    it.threadId == reading.threadId && it.turnId == turnId && it.phase in setOf("running", "waiting")
                } == true && reading.activityConfirmedAt?.let { now() - it in 0L..15_000L } == true
                if (turnId != null && (status != null && status != "completed" || unlistedLive))
                    loadTimeline(turnId, older = false, reset = false, explicit = false)
                delay(5000)
            }
        }
    }
    fun restoredTimelines(id: String?, history: HistoryPage?): Map<String, TimelineWindow> {
        val snapshot = storage.latestTimeline(id)
        val old = snapshot?.let { value -> mapOf(value.page.turnId to TimelineWindow(value.page, value.page.takeIf { value.projectionVersion == TIMELINE_PROJECTION_VERSION })) }.orEmpty()
        val outlines = history?.turns.orEmpty().mapNotNull { turn -> turn.outline?.let { turn.id to TimelineWindow(it, it) } }.toMap()
        return old + outlines
    }

    private suspend fun recoverEarlierTimeline(id: String, turnId: String, previous: TimelinePage,
                                               selected: () -> Boolean): Pair<TimelinePage, TimelinePage> {
        suspend fun read(cursor: String?): TimelinePage {
            if (!selected()) throw CancellationException("Reading owner changed.")
            val page = sessions.authorized { timeline(it, id, turnId, cursor) }.body
                ?: throw ApiFailure(502, "The PC returned no event page.")
            if (!selected()) throw CancellationException("Reading owner changed.")
            computation.calculate { validateTimeline(page, id, turnId) }
            return page
        }
        val latest = read(null)
        val anchor = previous.events.firstOrNull()
        fun anchorIndex(page: TimelinePage) = if (anchor == null) 1 else page.events.indexOfFirst {
            it.id == anchor.id || anchor.group != null && it.group?.key == anchor.group.key
        }
        var merged = latest
        val seen = mutableSetOf<String>()
        while (anchorIndex(merged) <= 0) {
            val cursor = merged.olderCursor ?: break
            if (!seen.add(cursor) || seen.size > 2000) throw ApiFailure(502, "The PC returned a repeated history window.")
            val older = read(cursor)
            merged = computation.calculate {
                val next = mergeTimelineEarlier(merged, older)
                if (bytes(next) > TIMELINE_WINDOW_BYTES || next.events.size > 2000)
                    throw ApiFailure(413, "This reading window is full. Reload latest events or reopen the conversation.")
                next
            }
        }
        if (anchorIndex(merged) < 0) throw ApiFailure(409, "This history changed. Reload latest events to continue.", code = "group_changed")
        return latest to merged
    }

    fun loadTimeline(turnId: String, older: Boolean, reset: Boolean, explicit: Boolean) {
        val id = context().threadId ?: return
        val requestOwner = owner
        if (!context().visible || context().capabilities?.timeline != true || requestOwner.timelineJobs[turnId]?.isActive == true) return
        if (context().history?.turns?.none { it.id == turnId } != false && context().activity?.turnId != turnId && view.timelines[turnId]?.page?.threadId != id) return
        val window = view.timelines[turnId] ?: TimelineWindow()
        val cursor = if (older) window.page?.olderCursor ?: return else null
        val retry = requestOwner.retries.getOrPut(turnId) { ReadRetryBackoff() }
        if (explicit) retry.reset()
        if (!retry.canRead(now())) return
        if (requestOwner.timelineJobs.values.count { it.isActive } >= 2) return
        fun stillSelected() = current(requestOwner, id)
        fun update(next: TimelineWindow) { view = view.copy(timelines = view.timelines + (turnId to next)) }
        val job = scope.launch(start = CoroutineStart.LAZY) {
            update(window.copy(busy = !older, olderBusy = older, error = window.error.takeIf { !explicit && !older }))
            try {
                val cached = window.latest.takeUnless { reset || older }
                var recovered: TimelinePage? = null
                val page = try {
                    val response = sessions.authorized { timeline(it, id, turnId, cursor, cached?.revision) }
                    response.body ?: cached ?: throw ApiFailure(502, "The PC returned no event page.")
                } catch (failure: ApiFailure) {
                    if (!older || failure.code != "group_changed" || window.page == null) throw failure
                    val (fresh, expanded) = recoverEarlierTimeline(id, turnId, window.page, ::stillSelected)
                    recovered = expanded
                    fresh
                }
                if (!stillSelected()) return@launch
                val recoveredPage = recovered
                val admitted = computeStable(::stillSelected) { windows, reading ->
                    val current = windows.timelines[turnId] ?: window
                    // A metadata outline may arrive while the independent root read is pending.
                    // Keep the installed root if that read conflicts with the newly known revision.
                    if (!older && current.latest?.revision != window.latest?.revision &&
                        current.latest?.revision != page.revision) return@computeStable null
                    validateTimeline(page, id, turnId)
                    val next = if (!older) admitLatestRoot(windows, turnId, page, reading.position, reset)
                    else if (recoveredPage != null) {
                        val groups = if (recoveredPage.grouped) retainHistoryGroups(windows.historyGroups, recoveredPage, current.page) else windows.historyGroups
                        windows.copy(timelines = windows.timelines + (turnId to TimelineWindow(recoveredPage, page, current = true)), historyGroups = groups)
                    } else {
                        val merged = mergeTimelineEarlier(current.page ?: throw ApiFailure(409, "Reload this turn's events."), page)
                        windows.copy(timelines = windows.timelines + (turnId to current.copy(page = merged, busy = false, olderBusy = false, error = null, failedOlder = false, backgroundRetry = false)))
                    }
                    val all = next.timelines.values.mapNotNull { it.page }
                    val size = all.sumOf { bytes(it) } + next.historyGroups.values.sumOf { it.page?.let { body -> bytes(body) } ?: 0 } + (reading.history?.let { bytes(it) } ?: 0)
                    if (size > TIMELINE_WINDOW_BYTES || all.sumOf { it.events.size } > 2000) throw ApiFailure(413, "This reading window is full. Reload latest events or reopen the conversation.")
                    next
                } ?: return@launch
                view = admitted
                retry.reset()
                val reading = context()
                val latestTurn = reading.history?.turns?.lastOrNull()?.id ?: if (reading.history == null) storage.latestTimeline(id)?.page?.turnId else null
                if ((!older || recovered != null) && latestTurn == turnId) {
                    storage.rememberTimeline(id, page)
                    persistLatest()
                }
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!stillSelected()) return@launch
                if (error is ApiFailure && error.status == 401) revoked(error.message)
                else {
                    retry.failed(error, now())
                    val previous = view.timelines[turnId] ?: window
                    update(previous.copy(current = false, error = error.message ?: "Events could not be loaded.", failedOlder = older,
                        newerAvailable = previous.newerAvailable || older && error is ApiFailure && error.code == "group_changed",
                        backgroundRetry = !explicit && !older && error.isTransientReadFailure()))
                }
            } finally {
                if (stillSelected()) {
                    update((view.timelines[turnId] ?: window).copy(busy = false, olderBusy = false))
                }
                if (requestOwner.timelineJobs[turnId] == kotlin.coroutines.coroutineContext[Job]) requestOwner.timelineJobs.remove(turnId)
            }
        }
        requestOwner.timelineJobs[turnId] = job
        job.start()
    }
    fun loadHistoryGroup(turnId: String, group: HistoryGroup, older: Boolean = false, retry: Boolean = false) {
        val id = context().threadId ?: return
        val requestOwner = owner
        if (!context().visible || context().capabilities?.timeline != true || requestOwner.groupJobs[group.id]?.isActive == true || knownGroup(turnId, group.id) == null) return
        val window = view.historyGroups[group.id] ?: TimelineWindow()
        if (!older && !retry && (window.page != null && window.current || window.error != null)) return
        if (older && window.page?.groupId != group.id) { loadHistoryGroup(turnId, group, retry = true); return }
        val cursor = if (older) window.page?.olderCursor ?: return else null
        fun selected() = current(requestOwner, id) && knownGroup(turnId, group.id) != null
        fun update(next: TimelineWindow) { view = view.copy(historyGroups = view.historyGroups + (group.id to next)) }
        val job = scope.launch(start = CoroutineStart.LAZY) {
            update(window.copy(busy = !older, olderBusy = older, error = null))
            try {
                requestOwner.groupSlots.acquire()
                val page = try {
                    if (!selected()) return@launch
                    sessions.authorized { this.historyGroup(it, id, turnId, group.id, cursor) }.body ?: throw ApiFailure(502, "The PC returned no history group.")
                }
                    finally { requestOwner.groupSlots.release() }
                if (!selected()) return@launch
                view = computeStable(::selected) { windows, reading ->
                    validateTimeline(page, id, turnId); require(page.grouped && page.groupId == group.id)
                    val current = windows.historyGroups[group.id] ?: window
                    val merged = if (older) mergeTimelineEarlier(current.page ?: throw ApiFailure(409, "Reload this history group."), page)
                        else if (page.olderCursor != null) mergeTimelineLatest(current.page, page)?.copy(olderCursor = page.olderCursor) ?: page else page
                    val next = windows.historyGroups + (group.id to TimelineWindow(merged, page, current = true))
                    val size = (reading.history?.let { bytes(it) } ?: 0) +
                        (windows.timelines.values + next.values).sumOf { it.page?.let { body -> bytes(body) } ?: 0 }
                    if (size > TIMELINE_WINDOW_BYTES || next.values.sumOf { it.page?.events?.size ?: 0 } > 2000) throw ApiFailure(413, "This reading window is full. Collapse work and reopen the conversation to start a new window.")
                    windows.copy(historyGroups = next)
                }
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!selected()) return@launch
                if (error is ApiFailure && error.status == 401) revoked(error.message)
                else {
                    update((view.historyGroups[group.id] ?: window).copy(error = error.message ?: "This history group could not be loaded.", failedOlder = older))
                    if (error is ApiFailure && error.status in setOf(404, 409)) loadTimeline(turnId, older = false, reset = false, explicit = true)
                }
            } finally {
                if (selected()) update((view.historyGroups[group.id] ?: window).copy(busy = false, olderBusy = false))
                if (requestOwner.groupJobs[group.id] == kotlin.coroutines.coroutineContext[Job]) requestOwner.groupJobs.remove(group.id)
            }
        }
        requestOwner.groupJobs[group.id] = job
        job.start()
    }
    suspend fun installHistoryOutlines(page: HistoryPage) {
        if (page.turns.none { it.outline != null }) return
        val requestOwner = owner
        view = computeStable({ current(requestOwner, page.threadId) }) { windows, reading ->
            var admitted = windows
            for (turn in page.turns) {
                val outline = turn.outline ?: continue
                validateTimeline(outline, page.threadId, turn.id); require(outline.grouped && outline.groupId == null)
                admitted = admitLatestRoot(admitted, turn.id, outline, reading.position, keepBusy = true)
            }
            val size = bytes(page) + (admitted.timelines.values + admitted.historyGroups.values).sumOf { it.page?.let { body -> bytes(body) } ?: 0 }
            if (size > TIMELINE_WINDOW_BYTES) throw ApiFailure(413, "This reading window is full. Reopen the conversation to return to recent work.")
            admitted
        }
    }
}
