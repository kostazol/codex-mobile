package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class AgentsHarness(api: MobileApi, scope: CoroutineScope, clock: () -> Long) {
    var selected = "old"
    var navigation = AgentNavigationContext("old", Chat("old", "Parent", 1, "running"), null, emptyList(), HistoryPage(1, "old", emptyList(), revision = "parent", observedAt = 1000), emptyMap(), emptyMap(), emptyList(), emptyList())
    var route: AgentNavigation? = null
    var onRevoke: suspend () -> Unit = {}
    val windows = RetainedHistoryWindows()
    val feature = SubagentsCoordinator(object : AuthorizedSession {
        override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T) = block(api, "synthetic")
    }, scope, clock, { SubagentsReadContext(selected, true, observationCapabilities) }, { navigation }, { _, _ -> null }, windows, { route = it }, { onRevoke() }, {})
}

@OptIn(ExperimentalCoroutinesApi::class)
class SubagentsCoordinatorTest {
    @Test fun closedDiscoveryIsSilentAndPollingRetainsPagesUntilExplicitRefresh() = runTest {
        var reads = 0; var fail = false
        val api = object : ObservationApi() {
            override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> {
                reads++; if (fail) throw ApiFailure(503, "Synthetic agent outage", true)
                val range = if (cursor == null) 1..20 else 21..40
                return Reply(SubagentPage(1, id, agents = range.map { SubagentSummary("$id-child-$it", id, "Agent $it", phase = "running", updatedAt = 1000) }, nextCursor = if (cursor == null) "older" else null, revision = "agents-$reads", observedAt = 1000))
            }
        }
        val h = AgentsHarness(api, backgroundScope) { 1000 + testScheduler.currentTime }
        h.feature.refresh(); runCurrent(); assertEquals(0, reads)
        h.feature.open(); runCurrent(); h.feature.more(); runCurrent(); assertEquals(40, h.feature.state.value.page?.agents?.size)
        advanceTimeBy(5001); runCurrent(); assertEquals(3, reads); assertEquals(40, h.feature.state.value.page?.agents?.size)
        fail = true; h.feature.refresh(); runCurrent(); assertEquals(40, h.feature.state.value.page?.agents?.size); assertNotNull(h.feature.state.value.error)
        fail = false; h.feature.refresh(); runCurrent(); assertEquals(20, h.feature.state.value.page?.agents?.size); assertNull(h.feature.state.value.error)
        h.feature.close(); val closedReads = reads; advanceTimeBy(10_001); runCurrent(); assertEquals(closedReads, reads)
    }

    @Test fun oldAgentReadCannotAlterAReopenedOwnersPendingPageOrBackoff() = runTest {
        val oldRelease = CompletableDeferred<Unit>(); val newRelease = CompletableDeferred<Unit>(); var newReads = 0
        val api = object : ObservationApi() {
            override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> {
                if (id == "old") { withContext(NonCancellable) { oldRelease.await() }; throw ApiFailure(429, "Synthetic old throttle", true) }
                newReads++; newRelease.await(); return super.subagents(token, id, cursor, revision)
            }
        }
        val h = AgentsHarness(api, backgroundScope) { 1000 }
        try {
            h.feature.open(); runCurrent(); h.feature.clear(); h.selected = "new"; h.feature.open(); runCurrent()
            oldRelease.complete(Unit); runCurrent(); assertTrue(h.feature.state.value.busy); assertNull(h.feature.state.value.error)
            newRelease.complete(Unit); runCurrent(); assertEquals("new", h.feature.state.value.page?.threadId)
            h.feature.refresh(); runCurrent(); assertEquals(2, newReads); assertTrue(h.feature.state.value.current)
        } finally { oldRelease.complete(Unit); newRelease.complete(Unit); h.feature.clear(); runCurrent() }
    }

    @Test fun childRoutesRetainParentMetadataAndWindowsWhileRejectingUnlistedOrDeepLinks() = runTest {
        val h = AgentsHarness(ObservationApi(), backgroundScope) { 1000 }
        val parentHistory = h.navigation.history
        val window = TimelineWindow(TimelinePage(1, "old", "old-turn", emptyList(), revision = "window", observedAt = 1000))
        h.navigation = h.navigation.copy(timelines = mapOf("old-turn" to window), groups = mapOf("group-id" to window))
        h.feature.open(); runCurrent(); h.feature.openChild("unlisted"); assertNull(h.route)
        h.feature.openChild("old-child"); val child = h.route!!
        assertEquals("old-child", child.chat.id); assertEquals("Parent", child.parents.single().chat.title); assertTrue(child.subagent!!.readOnly)
        h.navigation = h.navigation.copy(threadId = child.chat.id, chat = child.chat, subagent = child.subagent, parents = child.parents)
        h.feature.backToParent(); val returned = h.route!!
        assertEquals("old", returned.chat.id); assertEquals(parentHistory, returned.history); assertTrue(returned.parents.isEmpty())
        assertEquals(setOf("old-turn", "group:group-id"), h.windows.takeTimelines("old")?.keys)
        h.navigation = h.navigation.copy(threadId = "old", parents = (1..4).map { ParentChat(Chat("ancestor-$it", "Ancestor", 1, "running")) })
        h.route = null; h.feature.openChild("old-child"); assertNull(h.route); assertNotNull(h.feature.state.value.error)
        h.feature.clear()
    }

    @Test fun currentAgentRevocationCanClearItsOwnerAndFinishSuspendingCleanup() = runTest {
        val api = object : ObservationApi() {
            override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> = throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked")
        }
        val h = AgentsHarness(api, backgroundScope) { 1000 }; var cleaned = false
        h.onRevoke = { h.feature.clear(currentCoroutineContext()[Job]); delay(1); cleaned = true }
        h.feature.open(); runCurrent(); advanceTimeBy(2); runCurrent()
        assertTrue(cleaned); assertNull(h.feature.state.value.page); assertFalse(h.feature.state.value.visible); h.feature.clear()
    }
}
