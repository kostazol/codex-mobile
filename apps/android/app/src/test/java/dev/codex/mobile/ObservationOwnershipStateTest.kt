package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

internal val observationCapabilities = ownedHistoryCapabilities.copy(activity = true, activityDetails = true, subagents = true)
internal val observationSession = Session(1, "observation-server", "observation-account", observationCapabilities, "device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private class ObservationStore : PrivateStore {
    var value = SavedState(serverUrl = "https://observation.example.invalid", session = observationSession, selectedId = "old", drafts = mapOf("old" to "Parent draft", "new" to "Independent new draft"))
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}
internal open class ObservationApi : OwnedHistoryApi() {
    override suspend fun identity(token: String) = Identity(1, observationSession.serverId, observationSession.accountEpoch, observationCapabilities)
    override suspend fun activity(token: String, id: String, revision: String?) = Reply(ActivityPage(1, id, "$id-turn", "running", listOf(ActivityItem("command", "tool", "Terminal", "Synthetic command", "completed")), revision = "activity-$id", observedAt = 1000))
    override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?) = Reply(SubagentPage(1, id, agents = listOf(SubagentSummary("$id-child", id, "$id agent", phase = "running", updatedAt = 1000)), revision = "agents-$id", observedAt = 1000))
    override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?) = Reply(ActivityDetail(1, id, turnId, itemId, "tool", "Terminal", "completed", command = "echo synthetic", output = "synthetic output", available = true, revision = "detail-$id", observedAt = 1000))
}

@OptIn(ExperimentalCoroutinesApi::class)
class ObservationOwnershipStateTest {
    // Keep the accepted check ID while verifying that credential refresh keeps one projection.
    @Test fun refreshedCapabilitiesChooseCompactActivityAtActualDispatch() = runTest {
        var clock = 1000L; val tokens = mutableListOf<String>()
        val refreshed = observationSession.copy(accessToken = "refreshed-access")
        val api = object : ObservationApi() {
            override suspend fun refresh(token: String, operationId: String) = refreshed
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                tokens += token
                return Reply(super.activity(token, id, revision).body!!.copy(items = emptyList(), revision = "compact-page"))
            }
        }
        val store = ObservationStore().also { it.value = it.value.copy(session = observationSession.copy(accessExpiresAt = 21_000)) }
        val c = MobileController({ api }, store, backgroundScope) { clock }
        try {
            runCurrent(); c.foreground(); runCurrent()
            assertEquals(listOf(observationSession.accessToken), tokens)
            clock = 12_000; c.refreshActivity(); runCurrent()
            assertEquals(listOf(observationSession.accessToken, refreshed.accessToken), tokens)
            assertTrue(c.state.value.activity!!.items.isEmpty()); assertTrue(c.state.value.activityCurrent)
        } finally { c.background(); runCurrent() }
    }

    @Test fun retiredActivityCannotRevokeTheNewChatOrOverwriteItsSnapshotAndDraft() = runTest {
        val release = CompletableDeferred<Unit>(); var hold = false
        val api = object : ObservationApi() {
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                if (hold && id == "old") { withContext(NonCancellable) { release.await() }; throw ApiFailure(401, "Synthetic old revocation", code = "device_revoked") }
                return super.activity(token, id, revision)
            }
        }
        val store = ObservationStore(); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); assertEquals("old", c.state.value.activity?.threadId)
            hold = true; c.refreshActivity(); runCurrent(); assertTrue(c.state.value.activityBusy)
            c.select("new"); runCurrent()
            assertEquals("new", c.state.value.activity?.threadId); assertTrue(c.state.value.activityCurrent)
            release.complete(Unit); runCurrent()
            assertEquals("new", c.state.value.selectedId); assertEquals("Independent new draft", c.state.value.draft)
            assertNotNull(c.state.value.session); assertNotNull(store.value.session)
            assertEquals("new", store.value.activities["new"]?.page?.threadId); assertNull(c.state.value.activityError)
        } finally { release.complete(Unit); c.background(); runCurrent() }
    }

    @Test fun reopeningAgentsAndDetailsAfterNavigationKeepsTheNewReadingOwner() = runTest {
        val release = CompletableDeferred<Unit>(); var hold = false
        val api = object : ObservationApi() {
            override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> {
                if (hold && id == "old") withContext(NonCancellable) { release.await() }
                return super.subagents(token, id, cursor, revision)
            }
            override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
                if (hold && id == "old") withContext(NonCancellable) { release.await() }
                return super.activityDetail(token, id, turnId, itemId, revision)
            }
        }
        val c = MobileController({ api }, ObservationStore(), backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.openSubagents(); runCurrent()
            hold = true; c.refreshSubagents(); c.openActivityDetail("old-turn", "command"); runCurrent()
            assertTrue(c.state.value.subagentsBusy); assertTrue(c.state.value.activityDetailBusy)
            c.select("new"); runCurrent(); c.openSubagents(); c.openActivityDetail("new-turn", "command"); runCurrent()
            assertEquals("new", c.state.value.subagents?.threadId); assertTrue(c.state.value.subagentsCurrent)
            assertEquals("new", c.state.value.activityDetail?.threadId); assertTrue(c.state.value.activityDetailCurrent)
            release.complete(Unit); runCurrent()
            assertEquals("new-child", c.state.value.subagents?.agents?.single()?.id)
            assertEquals("new", c.state.value.activityDetail?.threadId); assertNull(c.state.value.activityDetailError)
            assertEquals("Independent new draft", c.state.value.draft)
        } finally { release.complete(Unit); c.background(); runCurrent() }
    }
}
