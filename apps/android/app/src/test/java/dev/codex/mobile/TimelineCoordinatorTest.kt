package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

private fun timelineAccess(api: MobileApi) = object : AuthorizedSession {
    override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T = block(api, "synthetic-access")
}
private class TimelineMemory : TimelineStorage {
    private val snapshots = mutableMapOf<String, TimelineSnapshot>()
    override fun latestTimeline(threadId: String?) = snapshots[threadId]
    override fun rememberTimeline(threadId: String, page: TimelinePage) { snapshots[threadId] = TimelineSnapshot(page, 1000, TIMELINE_PROJECTION_VERSION) }
}
private suspend fun reading(api: OwnedHistoryApi, id: String) = TimelineContext(id, api.history("synthetic", id).body, null, HistoryPosition(), ownedHistoryCapabilities, true)

@OptIn(ExperimentalCoroutinesApi::class)
class TimelineCoordinatorTest {
    @Test fun freshUnlistedActivityTurnPollsItsOwnRootBeforeHistoryMetadata() = runTest {
        val reads = mutableListOf<String>()
        val api = object : OwnedHistoryApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                reads += turnId
                return Reply(TimelinePage(1, id, turnId, emptyList(), revision = "live", observedAt = 1000, grouped = true))
            }
        }
        val activity = ActivityPage(1, "old", "live-turn", "running", emptyList(), revision = "live", observedAt = 1000)
        var context = reading(api, "old").copy(activity = activity, activityConfirmedAt = 1000)
        val c = TimelineCoordinator(timelineAccess(api), TimelineMemory(), backgroundScope,
            { 1000 + testScheduler.currentTime }, { context }, {}, {}, {})
        try {
            c.startPolling(); runCurrent()
            assertTrue(reads.isEmpty())
            context = context.copy(activityCurrent = true, activity = activity.copy(threadId = "other"))
            advanceTimeBy(5000); runCurrent()
            assertTrue(reads.isEmpty())
            context = context.copy(activity = activity, activityConfirmedAt = 0)
            advanceTimeBy(15_000); runCurrent()
            // The initially fresh observation may be read once, but it cannot
            // keep dispatching after its local confirmation ages out.
            val before = reads.size
            advanceTimeBy(5000); runCurrent()
            assertEquals(before, reads.size)
            context = context.copy(activityConfirmedAt = 1000 + testScheduler.currentTime)
            advanceTimeBy(5000); runCurrent()
            assertEquals(before + 1, reads.size)
            assertTrue(reads.all { it == "live-turn" })
            assertEquals("live-turn", c.state.value.timelines["live-turn"]?.page?.turnId)
            assertTrue(context.history!!.turns.none { it.id == "live-turn" })
        } finally { c.stop() }
    }

    @Test fun lateEarlyRootCannotReplaceAnInstalledMetadataOutline() = runTest {
        val id = "old"
        val turnId = "live-turn"
        val message = Message("live-user", "user", "Synthetic accepted request")
        val metadataRoot = TimelinePage(1, id, turnId, listOf(TimelineEvent(message.id, "message", message = message)),
            revision = "metadata", observedAt = 1001, grouped = true)
        val stale = metadataRoot.copy(events = emptyList(), revision = "stale", observedAt = 1000)
        val refreshed = metadataRoot.copy(revision = "refreshed", observedAt = 1002)
        val release = CompletableDeferred<Unit>()
        val revisions = mutableListOf<String?>()
        val api = object : OwnedHistoryApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                revisions += revision
                assertEquals(metadataRoot.turnId, turnId)
                if (revisions.size == 1) {
                    release.await()
                    return Reply(stale)
                }
                return Reply(refreshed)
            }
        }
        val activity = ActivityPage(1, id, turnId, "running", emptyList(), revision = "live", observedAt = 1000)
        var context = TimelineContext(id, HistoryPage(1, id, emptyList(), revision = "before", observedAt = 1000),
            activity, HistoryPosition(), ownedHistoryCapabilities, true, activityCurrent = true, activityConfirmedAt = 1000)
        val storage = TimelineMemory()
        val c = TimelineCoordinator(timelineAccess(api), storage, backgroundScope,
            { 1000 + testScheduler.currentTime }, { context }, {}, {}, {})
        try {
            c.startPolling(); runCurrent()
            assertEquals(listOf<String?>(null), revisions)
            val history = context.history!!.copy(turns = listOf(Turn(turnId, "inProgress", messages = listOf(message), outline = metadataRoot)))
            c.installHistoryOutlines(history)
            context = context.copy(history = history)
            assertEquals(metadataRoot, c.state.value.timelines[turnId]?.page)
            release.complete(Unit); runCurrent()
            val retained = c.state.value.timelines.getValue(turnId)
            assertEquals(metadataRoot, retained.page)
            assertEquals(metadataRoot, retained.latest)
            assertTrue(retained.current)
            assertFalse(retained.busy)
            assertNull(storage.latestTimeline(id))

            advanceTimeBy(5000); runCurrent()
            assertEquals(listOf(null, "metadata"), revisions)
            assertEquals(refreshed, c.state.value.timelines[turnId]?.latest)
            assertEquals(refreshed, storage.latestTimeline(id)?.page)
        } finally { release.complete(Unit); c.stop() }
    }

    @Test fun refreshedLegacyCacheIsUpgradedWhileRootMetadataIsStillPending() = runTest {
        val original = TimelinePage(1, "old", "old-turn", emptyList(), revision = "legacy", observedAt = 1000)
        val fresh = original.copy(revision = "current", grouped = true)
        var stored = TimelineSnapshot(original, 1000, 0)
        val storage = object : TimelineStorage {
            override fun latestTimeline(threadId: String?) = stored
            override fun rememberTimeline(threadId: String, page: TimelinePage) { stored = TimelineSnapshot(page, 1000, TIMELINE_PROJECTION_VERSION) }
        }
        val api = object : OwnedHistoryApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?) = Reply(fresh)
        }
        val context = TimelineContext("old", null, null, HistoryPosition(), ownedHistoryCapabilities, true)
        val c = TimelineCoordinator(timelineAccess(api), storage, backgroundScope, { 1000 }, { context }, {}, {}, {})
        c.restore(mapOf("old-turn" to TimelineWindow(original)), emptyMap()); c.loadTimeline("old-turn", false, false, true); runCurrent()
        assertEquals(fresh, stored.page); assertEquals(TIMELINE_PROJECTION_VERSION, stored.projectionVersion)
        c.stop()
    }
    @Test fun closedOutlinesDeduplicateRequestsAndRetainCachedBodiesThroughExplicitRetry() = runTest {
        val reads = mutableListOf<String>(); var failing = false
        val api = object : OwnedHistoryApi() {
            override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
                reads += groupId
                if (failing) throw ApiFailure(503, "Synthetic body read outage", true)
                return super.historyGroup(token, id, turnId, groupId, cursor)
            }
        }
        val context = reading(api, "old"); val changes = mutableListOf<TimelineState>()
        val coordinator = TimelineCoordinator(timelineAccess(api), TimelineMemory(), backgroundScope, { 1000 }, { context }, {}, { fail("Unexpected revocation") }, { changes += it })
        coordinator.installHistoryOutlines(context.history!!)
        assertTrue(reads.isEmpty()); assertTrue(coordinator.state.value.historyGroups.isEmpty())
        val group = api.group("old", 0)
        coordinator.loadHistoryGroup("old-turn", group); coordinator.loadHistoryGroup("old-turn", group); runCurrent()
        assertEquals(listOf(group.id), reads); val body = coordinator.state.value.historyGroups.getValue(group.id).page
        assertNotNull(body); assertTrue(changes.any { it.historyGroups[group.id]?.busy == true })
        coordinator.loadHistoryGroup("old-turn", group); runCurrent(); assertEquals(1, reads.size)
        failing = true; coordinator.loadHistoryGroup("old-turn", group, retry = true); runCurrent()
        assertEquals(body, coordinator.state.value.historyGroups[group.id]?.page); assertNotNull(coordinator.state.value.historyGroups[group.id]?.error)
        repeat(3) { coordinator.loadHistoryGroup("old-turn", group) }; runCurrent(); assertEquals(2, reads.size)
        failing = false; coordinator.loadHistoryGroup("old-turn", group, retry = true); runCurrent()
        assertEquals(3, reads.size); assertNull(coordinator.state.value.historyGroups[group.id]?.error); assertTrue(coordinator.state.value.historyGroups[group.id]?.current == true)
        coordinator.stop()
    }

    @Test fun lateOldCleanupCannotRemoveTheNewOwnersSameGroupJob() = runTest {
        val oldRelease = CompletableDeferred<Unit>(); val newRelease = CompletableDeferred<Unit>(); val reads = mutableListOf<String>()
        val api = object : OwnedHistoryApi() {
            override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
                reads += id
                if (id == "old") withContext(NonCancellable) { oldRelease.await() } else newRelease.await()
                return super.historyGroup(token, id, turnId, groupId, cursor)
            }
        }
        var context = reading(api, "old")
        val coordinator = TimelineCoordinator(timelineAccess(api), TimelineMemory(), backgroundScope, { 1000 }, { context }, {}, {}, {})
        try {
            coordinator.installHistoryOutlines(context.history!!)
            coordinator.loadHistoryGroup("old-turn", api.group("old", 0)); coordinator.loadHistoryGroup("old-turn", api.group("old", 1)); runCurrent()
            assertEquals(listOf("old", "old"), reads)
            context = reading(api, "new"); coordinator.restore(emptyMap(), emptyMap()); coordinator.installHistoryOutlines(context.history!!)
            coordinator.loadHistoryGroup("new-turn", api.group("new", 0)); runCurrent(); assertEquals(listOf("old", "old", "new"), reads)
            oldRelease.complete(Unit); runCurrent()
            coordinator.loadHistoryGroup("new-turn", api.group("new", 0)); runCurrent(); assertEquals(3, reads.size)
            assertTrue(coordinator.state.value.historyGroups.getValue(api.group("new", 0).id).busy)
            newRelease.complete(Unit); runCurrent()
            assertEquals("new", coordinator.state.value.historyGroups.getValue(api.group("new", 0).id).page?.threadId)
        } finally { oldRelease.complete(Unit); newRelease.complete(Unit); coordinator.stop(); runCurrent() }
    }

    @Test fun currentRevocationCanClearTheFeatureThenCompleteSuspendingPrivateCleanup() = runTest {
        val api = object : OwnedHistoryApi() {
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> = throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked")
        }
        val context = reading(api, "old"); var cleanupCompleted = false
        lateinit var coordinator: TimelineCoordinator
        coordinator = TimelineCoordinator(timelineAccess(api), TimelineMemory(), backgroundScope, { 1000 }, { context }, {}, {
            coordinator.clear(currentCoroutineContext()[Job]); delay(1); cleanupCompleted = true
        }, {})
        coordinator.installHistoryOutlines(context.history!!); coordinator.loadTimeline("old-turn", older = false, reset = false, explicit = true)
        runCurrent(); advanceTimeBy(2); runCurrent()
        assertTrue(cleanupCompleted); assertTrue(coordinator.state.value.timelines.isEmpty()); assertTrue(coordinator.state.value.historyGroups.isEmpty())
        coordinator.stop()
    }
}
