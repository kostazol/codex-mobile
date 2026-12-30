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
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeout

internal data class HistoryReadContext(val threadId: String?, val page: HistoryPage?, val isSubagent: Boolean,
    val activeTurnId: String? = null, val position: HistoryPosition = HistoryPosition())
internal interface HistoryStorage {
    fun historySnapshot(threadId: String): Snapshot?
    suspend fun rememberHistory(threadId: String, page: HistoryPage)
    fun forgetHistory(threadId: String)
}
/** Presentation consumes transitions; global storage/connection errors stay separate. */
internal interface HistoryReadUpdates {
    fun loading(older: Boolean)
    fun loaded(page: HistoryPage, older: Boolean)
    fun promptLocated(page: HistoryPage, target: LatestPromptTarget, newerAvailable: Boolean) {
        loaded(page, true)
        if (newerAvailable) newerMetadataAvailable()
    }
    fun newerMetadataAvailable() {}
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
        var prompt: Deferred<LatestPromptTarget?>? = null
        var promptRequest: HistorySeek? = null
        var extendedHistory = false
    }
    private var owner = Owner()
    private fun owns(request: Owner, id: String) = request === owner && context().threadId == id
    private suspend fun ownsLatest(request: Owner, id: String) = owns(request, id) && request.latest == currentCoroutineContext()[Job] && currentCoroutineContext().isActive
    fun cancelLatest() {
        val prior = owner.latest; owner.latest = null; prior?.cancel()
        owner.prompt?.cancel()
    }
    fun stop(except: Job? = null) {
        val prior = owner; owner = Owner()
        listOfNotNull(prior.latest, prior.earlier, prior.requestedLatest, prior.prompt).distinct().filter { it != except }.forEach { it.cancel() }
        prior.lifetime.complete()
        updates.stopped()
    }
    suspend fun awaitCurrentReads() { listOfNotNull(owner.latest, owner.earlier, owner.requestedLatest).distinct().joinAll() }

    private fun mergeLatestWindow(current: HistoryPage?, latest: HistoryPage, reset: Boolean, extended: Boolean): HistoryPage {
        if (reset || current == null || current.threadId != latest.threadId) return latest
        val latestIds = latest.turns.map { it.id }.toSet()
        if (current.turns.none { it.id in latestIds }) return latest
        if (!extended) return mergeLatest(current, latest, reset)
        // A byte-limited latest page can contain fewer than ten turns. A
        // successfully traversed earlier cursor, not the turn count, proves
        // that this reading window already includes earlier metadata.
        val prefix = current.turns.takeWhile { it.id !in latestIds }
        return latest.copy(turns = prefix + latest.turns, nextCursor = if (prefix.isEmpty()) latest.nextCursor else current.nextCursor)
    }

    suspend fun refresh(reset: Boolean) {
        val id = context().threadId ?: return
        val requestOwner = owner
        if (requestOwner.prompt?.isActive == true) return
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
                val reading = context()
                val latestIds = latest.turns.map { it.id }.toSet()
                val readingAway = !reading.position.followLatest && reading.position.anchorKey != null
                if (!reset && readingAway && latestIds.isNotEmpty() && reading.page?.turns?.let { turns -> turns.isNotEmpty() && turns.none { it.id in latestIds } } == true) {
                    // The new metadata tail has no proven adjacency to the displayed turns.
                    // Keep the reading window until the user explicitly selects latest.
                    storage.rememberHistory(id, latest)
                    if (!ownsLatest(requestOwner, id)) throw CancellationException("History owner changed.")
                    if (!context().position.followLatest) {
                        updates.newerMetadataAvailable()
                        persistLatest()
                        return@async
                    }
                }
                timeline.installHistoryOutlines(latest)
                if (!ownsLatest(requestOwner, id)) throw CancellationException("History owner changed.")
                storage.rememberHistory(id, latest)
                if (!ownsLatest(requestOwner, id)) throw CancellationException("History owner changed.")
                val position = context().position
                val merged = mergeLatestWindow(context().page, latest, reset, requestOwner.extendedHistory || !position.followLatest && position.anchorKey != null)
                if (reset) requestOwner.extendedHistory = false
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
            try {
                if (reset) requestOwner.latest?.join()
                if (requestOwner === owner) refresh(reset)
            }
            catch (error: CancellationException) { throw error }
            catch (_: Exception) { /* The shared read already reported its error. */ }
            finally { if (requestOwner.requestedLatest == currentCoroutineContext()[Job]) requestOwner.requestedLatest = null }
        }
        requestOwner.requestedLatest = job; job.start()
    }

    fun earlier() {
        val requestOwner = owner
        if (requestOwner.earlier?.isActive == true || requestOwner.prompt?.isActive == true) return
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
                    requestOwner.extendedHistory = true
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

    suspend fun seekLatestPrompt(): LatestPromptTarget? = seekHistoryTarget(HistorySeek())

    /** A navigator page belongs to its caller, not to the displayed timeline.
     * Closing the list cancels the read, without replacing the reading window. */
    suspend fun myMessages(cursor: MyMessagesCursor): MyMessagesPage {
        val requestOwner = owner
        val id = context().threadId ?: throw CancellationException("No selected chat.")
        val verifySession = sessions.captureOwner()
        try {
            return withTimeout(PROMPT_SEARCH_TIMEOUT_MS) {
                val request = currentCoroutineContext()
                fun verify() {
                    request.ensureActive()
                    verifySession()
                    if (!owns(requestOwner, id)) throw CancellationException("History owner changed.")
                }
                PromptPageReader(sessions, ReadingComputation(computationDispatcher), id, ::verify).myMessages(cursor)
            }
        } catch (_: TimeoutCancellationException) {
            currentCoroutineContext().ensureActive()
            throw ApiFailure(408, "The request list timed out.", code = "latest_prompt_timeout")
        } catch (failure: ApiFailure) {
            if (failure.status == 401 && owns(requestOwner, id)) updates.failed(failure, false)
            throw failure
        }
    }

    suspend fun seekHistoryTarget(request: HistorySeek): LatestPromptTarget? {
        val id = context().threadId ?: return null
        val requestOwner = owner
        if (requestOwner.promptRequest != request) requestOwner.prompt?.cancel()
        val job = requestOwner.prompt?.takeIf { it.isActive } ?: scope.async<LatestPromptTarget?>(requestOwner.lifetime, start = CoroutineStart.LAZY) {
            val running = currentCoroutineContext()[Job]
            val verifySession = sessions.captureOwner()
            fun verify() {
                verifySession()
                if (!owns(requestOwner, id) || requestOwner.prompt != running || running?.isActive != true)
                    throw CancellationException("History owner changed.")
            }
            try {
                val found = try {
                    withTimeout(PROMPT_SEARCH_TIMEOUT_MS) {
                        listOfNotNull(requestOwner.latest, requestOwner.earlier).joinAll()
                        verify()
                        LatestPromptFinder(sessions, ReadingComputation(computationDispatcher)).find(id, { context().activeTurnId }, ::verify, request)
                    }
                } catch (_: TimeoutCancellationException) {
                    currentCoroutineContext().ensureActive()
                    throw ApiFailure(408, "The search for the last request timed out.", code = "latest_prompt_timeout")
                }
                    ?: return@async null
                storage.rememberHistory(id, found.latestHistory)
                verify()
                if (context().activeTurnId?.let { active -> found.latestHistory.turns.none { it.id == active } } == true)
                    throw ApiFailure(409, "The latest turn changed. Try again.", code = "latest_prompt_changed")
                val previous = timeline.state.value
                var groups = previous.historyGroups.filterValues { it.page?.turnId?.let(found.timelines::containsKey) == true }
                for ((turnId, window) in found.timelines) window.page?.let { page ->
                    groups = retainHistoryGroups(groups, page, previous.timelines[turnId]?.page)
                }
                ReadingComputation(computationDispatcher).calculate {
                    val pages = (found.timelines.values + groups.values).mapNotNull { it.page }
                    if (bytes(found.history) + pages.sumOf { bytes(it) } > TIMELINE_WINDOW_BYTES || pages.sumOf { it.events.size } > 2000)
                        throw ApiFailure(413, "The reading window is full. The last request could not be located.", code = "latest_prompt_window_full")
                }
                verify()
                timeline.restore(found.timelines, groups.mapValues { (_, body) -> body.copy(busy = false, olderBusy = false) })
                requestOwner.extendedHistory = found.history !== found.latestHistory
                updates.promptLocated(found.history, found.target, found.newerAvailable)
                timeline.startPolling()
                found.target
            } catch (failure: Exception) {
                if (failure is CancellationException) throw failure
                if (failure is ApiFailure && failure.status == 401 && owns(requestOwner, id)) updates.failed(failure, false)
                throw failure
            } finally {
                if (requestOwner.prompt == running) { requestOwner.prompt = null; requestOwner.promptRequest = null }
            }
        }.also { requestOwner.prompt = it; requestOwner.promptRequest = request; it.start() }
        try { return job.await() }
        catch (failure: CancellationException) {
            if (requestOwner === owner && !currentCoroutineContext().isActive) job.cancel()
            throw failure
        }
    }
}
