package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlin.coroutines.ContinuationInterceptor
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.isActive
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch

internal data class HistoryReadContext(val threadId: String?, val page: HistoryPage?, val isSubagent: Boolean)
internal interface HistoryStorage {
    fun historySnapshot(threadId: String): Snapshot?
    suspend fun rememberHistory(threadId: String, page: HistoryPage)
    fun forgetHistory(threadId: String)
}
/** Presentation consumes transitions; global storage/connection errors stay separate. */
internal interface HistoryReadUpdates {
    fun loading(older: Boolean)
    fun loaded(page: HistoryPage, older: Boolean)
    suspend fun failed(error: Exception, older: Boolean)
    suspend fun missing(threadId: String)
    fun stopped()
}

/** Owns latest/earlier requests and coalescing, without owning application routes. */
internal class HistoryCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: HistoryStorage,
    private val timeline: TimelineCoordinator,
    private val scope: CoroutineScope,
    private val context: () -> HistoryReadContext,
    private val persistLatest: suspend () -> Unit,
    private val updates: HistoryReadUpdates,
    private val computationDispatcher: CoroutineDispatcher = scope.coroutineContext[ContinuationInterceptor] as? CoroutineDispatcher ?: Dispatchers.Default
) {
    private inner class Owner {
        val lifetime = SupervisorJob(scope.coroutineContext[Job])
        var latest: Deferred<Unit>? = null
        var earlier: Job? = null
        var requestedLatest: Job? = null
    }
    private var owner = Owner()
    private fun owns(request: Owner, id: String) = request === owner && context().threadId == id
    private suspend fun ownsLatest(request: Owner, id: String) = owns(request, id) && request.latest == currentCoroutineContext()[Job] && currentCoroutineContext().isActive
    fun cancelLatest() {
        val prior = owner.latest; owner.latest = null; prior?.cancel()
    }
    fun stop(except: Job? = null) {
        val prior = owner; owner = Owner()
        listOfNotNull(prior.latest, prior.earlier, prior.requestedLatest).distinct().filter { it != except }.forEach { it.cancel() }
        prior.lifetime.complete()
        updates.stopped()
    }
    suspend fun awaitCurrentReads() { listOfNotNull(owner.latest, owner.earlier, owner.requestedLatest).distinct().joinAll() }

    suspend fun refresh(reset: Boolean) {
        val id = context().threadId ?: return
        val requestOwner = owner
        val job = requestOwner.latest?.takeIf { it.isActive } ?: scope.async<Unit>(requestOwner.lifetime, start = CoroutineStart.LAZY) {
            val storedSnapshot = storage.historySnapshot(id); val snapshot = storedSnapshot?.page
            updates.loading(false)
            try {
                val revision = snapshot?.revision.takeIf { storedSnapshot?.projectionVersion == HISTORY_PROJECTION_VERSION }
                val response = sessions.authorized { history(it, id, revision = revision) }
                if (!ownsLatest(requestOwner, id)) throw CancellationException("History owner changed.")
                val latest = response.body ?: snapshot.takeIf { storedSnapshot?.projectionVersion == HISTORY_PROJECTION_VERSION } ?: throw ApiFailure(502, "Server returned no current history snapshot.")
                require(latest.schemaVersion == 1 && latest.threadId == id)
                latest.turns.flatMap { it.messages }.forEach(::validateMessageAttachments)
                latest.turns.flatMap { it.activity }.forEach(::validateActivityImage)
                timeline.installHistoryOutlines(latest)
                if (!ownsLatest(requestOwner, id)) throw CancellationException("History owner changed.")
                storage.rememberHistory(id, latest)
                if (!ownsLatest(requestOwner, id)) throw CancellationException("History owner changed.")
                val merged = mergeLatest(context().page, latest, reset)
                updates.loaded(merged, false)
                latest.turns.lastOrNull()?.id?.takeIf { timeline.state.value.timelines[it]?.latest == null }?.let { timeline.loadTimeline(it, older = false, reset = false, explicit = false) }
                persistLatest()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!ownsLatest(requestOwner, id)) throw CancellationException("History owner changed.")
                if (error is ApiFailure && error.status == 404 && context().isSubagent) {
                    val unavailable = ApiFailure(404, "This agent conversation is no longer available. Return to its parent conversation.")
                    updates.failed(unavailable, false); throw unavailable
                }
                if (error is ApiFailure && error.status == 404) {
                    storage.forgetHistory(id); updates.missing(id); persistLatest(); return@async
                }
                updates.failed(error, false)
                // A revocation callback retires this owner. Its old caller must
                // not handle the same error again against a new connection.
                if (!ownsLatest(requestOwner, id)) throw CancellationException("History owner changed.")
                throw error
            } finally {
                if (requestOwner.latest == currentCoroutineContext()[Job]) requestOwner.latest = null
            }
        }.also { requestOwner.latest = it; it.start() }
        try { job.await() }
        catch (error: CancellationException) {
            if (requestOwner === owner && !currentCoroutineContext().isActive) job.cancel()
            throw error
        }
    }

    fun requestLatest(reset: Boolean = false) {
        val requestOwner = owner
        if (requestOwner.requestedLatest?.isActive == true) return
        val job = scope.launch(requestOwner.lifetime, start = CoroutineStart.LAZY) {
            try { refresh(reset) }
            catch (error: CancellationException) { throw error }
            catch (_: Exception) { /* The shared read already reported its error. */ }
            finally { if (requestOwner.requestedLatest == currentCoroutineContext()[Job]) requestOwner.requestedLatest = null }
        }
        requestOwner.requestedLatest = job; job.start()
    }

    fun earlier() {
        val requestOwner = owner
        if (requestOwner.earlier?.isActive == true) return
        val reading = context(); val current = reading.page ?: return; val cursor = current.nextCursor ?: return
        val id = reading.threadId ?: return
        if (current.threadId != id) return
        val job = scope.launch(requestOwner.lifetime, start = CoroutineStart.LAZY) {
            updates.loading(true)
            try {
                val older = sessions.authorized { history(it, id, cursor) }.body ?: throw ApiFailure(502, "Server returned no earlier history snapshot.")
                if (!owns(requestOwner, id)) return@launch
                require(older.schemaVersion == 1 && older.threadId == id)
                older.turns.flatMap { it.messages }.forEach(::validateMessageAttachments)
                older.turns.flatMap { it.activity }.forEach(::validateActivityImage)
                timeline.installHistoryOutlines(older)
                if (!owns(requestOwner, id)) return@launch
                while (true) {
                    val base = context().page ?: current
                    val merged = mergeOlder(base, older)
                    val historyBytes = withContext(computationDispatcher) { WireJson.encodeToString(merged).toByteArray().size }
                    val windowBytes = timeline.windowBytes()
                    if (!owns(requestOwner, id)) return@launch
                    if ((context().page ?: current) !== base) continue
                    if (historyBytes + windowBytes > TIMELINE_WINDOW_BYTES) throw ApiFailure(413, "This reading window is full. Reopen the chat to return to recent work.")
                    updates.loaded(merged, true)
                    break
                }
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (owns(requestOwner, id)) updates.failed(error, true)
            } finally {
                if (requestOwner.earlier == currentCoroutineContext()[Job]) requestOwner.earlier = null
            }
        }
        requestOwner.earlier = job; job.start()
    }
}
