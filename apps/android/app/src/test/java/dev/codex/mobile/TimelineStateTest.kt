package dev.codex.mobile

import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

private val timelineCaps = Capabilities(timeline = true, activityDetails = true, subagents = true)
private fun timelineSession() = Session(1, "test-server", "test-account", timelineCaps, "test-device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private class TimelineStore(var value: SavedState = SavedState(serverUrl = "https://example.com", session = timelineSession(), selectedId = "parent", drafts = mapOf("parent" to "Keep this draft"))) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}
private open class TimelineApi : MobileApi {
    val child = SubagentSummary("child", "parent", "Native chat ui", agentPath = "/root/native_chat_ui", nickname = "Bohr", phase = "unknown", updatedAt = 1)
    var events = (0 until 50).map { index ->
        val id = "event-$index"
        when {
            index == 5 || index == 45 -> TimelineEvent(id, "subagent", participant = ActivityParticipant(child, id, if (index == 5) "started" else "completed"))
            index % 4 == 0 -> TimelineEvent(id, "message", message = Message(id, if (index == 0) "user" else "assistant", "Comment $index"))
            else -> TimelineEvent(id, "activity", activity = ActivityItem(id, "tool", "Terminal", "echo $index", "completed"))
        }
    }
    var fail = false
    val reads = mutableListOf<Pair<String, String?>>()
    val details = mutableListOf<String>()
    override suspend fun pair(secret: String, operationId: String) = timelineSession()
    override suspend fun refresh(token: String, operationId: String) = timelineSession()
    override suspend fun identity(token: String) = Identity(1, "test-server", "test-account", timelineCaps)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("parent", "Parent", 1, "running"), Chat("other", "Other", 1, "idle")), revision = "list", observedAt = 1, activityCoverage = "observed"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, listOf(Turn("$id-turn", "inProgress", messages = listOf(Message("summary", "assistant", "Summary only")))), revision = "history-$id", observedAt = 1))
    override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
        reads += id to cursor
        if (fail) throw ApiFailure(503, "Timeline offline", true)
        val source = if (id == "parent") events else listOf(TimelineEvent("$id-message", "message", message = Message("$id-message", "assistant", "Child reply")))
        val end = cursor?.toInt() ?: source.size
        val start = (end - 20).coerceAtLeast(0)
        return Reply(TimelinePage(1, id, turnId, source.subList(start, end), if (start > 0) start.toString() else null, "r${source.size}-$cursor", 1))
    }
    override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
        details += itemId
        return Reply(ActivityDetail(1, id, turnId, itemId, "tool", "Terminal", "completed", command = "echo 10", output = "10", available = true, revision = "detail", observedAt = 1))
    }
    override suspend fun logout(token: String) {}
}

@OptIn(ExperimentalCoroutinesApi::class)
class TimelineStateTest {
    @Test fun topPagingDrainsTheNearestGapBeforeCrossingTurnsAndStopsAutomaticRetries() = runTest {
        val reads = mutableListOf<Pair<String, String?>>()
        val historyCursors = mutableListOf<String?>()
        var fail = true
        val api = object : TimelineApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                historyCursors += cursor
                val turns = if (cursor == null) listOf("old", "new") else listOf("ancient")
                return Reply(HistoryPage(1, id, turns.map { Turn(it, "completed", messages = emptyList()) }, nextCursor = if (cursor == null) "past" else null, revision = "h", observedAt = 1))
            }
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                reads += turnId to cursor
                if (cursor != null && fail) throw ApiFailure(503, "Earlier messages offline", true)
                val event = TimelineEvent("$turnId-${cursor ?: "latest"}", "message", message = Message("$turnId-${cursor ?: "latest"}", "assistant", "Visible source text"))
                return Reply(TimelinePage(1, id, turnId, listOf(event), olderCursor = if (cursor == null) "$turnId-start" else null, revision = "r-$cursor", observedAt = 1))
            }
        }
        val c = MobileController({ api }, TimelineStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertEquals(listOf("new" to null), reads)
        val before = c.state.value.timelines.getValue("new").page
        c.loadEarlierHistory(); c.loadEarlierHistory(); runCurrent()
        assertEquals(listOf("new" to null, "new" to "new-start"), reads)
        assertEquals(before, c.state.value.timelines.getValue("new").page)
        c.loadEarlierHistory(explicit = false); runCurrent(); assertEquals(2, reads.size)
        fail = false; c.loadEarlierHistory(); runCurrent()
        assertEquals(EarlierHistory("old"), historySlice(c.state.value).earlier)
        c.loadEarlierHistory(); runCurrent(); assertEquals("old" to null, reads.last())
        c.loadEarlierHistory(); runCurrent(); assertEquals("old" to "old-start", reads.last())
        assertFalse(historyCursors.contains("past"))
        c.loadEarlierHistory(); runCurrent(); assertEquals("past", historyCursors.last())
        assertEquals(EarlierHistory("ancient"), historySlice(c.state.value).earlier)
        assertEquals("Keep this draft", c.state.value.draft); c.background()
    }
    @Test fun disclosureSurvivesChatNavigationWithItsEventAnchor() = runTest {
        val c = MobileController({ TimelineApi() }, TimelineStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.rememberHistoryPosition("parent", 2, 12, false, "work:parent-turn:event-46", listOf("previous:parent-turn:final", "work:parent-turn:event-46", "invalid-key"))
        c.rememberHistoryPosition("parent", 3, 8, false, "event:parent-turn:event-45")
        c.select("other"); runCurrent()
        c.select("parent"); runCurrent()
        assertEquals(listOf("previous:parent-turn:final", "work:parent-turn:event-46"), c.state.value.historyPosition.expandedWork)
        assertEquals("event:parent-turn:event-45", c.state.value.historyPosition.anchorKey)
    }
    @Test fun timelineValidationRejectsForeignChildrenAndAmbiguousPayloads() {
        val api = TimelineApi()
        val badChild = TimelineEvent("foreign", "subagent", participant = ActivityParticipant(api.child.copy(parentThreadId = "another-parent"), "foreign", "started"))
        val ambiguous = TimelineEvent("ambiguous", "message", message = Message("m", "assistant", "Text"), activity = ActivityItem("m", "tool", "Tool", "", "unknown"))
        listOf(badChild, ambiguous).forEach { event ->
            assertTrue(runCatching { validateTimeline(TimelinePage(1, "parent", "parent-turn", listOf(event), revision = "invalid", observedAt = 1), "parent", "parent-turn") }.isFailure)
        }
        val serialized = WireJson.encodeToString(TimelineEvent("m", "message", message = Message("m", "assistant", "Text")))
        assertFalse(serialized.contains("activity")); assertFalse(serialized.contains("participant"))
    }
    @Test fun disjointNewTailDoesNotInventContinuityOrMoveTheReader() = runTest {
        val api = TimelineApi(); val c = MobileController({ api }, TimelineStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        val before = c.state.value.timelines["parent-turn"]!!.page
        c.rememberHistoryPosition("parent", 3, 12, false, "event:parent-turn:event-46")
        api.events = (200..225).map { TimelineEvent("event-$it", "message", message = Message("event-$it", "assistant", "Later $it")) }
        c.refreshTimeline("parent-turn"); runCurrent()
        assertEquals(before, c.state.value.timelines["parent-turn"]!!.page)
        assertTrue(c.state.value.timelines["parent-turn"]!!.newerAvailable)
        assertEquals("event:parent-turn:event-46", c.state.value.historyPosition.anchorKey)
        c.reloadTimeline("parent-turn"); runCurrent()
        assertEquals(api.events.takeLast(20), c.state.value.timelines["parent-turn"]!!.page!!.events)
        assertEquals("Keep this draft", c.state.value.draft); c.background()
    }
    @Test fun loadingEarlierEventsCannotHideAnUnresolvedGapToTheLatestPage() = runTest {
        val newTail = TimelinePage(1, "parent", "parent-turn", (200..219).map {
            TimelineEvent("event-$it", "message", message = Message("event-$it", "assistant", "Later $it"))
        }, olderCursor = "new-tail-older", revision = "new-tail", observedAt = 2)
        var latestChanged = false
        val api = object : TimelineApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> =
                if (latestChanged && cursor == null) Reply(newTail) else super.timeline(token, id, turnId, cursor, revision)
        }
        val c = MobileController({ api }, TimelineStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.rememberHistoryPosition("parent", 3, 12, false, "event:parent-turn:event-46")
        latestChanged = true
        c.refreshTimeline("parent-turn"); runCurrent()
        assertTrue(c.state.value.timelines["parent-turn"]!!.newerAvailable)
        assertFalse(c.state.value.timelines["parent-turn"]!!.current)

        c.earlierEvents("parent-turn"); runCurrent()
        val expanded = c.state.value.timelines["parent-turn"]!!
        assertEquals(api.events.drop(10), expanded.page!!.events)
        assertEquals("10", expanded.page.olderCursor)
        assertEquals(newTail, expanded.latest)
        assertTrue("Earlier paging must keep the explicit Reload latest affordance", expanded.newerAvailable)
        assertFalse("An older page cannot establish continuity with a disjoint latest page", expanded.current)
        assertEquals("event:parent-turn:event-46", c.state.value.historyPosition.anchorKey)
        assertEquals("Keep this draft", c.state.value.draft)

        c.reloadTimeline("parent-turn"); runCurrent()
        val reloaded = c.state.value.timelines["parent-turn"]!!
        assertEquals(newTail, reloaded.page)
        assertTrue(reloaded.current); assertFalse(reloaded.newerAvailable)
        c.background()
    }
    @Test fun oldTimelineProjectionIsOfflineReadableButCannotReuseItsRevision() = runTest {
        val revisions = mutableListOf<String?>()
        val api = object : TimelineApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                revisions += revision
                return if (revision != null) Reply(notModified = true) else super.timeline(token, id, turnId, cursor, revision)
            }
        }
        val oldPage = TimelinePage(1, "parent", "parent-turn", api.events.take(2), revision = "old-full-server-revision", observedAt = 1)
        val store = TimelineStore().apply { value = value.copy(timelines = mapOf("parent" to TimelineSnapshot(oldPage, 1000, 0))) }
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); assertEquals(oldPage, c.state.value.timelines["parent-turn"]?.page)
        c.foreground(); runCurrent()
        assertEquals(listOf<String?>(null), revisions)
        assertEquals(api.events.takeLast(20), c.state.value.timelines["parent-turn"]?.page?.events)
        assertEquals(TIMELINE_PROJECTION_VERSION, store.value.timelines["parent"]?.projectionVersion); c.background()
    }
    @Test fun initialPageAndEarlierEventsPreserveAllSourceOrderAndRepeatedAgentEvents() = runTest {
        val api = TimelineApi(); val c = MobileController({ api }, TimelineStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertEquals(api.events.takeLast(20), c.state.value.timelines["parent-turn"]?.page?.events)
        c.earlierEvents("parent-turn"); runCurrent(); c.earlierEvents("parent-turn"); runCurrent()
        assertEquals(api.events, c.state.value.timelines["parent-turn"]?.page?.events)
        assertNull(c.state.value.timelines["parent-turn"]?.page?.olderCursor)
        assertEquals(listOf("started", "completed"), c.state.value.timelines["parent-turn"]!!.page!!.events.mapNotNull { it.participant?.event })
        assertEquals(3, api.reads.size); c.background()
    }

    @Test fun expiredEarlierCursorRebuildsTheReadingWindowThroughItsOldestVisibleEvent() = runTest {
        var expired = false
        val api = object : TimelineApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                reads += id to cursor
                if (expired && cursor != null && !cursor.startsWith("fresh:"))
                    throw ApiFailure(409, "This history window changed. Reload it.", code = "group_changed")
                val end = cursor?.substringAfterLast(':')?.toInt() ?: events.size
                val start = (end - 20).coerceAtLeast(0)
                return Reply(TimelinePage(1, id, turnId, events.subList(start, end),
                    olderCursor = if (start == 0) null else if (expired) "fresh:$start" else start.toString(),
                    revision = "r${events.size}-$cursor", observedAt = 1))
            }
        }
        val c = MobileController({ api }, TimelineStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.earlierEvents("parent-turn"); runCurrent()
        assertEquals(api.events.drop(10), c.state.value.timelines.getValue("parent-turn").page!!.events)
        c.rememberHistoryPosition("parent", 12, 14, false, "event:parent-turn:event-19")
        expired = true
        api.events = api.events + TimelineEvent("event-50", "message", message = Message("event-50", "assistant", "New reply"))
        c.earlierEvents("parent-turn"); runCurrent()

        val recovered = c.state.value.timelines.getValue("parent-turn")
        assertEquals(api.events, recovered.page!!.events)
        assertNull(recovered.page.olderCursor)
        assertNull(recovered.error)
        assertEquals(listOf(null, "30", "10", null, "fresh:31", "fresh:11"), api.reads.map { it.second })
        assertEquals("event:parent-turn:event-19", c.state.value.historyPosition.anchorKey)
        assertEquals("Keep this draft", c.state.value.draft)
        c.background()
    }

    @Test fun expiredEarlierCursorWithMissingAnchorKeepsTheReadableWindowAndOffersReload() = runTest {
        var expired = false
        val api = object : TimelineApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                if (expired && cursor != null) throw ApiFailure(409, "This history window changed. Reload it.", code = "group_changed")
                if (expired) return Reply(TimelinePage(1, id, turnId, listOf(TimelineEvent("new", "message", message = Message("new", "assistant", "Changed history"))), revision = "new", observedAt = 2))
                return super.timeline(token, id, turnId, cursor, revision)
            }
        }
        val c = MobileController({ api }, TimelineStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        val previous = c.state.value.timelines.getValue("parent-turn").page
        expired = true; c.earlierEvents("parent-turn"); runCurrent()
        val failed = c.state.value.timelines.getValue("parent-turn")
        assertEquals(previous, failed.page)
        assertTrue(failed.newerAvailable)
        assertNotNull(failed.error)
        c.reloadTimeline("parent-turn"); runCurrent()
        assertEquals(listOf("new"), c.state.value.timelines.getValue("parent-turn").page!!.events.map { it.id })
        c.background()
    }
    @Test fun refreshReplacesStatusesWithoutDroppingEarlierRowsOrTheReadingAnchor() = runTest {
        val api = TimelineApi(); val c = MobileController({ api }, TimelineStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.earlierEvents("parent-turn"); runCurrent(); c.earlierEvents("parent-turn"); runCurrent()
        c.rememberHistoryPosition("parent", 30, 37, false, "event:parent-turn:event-19")
        api.events = api.events + TimelineEvent("event-50", "activity", activity = ActivityItem("event-50", "tool", "Terminal", "sleep 1", "running"))
        c.refreshTimeline("parent-turn"); runCurrent()
        assertEquals(api.events, c.state.value.timelines["parent-turn"]?.page?.events)
        assertEquals("event:parent-turn:event-19", c.state.value.historyPosition.anchorKey)
        assertFalse(c.state.value.historyPosition.followLatest); c.background()
    }
    @Test fun olderToolAndSubagentEventRemainAddressableAndBackRestoresItsWindow() = runTest {
        val api = TimelineApi(); val store = TimelineStore(); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.earlierEvents("parent-turn"); runCurrent(); c.earlierEvents("parent-turn"); runCurrent()
        c.openActivityDetail("parent-turn", "event-10"); runCurrent()
        assertEquals(listOf("event-10"), api.details); assertEquals("10", c.state.value.activityDetail?.output)
        c.rememberHistoryPosition("parent", 44, 19, false, "event:parent-turn:event-5")
        c.openChild("child"); runCurrent(); assertEquals("child", c.state.value.selectedId)
        c.backToParent(); runCurrent()
        assertEquals("parent", c.state.value.selectedId); assertEquals("Keep this draft", c.state.value.draft)
        assertEquals(api.events, c.state.value.timelines["parent-turn"]?.page?.events)
        assertEquals("event:parent-turn:event-5", c.state.value.historyPosition.anchorKey); c.background()
    }
    @Test fun failedRefreshPreservesRowsAsStaleAndColdRestoreHasOnlyBoundedLatestPage() = runTest {
        val api = TimelineApi(); val store = TimelineStore(); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.earlierEvents("parent-turn"); runCurrent()
        val previous = c.state.value.timelines["parent-turn"]?.page
        api.fail = true; c.refreshTimeline("parent-turn"); runCurrent()
        assertNotNull(previous); assertEquals(previous, c.state.value.timelines["parent-turn"]?.page)
        assertFalse(c.state.value.timelines["parent-turn"]!!.current); assertNotNull(c.state.value.timelines["parent-turn"]!!.error)
        c.background(); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        assertEquals(api.events.takeLast(20), restored.state.value.timelines["parent-turn"]?.page?.events)
        assertFalse(restored.state.value.timelines["parent-turn"]!!.current)
    }
    @Test fun lateOldChatTimelineCannotPopulateTheNewSelection() = runTest {
        val api = object : TimelineApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                if (id == "parent") withContext(NonCancellable) { delay(300) }
                return super.timeline(token, id, turnId, cursor, revision)
            }
        }
        val c = MobileController({ api }, TimelineStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.select("other"); runCurrent(); advanceTimeBy(400); runCurrent()
        assertEquals("other", c.state.value.selectedId)
        assertEquals(setOf("other-turn"), c.state.value.timelines.keys)
        assertEquals("other", c.state.value.timelines["other-turn"]?.page?.threadId); c.background()
    }
}
