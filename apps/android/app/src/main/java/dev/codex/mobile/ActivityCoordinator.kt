package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch

private const val ACTIVITY_FRESHNESS_CHECKPOINT_MS = 60 * 60 * 1000L

internal data class ActivityReadContext(val threadId: String?, val visible: Boolean, val capabilities: Capabilities?)
internal data class ActivityObservation(val page: ActivityPage? = null, val busy: Boolean = false, val current: Boolean = false,
    val error: String? = null, val detailTarget: ActivityDetailTarget? = null, val detail: ActivityDetail? = null,
    val detailBusy: Boolean = false, val detailCurrent: Boolean = false, val detailError: String? = null,
    val compatibilityIssue: DesktopCompatibilityIssue? = null, val backgroundRetry: Boolean = false,
    val sync: ActivitySync? = null)
internal interface ActivityStorage {
    fun activitySnapshot(threadId: String): ActivitySnapshot?
    suspend fun rememberActivity(threadId: String, page: ActivityPage)
}

/** Current progress and explicitly opened command details have separate lifetimes. */
internal class ActivityCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: ActivityStorage,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val context: () -> ActivityReadContext,
    private val hasDetailSource: (ActivityDetailTarget) -> Boolean,
    private val observed: (ActivityPage) -> Unit,
    private val persistLatest: suspend () -> Unit,
    private val revoked: suspend (String?) -> Unit,
    private val changed: (ActivityObservation) -> Unit
) {
    private class Owner {
        var read: Job? = null
        var poll: Job? = null
        val retry = ReadRetryBackoff()
    }
    private class DetailOwner { var read: Job? = null }
    private var owner = Owner()
    private var detailOwner = DetailOwner()
    private val cache = linkedMapOf<ActivityDetailTarget, Pair<ActivityDetail, Long>>()
    private val mutable = MutableStateFlow(ActivityObservation())
    val state = mutable.asStateFlow()
    private var view: ActivityObservation
        get() = mutable.value
        set(value) { mutable.value = value; changed(value) }

    fun restore(page: ActivityPage?) { view = view.copy(page = page, busy = false, current = false, error = null, compatibilityIssue = null, backgroundRetry = false, sync = null) }
    fun stop(except: Job? = null) {
        val prior = owner; owner = Owner()
        listOfNotNull(prior.read, prior.poll).filter { it != except }.forEach { it.cancel() }
        view = view.copy(busy = false, current = false)
    }
    fun clear(except: Job? = null) { stop(except); clearDetails(except); view = ActivityObservation() }
    fun clearDetails(except: Job? = null) { closeDetail(except); cache.clear() }
    suspend fun awaitReads() { listOfNotNull(owner.read, detailOwner.read).joinAll() }
    fun startPolling() {
        owner.poll?.cancel(); owner.poll = null; owner.retry.reset()
        if (context().capabilities?.activity != true) { view = view.copy(page = null, current = false, error = null, sync = null); return }
        val requestOwner = owner
        val job = scope.launch(start = CoroutineStart.LAZY) {
            while (requestOwner === owner && context().visible && context().threadId != null) {
                load(resetFailures = false)
                delay(5000)
            }
        }
        requestOwner.poll = job; job.start()
    }
    fun refresh() = load(resetFailures = true)
    fun onLiveUpdate() = load(resetFailures = false)
    private fun load(resetFailures: Boolean) {
        val reading = context(); val id = reading.threadId ?: return; val requestOwner = owner
        if (resetFailures) requestOwner.retry.reset()
        if (!reading.visible || requestOwner.read?.isActive == true) return
        if (reading.capabilities?.activity != true) { view = view.copy(page = null, current = false, error = null, sync = null); return }
        if (!requestOwner.retry.canRead(now())) return
        val job = scope.launch(start = CoroutineStart.LAZY) {
            val runningJob = currentCoroutineContext()[Job]
            fun current() = requestOwner === owner && context().threadId == id && requestOwner.read == runningJob && runningJob?.isActive == true
            view = view.copy(busy = true)
            try {
                val projection = storage.activitySnapshot(id)?.takeIf { it.projectionVersion == ACTIVITY_PROJECTION_VERSION }
                val response = sessions.authorized { activity(it, id, projection?.page?.revision) }
                if (!current()) return@launch
                val next = if (response.notModified) projection?.page else response.body
                if (next == null) throw ApiFailure(502, "Server returned no activity snapshot.")
                require(next.threadId == id && next.schemaVersion == 1)
                if (!response.notModified) {
                    next.items.forEach(::validateActivityImage)
                    require(next.items.size <= 20 && next.participants.size <= 20 && next.participants.all { it.agent.parentThreadId == id && it.agent.id != id && it.agent.readOnly }) { "The PC returned invalid activity participants." }
                    require(WireJson.encodeToString(next).toByteArray(Charsets.UTF_8).size <= 64 * 1024) { "Activity exceeded the mobile byte limit." }
                }
                val confirmed = view.confirmActivity(next, response.notModified, now(), System.nanoTime())
                val checkpoint = projection == null || confirmed.confirmedAt - projection.storedAt !in 0 until ACTIVITY_FRESHNESS_CHECKPOINT_MS
                val save = !response.notModified || checkpoint
                if (save) storage.rememberActivity(id, next)
                if (!current()) return@launch
                requestOwner.retry.reset()
                view = view.copy(page = next, current = true, error = null, compatibilityIssue = null, backgroundRetry = false, sync = confirmed)
                observed(next)
                if (save) persistLatest()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!current()) return@launch
                if (error is ApiFailure && error.status == 401) revoked(error.message)
                else {
                    requestOwner.retry.failed(error, now())
                    view = view.copy(current = false, error = error.message ?: "Activity could not be refreshed.",
                        backgroundRetry = !resetFailures && error.isTransientReadFailure(),
                        compatibilityIssue = desktopCompatibilityIssue(error) ?: view.compatibilityIssue)
                }
            } finally {
                if (requestOwner.read == currentCoroutineContext()[Job]) {
                    requestOwner.read = null
                    if (requestOwner === owner) view = view.copy(busy = false)
                }
            }
        }
        requestOwner.read = job; job.start()
    }
    private fun cached(target: ActivityDetailTarget) = cache[target]?.takeIf { now() - it.second in 0..60_000 }?.first
    fun openDetail(turnId: String, itemId: String) {
        val reading = context(); val id = reading.threadId ?: return
        val target = ActivityDetailTarget(id, turnId, itemId)
        if (!reading.visible || reading.capabilities == null || !hasDetailSource(target)) return
        if (view.detailTarget == target && detailOwner.read?.isActive == true) return
        closeDetail()
        view = view.copy(detailTarget = target, detail = cached(target))
        loadDetail(target)
    }
    fun retryDetail() { view.detailTarget?.let(::loadDetail) }
    fun closeDetail(except: Job? = null) {
        val prior = detailOwner; detailOwner = DetailOwner()
        if (prior.read != except) prior.read?.cancel()
        view = view.copy(detailTarget = null, detail = null, detailBusy = false, detailCurrent = false, detailError = null)
    }
    private fun loadDetail(target: ActivityDetailTarget) {
        val reading = context(); val requestOwner = detailOwner
        if (!reading.visible || reading.threadId != target.threadId || view.detailTarget != target || requestOwner.read?.isActive == true) return
        if (reading.capabilities?.activityDetails != true) { view = view.copy(detailError = "Update the PC backend to view command details.", detailCurrent = false); return }
        val cached = cached(target)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            val runningJob = currentCoroutineContext()[Job]
            fun current() = requestOwner === detailOwner && requestOwner.read == runningJob && runningJob?.isActive == true && context().threadId == target.threadId && view.detailTarget == target
            view = view.copy(detailBusy = true, detailError = null, detailCurrent = false)
            try {
                val response = sessions.authorized { activityDetail(it, target.threadId, target.turnId, target.itemId, cached?.revision) }
                if (!current()) return@launch
                val detail = response.body ?: cached ?: throw ApiFailure(502, "Server returned no command detail.")
                require(detail.schemaVersion == 1 && detail.threadId == target.threadId && detail.turnId == target.turnId && detail.itemId == target.itemId && detail.kind == "tool") { "The PC returned details for a different activity item." }
                require(WireJson.encodeToString(detail).toByteArray(Charsets.UTF_8).size <= 64 * 1024) { "Command details exceeded the mobile byte limit." }
                cache.remove(target); cache[target] = detail to now()
                while (cache.size > 4) cache.remove(cache.keys.first())
                view = view.copy(detail = detail, detailCurrent = true, detailError = null)
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!current()) return@launch
                if (error is ApiFailure && error.status == 401) revoked(error.message)
                else view = view.copy(detailCurrent = false, detailError = error.message ?: "Command details could not be loaded.")
            } finally {
                if (requestOwner.read == currentCoroutineContext()[Job]) {
                    requestOwner.read = null
                    if (requestOwner === detailOwner && view.detailTarget == target) view = view.copy(detailBusy = false)
                }
            }
        }
        requestOwner.read = job; job.start()
    }
}
