package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class HistoryMemory : HistoryStorage, TimelineStorage {
    val pages = mutableMapOf<String, Snapshot>()
    override fun historySnapshot(threadId: String) = pages[threadId]
    override suspend fun rememberHistory(threadId: String, page: HistoryPage) { pages[threadId] = Snapshot(page, 1000, HISTORY_PROJECTION_VERSION) }
    override fun forgetHistory(threadId: String) { pages.remove(threadId) }
    override fun latestTimeline(threadId: String?): TimelineSnapshot? = null
    override fun rememberTimeline(threadId: String, page: TimelinePage) {}
}
private class ReadingHarness(api: OwnedHistoryApi, scope: CoroutineScope) : HistoryReadUpdates {
    var selected = "old"; var page: HistoryPage? = null
    val failures = mutableListOf<Exception>(); var loaded = 0
    var failureAction: suspend () -> Unit = {}
    val storage = HistoryMemory()
    private val access = object : AuthorizedSession { override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T) = block(api, "synthetic") }
    val timeline = TimelineCoordinator(access, storage, scope, { 1000 }, { TimelineContext(selected, page, null, HistoryPosition(), ownedHistoryCapabilities, true) }, {}, {}, {})
    val reader = HistoryCoordinator(access, storage, timeline, scope, { HistoryReadContext(selected, page, false) }, {}, this)
    override fun loading(older: Boolean) {}
    override fun loaded(page: HistoryPage, older: Boolean) { this.page = page; loaded++ }
    override suspend fun failed(error: Exception, older: Boolean) { failures += error; failureAction() }
    override suspend fun missing(threadId: String) { selected = ""; page = null }
    override fun stopped() {}
    fun stop() { reader.stop(); timeline.stop() }
}

@OptIn(ExperimentalCoroutinesApi::class)
class HistoryCoordinatorTest {
    @Test fun coalescedFailureIsReportedOnceAndCannotCancelUnrelatedWork() = runTest {
        val release = CompletableDeferred<Unit>(); var failing = true; var reads = 0; var siblingCompleted = false
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                reads++; release.await()
                if (failing) throw ApiFailure(503, "Synthetic history outage", true)
                return super.history(token, id, cursor, revision)
            }
        }
        val h = ReadingHarness(api, backgroundScope)
        val first = backgroundScope.launch { runCatching { h.reader.refresh(false) } }
        val second = backgroundScope.launch { runCatching { h.reader.refresh(false) } }
        backgroundScope.launch { delay(3); siblingCompleted = true }
        runCurrent(); assertEquals(1, reads); release.complete(Unit); runCurrent(); advanceTimeBy(4); runCurrent()
        assertTrue(first.isCompleted); assertTrue(second.isCompleted); assertTrue(siblingCompleted); assertEquals(1, h.failures.size)
        failing = false; val retry = backgroundScope.launch { h.reader.refresh(false) }; runCurrent()
        assertTrue(retry.isCompleted); assertEquals(2, reads); assertEquals("old", h.page?.threadId); assertEquals(1, h.loaded)
        h.stop()
    }

    @Test fun cancelledLatestCannotPublishAfterSameThreadReplacement() = runTest {
        val release = CompletableDeferred<Unit>(); var reads = 0
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                val number = ++reads
                if (number == 1) withContext(NonCancellable) { release.await() }
                return Reply(super.history(token, id, cursor, revision).body!!.copy(revision = if (number == 1) "old-response" else "new-response"))
            }
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            backgroundScope.launch { runCatching { h.reader.refresh(false) } }; runCurrent(); assertEquals(1, reads)
            h.reader.cancelLatest(); backgroundScope.launch { h.reader.refresh(false) }; runCurrent()
            assertEquals("new-response", h.page?.revision)
            release.complete(Unit); runCurrent()
            assertEquals(1, h.loaded); assertEquals("new-response", h.storage.pages["old"]?.page?.revision)
        } finally { release.complete(Unit); h.stop(); runCurrent() }
    }

    @Test fun retiringDuringRevocationLetsSuspendingCleanupFinishWithoutASecondFailure() = runTest {
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> = throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked")
        }
        val h = ReadingHarness(api, backgroundScope); var cleaned = false
        h.failureAction = { h.reader.stop(currentCoroutineContext()[Job]); delay(1); cleaned = true; h.selected = "new" }
        h.reader.requestLatest(); runCurrent(); advanceTimeBy(2); runCurrent()
        assertTrue(cleaned); assertEquals("new", h.selected); assertEquals(1, h.failures.size); assertEquals(0, h.loaded)
        h.stop()
    }
}
