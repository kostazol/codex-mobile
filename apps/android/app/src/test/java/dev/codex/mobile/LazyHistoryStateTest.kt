package dev.codex.mobile

import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

private val lazyCaps = Capabilities(timeline = true, activity = true, activityDetails = true)
private val lazySession = Session(1, "server", "account", lazyCaps, "device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private class LazyStore(var saved: SavedState = SavedState(serverUrl = "https://example.invalid", session = lazySession, selectedId = "chat")) : PrivateStore {
    override suspend fun load() = saved
    override suspend fun save(value: SavedState) { saved = value }
}
private open class LazyApi : MobileApi {
    var timelineReads = 0; var historyDelay = 0L; var fail = false
    val groupReads = mutableListOf<String>(); val details = mutableListOf<String>()
    fun outer(id: String = "chat") = HistoryGroup("a".repeat(64), "previous:$id-turn:final", "work", 4)
    fun inner(id: String = "chat") = HistoryGroup("b".repeat(64), "work:$id-turn:cmd-2", "actions", 2, categories = listOf("commands"))
    fun root(id: String) = TimelinePage(1, id, "$id-turn", listOf(
        TimelineEvent("user", "message", message = Message("user", "user", "Request")),
        TimelineEvent(outer(id).id, "group", group = outer(id)),
        TimelineEvent("followup", "message", message = Message("followup", "user", "Follow-up"), foldedBy = outer(id).id),
        TimelineEvent("final", "message", message = Message("final", "assistant", "Result"))), revision = "root-$id", observedAt = 1000, grouped = true)
    override suspend fun pair(secret: String, operationId: String) = lazySession
    override suspend fun refresh(token: String, operationId: String) = lazySession
    override suspend fun identity(token: String) = Identity(1, "server", "account", lazyCaps)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("chat", "Chat", 1, "idle")), revision = "list", observedAt = 1000, activityCoverage = "observed"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
        delay(historyDelay)
        val older = Turn("older", "completed", messages = emptyList(), outline = TimelinePage(1, id, "older", listOf(TimelineEvent("old", "message", message = Message("old", "assistant", "Old result"))), revision = "old", observedAt = 1000, grouped = true))
        return Reply(HistoryPage(1, id, listOf(older, Turn("$id-turn", "completed", messages = emptyList(), outline = root(id))), nextCursor = "past", revision = "history-$id", observedAt = 1000))
    }
    override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
        timelineReads++
        return Reply(root(id))
    }
    override suspend fun activity(token: String, id: String, revision: String?) = Reply(ActivityPage(1, id, "$id-turn", "idle", emptyList(), revision = "activity", observedAt = 1000))
    override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
        groupReads += groupId
        if (fail) throw ApiFailure(503, "Group offline", true)
        val nodes = if (groupId == outer(id).id) listOf(TimelineEvent("comment", "message", message = Message("comment", "assistant", "Working")),
            TimelineEvent(inner(id).id, "group", group = inner(id)), TimelineEvent("followup", "message", message = Message("followup", "user", "Follow-up")))
        else (1..2).map { TimelineEvent("cmd-$it", "activity", activity = ActivityItem("cmd-$it", "tool", "Terminal", "echo $it", "completed")) }
        return Reply(TimelinePage(1, id, turnId, nodes, revision = "body-$groupId", observedAt = 1000, grouped = true, groupId = groupId))
    }
    override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
        details += itemId; return Reply(ActivityDetail(1, id, turnId, itemId, "tool", "Terminal", "completed", command = "echo 1", output = "1", available = true, revision = "detail", observedAt = 1000))
    }
    override suspend fun logout(token: String) {}
}

@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class LazyHistoryStateTest {
    @Test fun anotherTurnsRefreshCannotClearAPendingGroupOrRetainAnObsoletePendingReference() {
        val api = LazyApi(); val before = api.root("chat")
        val changed = api.outer().copy(id = "c".repeat(64))
        val after = before.copy(events = before.events.map { if (it.group != null) TimelineEvent(changed.id, "group", group = changed) else it })
        val unrelated = "d".repeat(64)
        val windows = mapOf(api.outer().id to TimelineWindow(busy = true), unrelated to TimelineWindow(busy = true))
        val kept = retainHistoryGroups(windows, after, before)
        assertNull(kept[api.outer().id])
        assertEquals(true, kept[unrelated]?.busy)
    }
    @Test fun activeAppendKeepsSiblingBodiesAndLoadsOnlyExplicitlyOpenedChangedGroup() = runTest {
        var version = 0; var tailOnly = false; var bodyDelay = 0L
        val api = object : LazyApi() {
            fun liveRoot(id: String): TimelinePage {
                val first = inner(id).copy(id = (if (version == 0) "a" else "c").repeat(64), key = "work:$id-turn:first", count = 2 + version)
                val second = inner(id).copy(key = "work:$id-turn:second")
                return root(id).copy(events = listOf(root(id).events.first(), TimelineEvent(first.id, "group", group = first),
                    TimelineEvent("comment", "message", message = Message("comment", "assistant", "Still checking")),
                    TimelineEvent(second.id, "group", group = second)), revision = "live-$version")
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id,
                listOf(Turn("$id-turn", "inProgress", messages = emptyList(), outline = liveRoot(id))), revision = "live-$version", observedAt = 1000))
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?) = Reply(liveRoot(id).let {
                if (tailOnly) it.copy(events = it.events.drop(2), olderCursor = "past", revision = "tail-$version") else it
            })
            override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
                groupReads += groupId; delay(bodyDelay)
                val prefix = if (groupId == "b".repeat(64)) "second" else "first"
                val rows = (1..(if (prefix == "first") 2 + version else 2)).map { index ->
                    TimelineEvent("$prefix-$index", "activity", activity = ActivityItem("$prefix-$index", "tool", "Terminal", "echo $index", "completed"))
                }
                return Reply(TimelinePage(1, id, turnId, rows, revision = "body-$groupId", observedAt = 1000, grouped = true, groupId = groupId))
            }
        }
        val c = MobileController({ api }, LazyStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        val groups = c.state.value.timelines.getValue("chat-turn").page!!.events.mapNotNull { it.group }
        assertTrue(api.groupReads.isEmpty())
        groups.forEach { c.loadHistoryGroup("chat-turn", it) }; runCurrent()
        assertEquals(2, api.groupReads.size)
        tailOnly = true; c.refreshTimeline("chat-turn"); runCurrent()
        assertNotNull("A retained earlier prefix must keep its opened body", c.state.value.historyGroups[groups[0].id]?.page)
        assertEquals(2, api.groupReads.size)
        tailOnly = false
        version = 1; c.refreshTimeline("chat-turn"); runCurrent()
        assertEquals(2, api.groupReads.size)
        assertNotNull(c.state.value.historyGroups[groups[1].id]?.page)
        assertNull(c.state.value.historyGroups[groups[0].id])
        val changed = c.state.value.timelines.getValue("chat-turn").page!!.events.firstNotNullOf { it.group }
        assertEquals(groups[0].key, changed.key)
        assertNotNull("Keep rendered children until the changed body arrives", c.state.value.historyGroups[changed.id]?.page)
        assertFalse(c.state.value.historyGroups.getValue(changed.id).current)
        bodyDelay = 6000
        c.loadHistoryGroup("chat-turn", changed); runCurrent()
        assertTrue(c.state.value.historyGroups.getValue(changed.id).busy)
        assertEquals(listOf("first-1", "first-2"), conversationRows(c.state.value, setOf(changed.key)).mapNotNull { it.event?.id }.filter { it.startsWith("first-") })
        advanceTimeBy(5001); runCurrent()
        assertFalse("A polling cycle cannot validate bytes from the old content reference", c.state.value.historyGroups.getValue(changed.id).current)
        assertEquals(listOf("first-1", "first-2"), conversationRows(c.state.value, setOf(changed.key)).mapNotNull { it.event?.id }.filter { it.startsWith("first-") })
        advanceTimeBy(1001); runCurrent()
        assertEquals(listOf("first-1", "first-2", "first-3"), conversationRows(c.state.value, setOf(changed.key)).mapNotNull { it.event?.id }.filter { it.startsWith("first-") })
        assertEquals(3, api.groupReads.size)
        c.loadHistoryGroup("chat-turn", groups[1]); runCurrent(); assertEquals(3, api.groupReads.size)
        val keys = conversationRows(c.state.value, setOf(changed.key)).map { it.key }
        assertEquals(keys.size, keys.distinct().size)
        c.background()
    }
    @Test fun partiallyLoadedOuterGroupKeepsEarlierUserBoundariesVisibleInOrder() {
        val api = LazyApi(); val root = api.root("chat"); val followup = root.events.single { it.id == "followup" }.copy(foldedBy = null)
        val comment = TimelineEvent("later", "message", message = Message("later", "assistant", "After the follow-up"))
        val tail = root.copy(events = listOf(comment), groupId = api.outer().id, olderCursor = "past")
        val state = ScreenState(selectedId = "chat", history = HistoryPage(1, "chat", listOf(Turn("chat-turn", "completed", messages = emptyList(), outline = root)), revision = "r", observedAt = 1),
            timelines = mapOf("chat-turn" to TimelineWindow(root, root)), historyGroups = mapOf(api.outer().id to TimelineWindow(tail, tail)))
        val opened = setOf(api.outer().key)
        assertEquals(listOf("user", "followup", "later", "final"), conversationRows(state, opened).mapNotNull { it.event?.id })
        val complete = tail.copy(events = listOf(followup, comment), olderCursor = null)
        assertEquals(listOf("user", "followup", "later", "final"), conversationRows(state.copy(historyGroups = mapOf(api.outer().id to TimelineWindow(complete, complete))), opened).mapNotNull { it.event?.id })
    }
    @Test fun groupedBodiesAggregateBeyondSourcePagesButKeepByteAndScopeValidation() {
        val api = LazyApi()
        val events = (1..270).map { TimelineEvent("cmd-$it", "activity", activity = ActivityItem("cmd-$it", "tool", "Terminal", "echo $it", "completed")) }
        val page = TimelinePage(1, "chat", "chat-turn", events, revision = "r", observedAt = 1000, grouped = true, groupId = api.inner().id)
        validateTimeline(page, "chat", "chat-turn")
        assertTrue(runCatching { validateTimeline(page.copy(grouped = false), "chat", "chat-turn") }.isFailure)
        assertTrue(runCatching { validateTimeline(page.copy(groupId = "wrong"), "chat", "chat-turn") }.isFailure)
        val self = TimelineEvent(api.inner().id, "group", group = api.inner())
        assertTrue(runCatching { validateTimeline(page.copy(events = listOf(self)), "chat", "chat-turn") }.isFailure)
    }
    @Test fun refreshedGroupReferencesNeverCreateDuplicateDisclosureKeys() {
        val api = LazyApi(); val old = api.root("chat")
        val replacement = old.events[1].group!!.copy(id = "c".repeat(64))
        val latest = old.copy(events = listOf(TimelineEvent(replacement.id, "group", group = replacement)) + old.events.takeLast(2))
        val merged = mergeTimelineLatest(old, latest)!!
        assertEquals(1, merged.events.count { it.group?.key == replacement.key })
        assertEquals(replacement.id, merged.events.single { it.group != null }.id)
    }
    // The accepted check ID predates the removal of plain history routes.
    @Test fun closedGroupsAndEarlyActivityNeverLoadLegacyPagesEvenWhenHistoryIsDelayed() = runTest {
        val api = LazyApi().apply { historyDelay = 1500 }
        val c = MobileController({ api }, LazyStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); advanceTimeBy(6200); runCurrent()
        assertEquals(0, api.timelineReads); assertTrue(api.groupReads.isEmpty())
        assertEquals(listOf("older", "chat-turn"), historySlice(c.state.value).turns.map { it.id })
        assertEquals(EarlierHistory(cursor = "past"), historySlice(c.state.value).earlier)
        assertEquals(listOf("old", "user", "followup", "final"), conversationRows(c.state.value).mapNotNull { it.event?.id }); c.background()
    }
    @Test fun twoLevelsLoadSeparatelyDeduplicateFollowupsAndReuseBodiesAndCommandIdentity() = runTest {
        val api = LazyApi(); val c = MobileController({ api }, LazyStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.loadHistoryGroup("chat-turn", api.outer()); c.loadHistoryGroup("chat-turn", api.outer()); runCurrent()
        val outerRows = conversationRows(c.state.value, setOf(api.outer().key))
        assertEquals(listOf("old", "user", "comment", "followup", "final"), outerRows.mapNotNull { it.event?.id })
        assertEquals(1, outerRows.count { it.event?.id == "followup" })
        assertEquals("An action group must use the action header, not a preceding-work count", 0, outerRows.single { it.remoteGroup?.kind == "actions" }.previousCount)
        assertFalse(outerRows.any { it.event?.id == "cmd-1" }); assertEquals(1, api.groupReads.size)
        c.loadHistoryGroup("chat-turn", api.inner()); runCurrent()
        val all = conversationRows(c.state.value, setOf(api.outer().key, api.inner().key))
        assertEquals(listOf("old", "user", "comment", "cmd-1", "cmd-2", "followup", "final"), all.mapNotNull { it.event?.id })
        c.loadHistoryGroup("chat-turn", api.outer()); c.loadHistoryGroup("chat-turn", api.inner()); runCurrent()
        assertEquals(2, api.groupReads.size)
        c.openActivityDetail("chat-turn", "cmd-1"); runCurrent(); assertEquals(listOf("cmd-1"), api.details)
        c.background(); c.foreground(); runCurrent(); c.loadHistoryGroup("chat-turn", api.outer()); runCurrent()
        assertEquals(2, api.groupReads.size); c.background()
    }
    @Test fun errorsDoNotStormAndOnlyExplicitRetryLoadsAgain() = runTest {
        val api = LazyApi().apply { fail = true }; val c = MobileController({ api }, LazyStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.loadHistoryGroup("chat-turn", api.outer()); runCurrent()
        assertNotNull(c.state.value.historyGroups[api.outer().id]?.error)
        repeat(5) { c.loadHistoryGroup("chat-turn", api.outer()) }; runCurrent(); assertEquals(1, api.groupReads.size)
        api.fail = false; c.loadHistoryGroup("chat-turn", api.outer(), retry = true); runCurrent()
        assertEquals(2, api.groupReads.size); assertNotNull(c.state.value.historyGroups[api.outer().id]?.page); c.background()
    }
    @Test fun lateOldSelectionCannotAdmitAGroupEvenIfAnotherChatReusesAnId() = runTest {
        val api = object : LazyApi() {
            override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
                if (id == "chat") withContext(NonCancellable) { delay(500) }
                return super.historyGroup(token, id, turnId, groupId, cursor)
            }
        }
        val c = MobileController({ api }, LazyStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.loadHistoryGroup("chat-turn", api.outer()); runCurrent()
        c.select("other"); runCurrent(); advanceTimeBy(700); runCurrent()
        assertEquals("other", c.state.value.selectedId); assertTrue(c.state.value.historyGroups.isEmpty()); c.background()
    }
}
