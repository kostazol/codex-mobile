package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

internal val ownedHistoryCapabilities = Capabilities(timeline = true)
private val ownedHistorySession = Session(1, "history-server", "history-host", ownedHistoryCapabilities, "history-device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private class OwnedHistoryStore(var value: SavedState = SavedState(serverUrl = "https://history.example.invalid", session = ownedHistorySession, selectedId = "old", drafts = mapOf("old" to "Independent draft"))) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}
internal open class OwnedHistoryApi : MobileApi {
    fun group(id: String, index: Int) = HistoryGroup((if (index == 0) "a" else "b").repeat(64), "work:$id-turn:command-$index", "actions", 1, categories = listOf("commands"))
    fun outline(id: String) = TimelinePage(1, id, "$id-turn", (0..1).map { TimelineEvent(group(id, it).id, "group", group = group(id, it)) }, revision = "outline-$id", observedAt = 1000, grouped = true)
    override suspend fun pair(secret: String, operationId: String) = ownedHistorySession
    override suspend fun refresh(token: String, operationId: String) = ownedHistorySession
    override suspend fun identity(token: String) = Identity(1, ownedHistorySession.serverId, ownedHistorySession.accountEpoch, ownedHistoryCapabilities)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("old", "Old history", 1, "idle"), Chat("new", "New history", 1, "idle")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, listOf(Turn("$id-turn", "completed", messages = emptyList(), outline = outline(id))), revision = "history-$id", observedAt = 1000))
    override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?) = Reply(outline(id))
    override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?) = Reply(TimelinePage(1, id, turnId, listOf(TimelineEvent("$id-command", "activity", activity = ActivityItem("$id-command", "tool", "Terminal", "Synthetic command", "completed"))), revision = "body-$id", observedAt = 1000, grouped = true, groupId = groupId))
    override suspend fun logout(token: String) {}
}

@OptIn(ExperimentalCoroutinesApi::class)
class HistoryOwnershipStateTest {
    @Test fun onlyAVisibleCurrentLatestResultCanAcknowledgeACompletion() = runTest {
        val session = ownedHistorySession.copy(capabilities = ownedHistoryCapabilities.copy(push = true))
        val api = object : OwnedHistoryApi() {
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
        }
        val cached = requireNotNull(api.history("access", "old", null, null).body)
        val disk = OwnedHistoryStore(SavedState(serverUrl = "https://history.example.invalid", session = session,
            selectedId = "old", snapshots = mapOf("old" to Snapshot(cached, 1000, HISTORY_PROJECTION_VERSION))))
        val dispatcher = StandardTestDispatcher(testScheduler)
        val viewed = mutableListOf<Triple<PushUiBinding, String, HistoryPage>>()
        val owner = MobileSessionOwner({ api }, disk, { 1000 }, dispatcher)
        val c = MobileController(backgroundScope, dispatcher, { error("No audio requested") }, { 1000 }, owner,
            conversationNotifications = ConversationNotificationActions(historyViewed = { binding, epoch, page -> viewed += Triple(binding, epoch, page) }))
        try {
            runCurrent()
            val savedView = c.state.value
            c.historyViewed(savedView.historyThreadOwner(), requireNotNull(savedView.history), "old-turn")
            assertTrue(viewed.isEmpty())
            c.foreground(); runCurrent()
            val current = c.state.value
            val page = requireNotNull(current.history)
            assertTrue("Reading from the source alone does not mean a result was displayed.", viewed.isEmpty())
            c.historyViewed(current.historyThreadOwner(), page, "not-rendered")
            assertTrue(viewed.isEmpty())
            c.historyViewed(current.historyThreadOwner(), page, "old-turn")
            assertEquals(listOf(Triple(requireNotNull(current.pushUiBinding()), session.accountEpoch, cached)), viewed)
            c.background(); runCurrent()
            c.historyViewed(current.historyThreadOwner(), page, "old-turn")
            c.foreground(); runCurrent()
            c.select("new"); runCurrent()
            c.historyViewed(current.historyThreadOwner(), page, "old-turn")
            assertEquals(1, viewed.size)
        } finally { c.background(); runCurrent() }
    }

    @Test fun revocationInsideATimelineReadClearsTheCurrentScreenAndDurablePairing() = runTest {
        var revoked = false
        val api = object : OwnedHistoryApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                if (revoked) throw ApiFailure(401, "Synthetic current device revocation", code = "device_revoked")
                return super.timeline(token, id, turnId, cursor, revision)
            }
        }
        val store = OwnedHistoryStore(); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); assertNotNull(c.state.value.timelines["old-turn"]?.page)
            revoked = true; c.refreshTimeline("old-turn"); runCurrent()
            assertNull("The read which detects revocation must not cancel its own credential cleanup", c.state.value.session)
            assertNull(store.value.session); assertTrue(store.value.drafts.isEmpty()); assertTrue(c.state.value.timelines.isEmpty())
        } finally { c.background(); runCurrent() }
    }

    @Test fun nonCancellableGroupsFromTheOldSelectionCannotExhaustTheNewSelectionsSlots() = runTest {
        val release = CompletableDeferred<Unit>(); val reads = mutableListOf<String>()
        val api = object : OwnedHistoryApi() {
            override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
                reads += id
                if (id == "old") withContext(NonCancellable) { release.await() }
                return super.historyGroup(token, id, turnId, groupId, cursor)
            }
        }
        val c = MobileController({ api }, OwnedHistoryStore(), backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent()
            c.loadHistoryGroup("old-turn", api.group("old", 0)); c.loadHistoryGroup("old-turn", api.group("old", 1)); runCurrent()
            assertEquals(listOf("old", "old"), reads)
            c.select("new"); runCurrent(); assertEquals("new", c.state.value.history?.threadId)
            assertEquals("Closed groups must remain unloaded", listOf("old", "old"), reads)
            c.loadHistoryGroup("new-turn", api.group("new", 0)); runCurrent()
            assertEquals("The new selection must have independent group admission", listOf("old", "old", "new"), reads)
            val current = c.state.value.historyGroups.getValue(api.group("new", 0).id)
            assertEquals("new", current.page?.threadId); assertTrue(current.current)
            release.complete(Unit); runCurrent()
            assertEquals(current, c.state.value.historyGroups[api.group("new", 0).id]); assertEquals("new", c.state.value.selectedId)
        } finally { release.complete(Unit); c.background(); runCurrent() }
    }
}
