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

    @Test fun historyTextSearchNavigatesRootAndHistoryPagesWithoutOpeningGroups() = runTest {
        val reads = mutableListOf<String>()
        val group = HistoryGroup("a".repeat(64), "previous:new-turn:newest", "work", 1)
        val latest = root("new-turn", listOf(Message("newest", "assistant", "A NEEDLE in the latest answer")), "new", "earlier-events")
            .let { it.copy(events = listOf(TimelineEvent(group.id, "group", group = group)) + it.events) }
        val earlier = root("new-turn", listOf(Message("middle", "user", "Needle in my request")), "earlier")
        val old = root("old-turn", listOf(Message("oldest", "assistant", "Old needle")), "old")
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                reads += "history:$cursor"
                return if (cursor == null) Reply(page(listOf(Turn("new-turn", "completed", messages = emptyList(), outline = latest)), "h", "previous-turns"))
                else Reply(page(listOf(Turn("old-turn", "completed", messages = emptyList(), outline = old)), "older"))
            }
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                reads += "$turnId:$cursor"; assertEquals("earlier-events", cursor); return Reply(earlier)
            }
            override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?) =
                throw AssertionError("Search must not open work groups")
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            val search = HistorySeek("nEeDlE")
            val newest = LatestPromptTarget("new-turn", "newest")
            val middle = LatestPromptTarget("new-turn", "middle")
            val oldest = LatestPromptTarget("old-turn", "oldest")
            assertEquals(newest, h.reader.seekHistoryTarget(search))
            assertEquals(listOf("history:null"), reads)
            assertEquals(middle, h.reader.seekHistoryTarget(search.copy(anchorKey = newest.key)))
            assertEquals(listOf("history:null", "history:null", "new-turn:earlier-events"), reads)
            assertEquals(oldest, h.reader.seekHistoryTarget(search.copy(anchorKey = middle.key)))
            assertEquals(listOf("old-turn", "new-turn"), h.page?.turns?.map { it.id })
            assertEquals(middle, h.reader.seekHistoryTarget(search.copy(anchorKey = oldest.key, direction = HistorySeekDirection.Newer)))
            assertEquals(newest, h.reader.seekHistoryTarget(search.copy(anchorKey = middle.key, direction = HistorySeekDirection.Newer)))
            val before = h.page; val loaded = h.loaded
            assertNull(h.reader.seekHistoryTarget(search.copy(anchorKey = newest.key, direction = HistorySeekDirection.Newer)))
            assertNull(h.reader.seekHistoryTarget(search.copy(query = "no such text")))
            assertSame(before, h.page); assertEquals(loaded, h.loaded)
        } finally { h.stop() }
    }

    @Test fun requestNavigationSkipsQuestionOnlyRepliesAndDoesNotWrap() = runTest {
        val first = Message("first", "user", "First request")
        val formReply = Message("form-reply", "user", "Yes", questionReplies = listOf(QuestionReply("form", "Continue?", "Yes")))
        val followUp = Message("follow-up", "user", "Follow-up")
        val current = root("old-turn", listOf(first, formReply, followUp, Message("latest", "assistant", "Latest work")), "root")
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) =
                Reply(page(listOf(Turn("old-turn", "completed", messages = emptyList(), outline = current)), "current"))
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            val older = LatestPromptTarget("old-turn", first.id)
            val newer = LatestPromptTarget("old-turn", followUp.id)
            assertEquals(newer, h.reader.seekLatestPrompt())
            assertEquals(older, h.reader.seekHistoryTarget(HistorySeek(anchorKey = newer.key)))
            assertEquals(newer, h.reader.seekHistoryTarget(HistorySeek(direction = HistorySeekDirection.Newer, anchorKey = older.key)))
            val before = h.page; val loaded = h.loaded
            assertNull(h.reader.seekHistoryTarget(HistorySeek(anchorKey = older.key)))
            assertNull(h.reader.seekHistoryTarget(HistorySeek(direction = HistorySeekDirection.Newer, anchorKey = newer.key)))
            val missing = runCatching { h.reader.seekHistoryTarget(HistorySeek(anchorKey = "event:old-turn:missing")) }.exceptionOrNull() as ApiFailure
            assertEquals("latest_prompt_changed", missing.code)
            assertSame(before, h.page); assertEquals(loaded, h.loaded)
        } finally { h.stop() }
    }

    @Test fun myMessagesUsesRootIdentitySkipsQuestionRepliesAndKeepsAttachmentOnlyRequests() {
        val group = HistoryGroup("a".repeat(64), "previous:turn:answer", "work", 1)
        val prompts = listOf(
            Message("first", "user", "Repeated"),
            Message("reply", "user", "Yes", questionReplies = listOf(QuestionReply("form", "Continue?", "Yes"))),
            Message("file", "user", "", attachments = listOf(MessageAttachment("file", "file", "Report.md", "file"))),
            Message("follow-up", "user", "Repeated"), Message("answer", "assistant", "Repeated"))
        val outline = root("turn", prompts, "current").let { source ->
            source.copy(events = listOf(TimelineEvent(group.id, "group", group = group)) + source.events.map {
                if (it.id == "follow-up") it.copy(foldedBy = group.id) else it
            })
        }
        val hidden = root("turn", listOf(Message("nested", "user", "Nested")), "group").copy(groupId = group.id)
        val turn = Turn("turn", "completed", messages = listOf(Message("summary", "user", "Summary")), outline = outline)
        val state = ScreenState(selectedId = "old", history = page(listOf(turn), "current"), freshness = "Up to date",
            timelines = mapOf("turn" to TimelineWindow(outline, outline, current = true)),
            historyGroups = mapOf(group.id to TimelineWindow(hidden, hidden, current = true)))
        val projection = historyProjection(state)
        val list = requireNotNull(state.visibleMyMessages(projection))
        assertEquals(listOf("follow-up", "file", "first"), list.entries.map { it.target.eventId })
        assertEquals(listOf("Repeated", "Report.md", "Repeated"), list.entries.map { it.preview })
        list.entries.forEach { entry ->
            val request = HistorySeek(selection = list.selection(entry))
            assertEquals(entry.target, visibleHistorySearch(state, projection, request)?.target)
        }
        assertNull(state.copy(historyNewerAvailable = true).visibleMyMessages(projection))
        val truncated = outline.copy(truncated = true)
        assertNull(state.copy(timelines = mapOf("turn" to TimelineWindow(truncated, truncated, current = true))).visibleMyMessages(projection))
        val previous = state.copy(history = page(listOf(turn), "partial", "older"))
        assertNull(previous.visibleMyMessages(projection))
        val offline = requireNotNull(previous.copy(freshness = "Offline snapshot").visibleMyMessages(projection))
        assertEquals(list.entries, offline.entries)
        assertNull(offline.earlier)
        assertEquals(MyMessagesCoverage.Unavailable, offline.coverage)
    }

    @Test fun myMessagesPagesOneIntervalAtATimeAndJumpsDirectlyToDeepHistory() = runTest {
        val reads = mutableListOf<String>()
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                reads += "history:$cursor"
                val index = cursor?.removePrefix("before-")?.toInt() ?: 0
                val outline = root("turn-$index", listOf(Message("request", "user", "Same text")), "r$index",
                    if (index == 0) "root" else null)
                return Reply(page(listOf(Turn(outline.turnId, "completed", messages = emptyList(), outline = outline)),
                    "page-$index", if (index < 60) "before-${index + 1}" else null))
            }
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                reads += "$turnId:$cursor"
                return Reply(root(turnId, listOf(Message("earlier", "user", "Same text")), "first").copy(truncated = true))
            }
            override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?) =
                throw AssertionError("A request list must not open work groups")
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            h.reader.refresh(false)
            val original = h.page
            val originalTimeline = h.timeline.state.value
            reads.clear()
            val latest = h.reader.myMessages(MyMessagesCursor())
            assertEquals("request", latest.entries.single().target.eventId)
            assertEquals(listOf("history:null"), reads)
            var result = h.reader.myMessages(requireNotNull(latest.earlier))
            assertEquals("earlier", result.entries.single().target.eventId)
            assertEquals(MyMessagesCoverage.Uncertain, result.coverage)
            assertEquals(listOf("history:null", "turn-0:root"), reads)
            repeat(60) { index ->
                result = h.reader.myMessages(requireNotNull(result.earlier))
                assertEquals("turn-${index + 1}", result.entries.single().target.turnId)
                assertEquals(index + 3, reads.size)
            }
            assertNull(result.earlier)
            assertSame(original, h.page)
            assertSame(originalTimeline, h.timeline.state.value)
            val chosen = result.entries.single()
            reads.clear()
            assertEquals(chosen.target, h.reader.seekHistoryTarget(HistorySeek(selection = result.selection(chosen))))
            assertEquals(listOf("history:null", "history:before-60"), reads)
            assertEquals("turn-60", h.page?.turns?.single()?.id)
            assertEquals("turn-0", h.storage.pages["old"]?.page?.turns?.single()?.id)
            assertTrue(h.hasNewerMetadata)
            h.position = HistoryPosition(followLatest = false, anchorKey = chosen.target.key)
            h.reader.refresh(false)
            assertEquals("turn-60", h.page?.turns?.single()?.id)
            assertTrue(h.hasNewerMetadata)
            h.reader.refresh(true)
            assertEquals("turn-0", h.page?.turns?.single()?.id)
            assertFalse(h.hasNewerMetadata)
        } finally { h.stop() }
    }

    @Test fun myMessagesCanContinueWhenADirectOutlineRemainsUnavailable() {
        val older = root("older", listOf(Message("old-user", "user", "Earlier request")), "earlier")
        val latest = root("latest", listOf(Message("new-user", "user", "Latest request")), "latest").copy(truncated = true)
        val group = HistoryGroup("a".repeat(64), "work:missing:unavailable", "actions", count = null, partial = true)
        val unavailable = root("missing", emptyList(), "missing").copy(truncated = true,
            events = listOf(TimelineEvent(group.id, "group", group = group)))
        val history = page(listOf(older, unavailable, latest).map { Turn(it.turnId, "completed", messages = emptyList(), outline = it) },
            "history", "before")

        val newest = myMessagesPage(history, MyMessagesCursor())
        assertEquals(listOf("new-user"), newest.entries.map { it.target.eventId })
        assertEquals(MyMessagesCoverage.Uncertain, newest.coverage)
        val retry = requireNotNull(newest.earlier)
        assertEquals("missing", retry.history?.turns?.get(retry.turnIndex)?.id)

        val preceding = myMessagesPage(history, retry, unavailable)
        assertEquals(listOf("old-user"), preceding.entries.map { it.target.eventId })
        assertEquals(MyMessagesCoverage.Unavailable, preceding.coverage)
        assertEquals("before", preceding.earlier?.historyCursor)
        assertNull(preceding.earlier?.history)
    }

    @Test fun myMessagesRejectsAReplacedDestinationAndALatePageWithoutMovingTheReader() = runTest {
        val release = CompletableDeferred<Unit>()
        var target = "original"
        var slow = false
        val api = object : OwnedHistoryApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                if (slow) withContext(NonCancellable) { release.await() }
                val source = root("turn", listOf(Message(target, "user", "Same text")), target)
                return Reply(page(listOf(Turn("turn", "completed", messages = emptyList(), outline = source)), target))
            }
        }
        val h = ReadingHarness(api, backgroundScope)
        try {
            h.reader.refresh(false)
            val original = h.page
            val list = h.reader.myMessages(MyMessagesCursor())
            target = "replacement"
            val request = HistorySeek(selection = list.selection(list.entries.single()))
            val failure = runCatching { h.reader.seekHistoryTarget(request) }.exceptionOrNull() as ApiFailure
            assertEquals("latest_prompt_changed", failure.code)
            assertSame(original, h.page)
            slow = true
            val pending = backgroundScope.async { h.reader.myMessages(MyMessagesCursor()) }
            runCurrent()
            h.stop()
            h.selected = "new"
            release.complete(Unit)
            runCurrent()
            assertTrue(pending.isCancelled)
            assertSame(original, h.page)
            assertEquals(1, h.loaded)
        } finally { release.complete(Unit); h.stop() }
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
