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
    var position = HistoryPosition()
    var hasNewerMetadata = false
    val failures = mutableListOf<Exception>(); var loaded = 0
    var failureAction: suspend () -> Unit = {}
    val storage = HistoryMemory()
    private val access = object : AuthorizedSession { override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T) = block(api, "synthetic") }
    val timeline = TimelineCoordinator(access, storage, scope, { 1000 }, { TimelineContext(selected, page, null, position, ownedHistoryCapabilities, true) }, {}, {}, {})
    val reader = HistoryCoordinator(access, storage, timeline, scope, { HistoryReadContext(selected, page, false, position = position) }, {}, this)
    override fun loading(older: Boolean) {}
    override fun loaded(page: HistoryPage, older: Boolean) { this.page = page; loaded++; if (!older) hasNewerMetadata = false }
    override fun newerMetadataAvailable() { hasNewerMetadata = true }
    override suspend fun failed(error: Exception, older: Boolean) { failures += error; failureAction() }
    override suspend fun missing(threadId: String) { selected = ""; page = null }
    override fun stopped() {}
    fun stop() { reader.stop(); timeline.stop() }
}

@OptIn(ExperimentalCoroutinesApi::class)
class HistoryCoordinatorTest {
    private fun root(turnId: String, messages: List<Message>, revision: String, cursor: String? = null) =
        TimelinePage(1, "old", turnId, messages.map { TimelineEvent(it.id, "message", message = it) },
            olderCursor = cursor, revision = revision, observedAt = 1, grouped = true)

    private fun page(turns: List<Turn>, revision: String, cursor: String? = null) =
        HistoryPage(1, "old", turns, nextCursor = cursor, revision = revision, observedAt = 1)

    @Test fun groupedHistoryRefreshDoesNotReplaceDisjointReadWindowOrClearItsLatestMarker() = runTest {
        val initial = root("old-turn", listOf(Message("original", "user", "Read this request")), "first")
        val later = root("old-turn", listOf(Message("later", "assistant", "New work")), "second", "previous-events")
        var current = initial
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) =
                Reply(page(listOf(Turn("old-turn", "completed", messages = emptyList(), outline = current)), current.revision))
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?) = Reply(current)
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            h.reader.refresh(false)
            h.position = HistoryPosition(followLatest = false, anchorKey = "event:old-turn:original")
            current = later
            repeat(2) { h.reader.refresh(false) }
            val retained = h.timeline.state.value.timelines.getValue("old-turn")
            assertEquals(initial, retained.page); assertEquals(later, retained.latest)
            assertTrue(retained.newerAvailable); assertFalse(retained.current)
            assertEquals("event:old-turn:original", h.position.anchorKey)
            h.timeline.loadTimeline("old-turn", older = false, reset = true, explicit = true); runCurrent()
            assertEquals(later, h.timeline.state.value.timelines.getValue("old-turn").page)
            assertFalse(h.timeline.state.value.timelines.getValue("old-turn").newerAvailable)
        } finally { h.stop() }
    }

    @Test fun completingAnOverlappingGroupedOutlineKeepsTheVisibleReaderAnchor() = runTest {
        val initial = root("old-turn", listOf(Message("request", "user", "Request"), Message("comment", "assistant", "Read this work")), "first")
        val group = HistoryGroup("a".repeat(64), "previous:old-turn:answer", "work", 1)
        val completed = initial.copy(revision = "completed", events = listOf(initial.events.first(), TimelineEvent(group.id, "group", group = group),
            TimelineEvent("answer", "message", message = Message("answer", "assistant", "New final response"))))
        var current = initial
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(page(listOf(
                Turn("old-turn", if (current === initial) "inProgress" else "completed", messages = emptyList(), outline = current)), current.revision))
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            h.reader.refresh(false)
            h.position = HistoryPosition(followLatest = false, anchorKey = "event:old-turn:comment")
            current = completed; h.reader.refresh(false)
            val retained = h.timeline.state.value.timelines.getValue("old-turn")
            assertEquals(initial, retained.page); assertEquals(completed, retained.latest)
            assertTrue(retained.newerAvailable); assertFalse(retained.current)
        } finally { h.stop() }
    }

    @Test fun disjointLatestTurnMetadataRetainsTheReaderAndAdvancesWhenFollowingLatest() = runTest {
        val initial = root("old-turn", listOf(Message("original", "user", "Read this request")), "first")
        val later = root("new-turn", listOf(Message("later", "user", "A newer request")), "second")
        var current = initial
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(page(listOf(
                Turn(current.turnId, "completed", messages = emptyList(), outline = current)), current.revision))
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            h.reader.refresh(false)
            h.position = HistoryPosition(followLatest = false, anchorKey = "event:old-turn:original")
            current = later; h.reader.refresh(false)
            assertEquals(listOf("old-turn"), h.page?.turns?.map { it.id })
            assertEquals(initial, h.timeline.state.value.timelines.getValue("old-turn").page)
            assertTrue(h.hasNewerMetadata)
            h.position = HistoryPosition(); h.reader.refresh(false)
            assertEquals(listOf("new-turn"), h.page?.turns?.map { it.id })
            assertEquals(later, h.timeline.state.value.timelines.getValue("new-turn").page)
            assertFalse(h.hasNewerMetadata)
        } finally { h.stop() }
    }

    @Test fun lastPromptSearchReadsTheNearestRootPagesBeforeOlderTurnsAndDoesNotOpenGroups() = runTest {
        val reads = mutableListOf<String>()
        val latest = root("latest", listOf(Message("reply", "assistant", "Latest work")), "tail", "older-events")
        val older = root("latest", listOf(Message("tool-note", "assistant", "Earlier work")), "earlier")
        val formReply = Message("answer-form", "user", "Yes", questionReplies = listOf(QuestionReply("form", "Continue?", "Yes")))
        val prompt = root("previous", listOf(Message("first", "user", "Initial request"), Message("follow-up", "user", "Actual latest request"), formReply), "prompt")
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                reads += "history:$cursor"
                return if (cursor == null) Reply(page(listOf(Turn("latest", "completed", messages = emptyList(), outline = latest)), "latest-history", "previous-turns"))
                else Reply(page(listOf(Turn("previous", "completed", messages = emptyList(), outline = prompt)), "older-history"))
            }
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                reads += "$turnId:$cursor"; assertEquals("older-events", cursor); return Reply(older)
            }
            override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?) =
                throw AssertionError("Prompt search must not open work groups")
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            val target = h.reader.seekLatestPrompt()
            assertEquals(LatestPromptTarget("previous", "follow-up"), target)
            assertEquals(listOf("history:null", "latest:older-events", "history:previous-turns"), reads)
            assertEquals(listOf("previous", "latest"), h.page?.turns?.map { it.id })
            assertEquals(listOf("tool-note", "reply"), h.timeline.state.value.timelines.getValue("latest").page?.events?.map { it.id })
            assertEquals(1, h.loaded)
            h.reader.refresh(false)
            assertEquals(listOf("previous", "latest"), h.page?.turns?.map { it.id })
            assertEquals(listOf("history:null", "latest:older-events", "history:previous-turns", "history:null"), reads)
        } finally { h.stop() }
    }

    @Test fun lastPromptSearchLimitsRequestsAndTimeWithoutPublishingAnIncompleteWindow() = runTest {
        var reads = 0
        var slow = false
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                reads++
                if (slow) delay(60_000)
                return Reply(page(emptyList(), "history-$reads", "cursor-$reads"))
            }
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            val limited = runCatching { h.reader.seekLatestPrompt() }.exceptionOrNull() as ApiFailure
            assertEquals("latest_prompt_limit", limited.code); assertEquals(48, reads)
            assertNull(h.page); assertTrue(h.timeline.state.value.timelines.isEmpty())
            slow = true
            val started = testScheduler.currentTime
            val timedOut = runCatching { h.reader.seekLatestPrompt() }.exceptionOrNull() as ApiFailure
            assertEquals("latest_prompt_timeout", timedOut.code)
            assertEquals(PROMPT_SEARCH_TIMEOUT_MS, testScheduler.currentTime - started)
            assertNull(h.page); assertEquals(0, h.loaded)
        } finally { h.stop() }
    }

    @Test fun staleLastPromptCursorRestartsOnlyFromTheLatestHistory() = runTest {
        val reads = mutableListOf<String>()
        var latestReads = 0
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                reads += "history:$cursor"; latestReads++
                val latest = root("old-turn", listOf(Message("reply", "assistant", "Current work")), "tail-$latestReads", "cursor-$latestReads")
                return Reply(page(listOf(Turn("old-turn", "completed", messages = emptyList(), outline = latest)), "h$latestReads"))
            }
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                reads += "timeline:$cursor"
                if (cursor == "cursor-1") throw ApiFailure(409, "Expired cursor", code = "group_changed")
                assertEquals("cursor-2", cursor)
                return Reply(root(turnId, listOf(Message("request", "user", "Actual last request")), "recovered"))
            }
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            assertEquals(LatestPromptTarget("old-turn", "request"), h.reader.seekLatestPrompt())
            assertEquals(listOf("history:null", "timeline:cursor-1", "history:null", "timeline:cursor-2"), reads)
            assertEquals(1, h.loaded)
        } finally { h.stop() }
    }

    @Test fun cancelledLastPromptSearchCannotPublishAfterTheOwnerChanges() = runTest {
        val release = CompletableDeferred<Unit>()
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                withContext(NonCancellable) { release.await() }
                val prompt = root("old-turn", listOf(Message("request", "user", "A request")), "r")
                return Reply(page(listOf(Turn("old-turn", "completed", messages = emptyList(), outline = prompt)), "old"))
            }
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            val request = backgroundScope.launch { h.reader.seekLatestPrompt() }
            runCurrent(); h.stop(); h.selected = "new"
            release.complete(Unit); runCurrent()
            assertTrue(request.isCancelled); assertNull(h.page); assertEquals(0, h.loaded)
        } finally { release.complete(Unit); h.stop() }
    }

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
