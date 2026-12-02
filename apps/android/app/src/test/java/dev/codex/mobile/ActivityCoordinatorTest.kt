package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class ActivityMemory : ActivityStorage {
    val pages = mutableMapOf<String, ActivitySnapshot>()
    override fun activitySnapshot(threadId: String) = pages[threadId]
    override suspend fun rememberActivity(threadId: String, page: ActivityPage) { pages[threadId] = ActivitySnapshot(page, 1000, ACTIVITY_PROJECTION_VERSION) }
}
private class ActivityHarness(api: MobileApi, scope: CoroutineScope) {
    var selected = "old"; var time = 1000L; var commits = 0
    var onRevoke: suspend () -> Unit = {}
    val storage = ActivityMemory()
    val feature = ActivityCoordinator(object : AuthorizedSession {
        override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T) = block(api, "synthetic")
    }, storage, scope, { time }, { ActivityReadContext(selected, true, observationCapabilities) }, { true }, {}, { commits++ }, { onRevoke() }, {})
}

@OptIn(ExperimentalCoroutinesApi::class)
class ActivityCoordinatorTest {
    @Test fun activityAndDetailRevocationsFinishSuspendingPrivateCleanup() = runTest {
        for (detail in listOf(false, true)) {
            val api = object : ObservationApi() {
                override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                    if (!detail) throw ApiFailure(401, "Synthetic revocation", code = "device_revoked")
                    return super.activity(token, id, revision)
                }
                override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> = throw ApiFailure(401, "Synthetic revocation", code = "device_revoked")
            }
            val h = ActivityHarness(api, backgroundScope); var cleaned = false
            h.onRevoke = { h.feature.clear(currentCoroutineContext()[Job]); delay(1); cleaned = true }
            if (detail) h.feature.openDetail("old-turn", "command") else h.feature.startPolling()
            runCurrent(); advanceTimeBy(2); runCurrent()
            assertTrue("Private cleanup must outlive its detecting read", cleaned)
            assertNull(h.feature.state.value.page); assertNull(h.feature.state.value.detailTarget)
            assertFalse(h.feature.state.value.busy); h.feature.clear()
        }
    }

    @Test fun detailsRevalidateOnlyTheirOwnFourEntryMinuteCacheAndRemainVolatile() = runTest {
        val reads = mutableListOf<Pair<String, String?>>()
        val api = object : ObservationApi() {
            override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
                reads += itemId to revision
                return super.activityDetail(token, id, turnId, itemId, revision)
            }
        }
        val h = ActivityHarness(api, backgroundScope)
        fun open(item: String) { h.feature.openDetail("old-turn", item); runCurrent(); assertTrue(h.feature.state.value.detailCurrent); h.feature.closeDetail() }
        (0..4).forEach { open("item-$it") }
        open("item-1"); assertEquals("detail-old", reads.last().second)
        open("item-0"); assertNull("The fifth entry evicts the first", reads.last().second)
        h.time += 60_001; open("item-4"); assertNull("Expired detail bytes cannot authorize not-modified reuse", reads.last().second)
        assertEquals(8, reads.size); assertTrue(h.storage.pages.isEmpty()); assertEquals(0, h.commits)
        h.feature.clear()
    }

    @Test fun retiredProgressAndDetailCannotClearTheNewOwnersPendingReads() = runTest {
        val oldRelease = CompletableDeferred<Unit>(); val newRelease = CompletableDeferred<Unit>()
        val api = object : ObservationApi() {
            suspend fun hold(id: String) { if (id == "old") withContext(NonCancellable) { oldRelease.await() } else newRelease.await() }
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> { hold(id); return super.activity(token, id, revision) }
            override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> { hold(id); return super.activityDetail(token, id, turnId, itemId, revision) }
        }
        val h = ActivityHarness(api, backgroundScope)
        try {
            h.feature.startPolling(); h.feature.openDetail("old-turn", "command"); runCurrent()
            h.feature.stop(); h.feature.clearDetails(); h.selected = "new"
            h.feature.startPolling(); h.feature.openDetail("new-turn", "command"); runCurrent()
            oldRelease.complete(Unit); runCurrent()
            assertTrue(h.feature.state.value.busy); assertTrue(h.feature.state.value.detailBusy); assertTrue(h.storage.pages.isEmpty())
            newRelease.complete(Unit); runCurrent()
            assertEquals("new", h.feature.state.value.page?.threadId); assertEquals("new", h.feature.state.value.detail?.threadId)
            assertTrue(h.feature.state.value.current); assertTrue(h.feature.state.value.detailCurrent); assertEquals(setOf("new"), h.storage.pages.keys)
        } finally { oldRelease.complete(Unit); newRelease.complete(Unit); h.feature.clear(); runCurrent() }
    }
}
