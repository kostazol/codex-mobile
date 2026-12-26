package dev.codex.mobile

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test
import java.io.IOException

@OptIn(ExperimentalCoroutinesApi::class)
class CrossServerActiveCatalogTest {
    @Test fun connectionErrorsKeepTheirCauseThroughTheCatalogAndSearch() = runTest {
        val failures = mapOf(
            "busy" to (ApiFailure(503, "load", code = "source_busy") to FeedProblem.Busy),
            "revoked" to (ApiFailure(401, "device", code = "device_revoked") to FeedProblem.Revoked),
            "changed" to (ApiFailure(401, "identity", code = "server_identity_changed") to FeedProblem.IdentityChanged),
            "forbidden" to (ApiFailure(403, "denied") to FeedProblem.Access),
            "auth" to (ApiFailure(503, "session", code = "pairing_unavailable") to FeedProblem.Access),
            "offline" to (ApiFailure(0, "transport") to FeedProblem.Offline),
            "unavailable" to (ApiFailure(503, "service") to FeedProblem.Unavailable)
        )
        val catalog = CrossServerActiveCatalog { throw failures.getValue(it).first }
        val results = mutableMapOf<String, FeedProblem?>()
        catalog.refresh(failures.keys.toList()) { results[it.origin] = it.problem }
        assertEquals(failures.mapValues { it.value.second }, results)
        failures.values.forEach { (failure, problem) -> assertEquals(problem, failure.feedProblem(search = true)) }
        assertEquals(FeedProblem.Incomplete, ApiFailure(503, "partial", code = "thread_search_incomplete").feedProblem(true))
        assertEquals(FeedProblem.Unsupported, ApiFailure(501, "legacy").feedProblem(true))
    }

    @Test fun healthyPeersKeepRefreshingDuringOtherPeersTimeoutsAndStopWithTheFeed() = runTest {
        val fast = FeedConnection("fast", "a", "phone", "account")
        val slow = fast.copy(origin = "slow")
        val calls = mutableListOf<String>()
        val catalog = CrossServerActiveCatalog { origin ->
            calls += origin
            if (origin == "slow") awaitCancellation()
            page(emptyList(), emptyList(), "observed")
        }
        val delivered = mutableListOf<Pair<String, Boolean>>()
        val observation = launch {
            catalog.observe(listOf(fast, slow, fast)) { key, result -> delivered += key.origin to (result.page != null) }
        }
        advanceTimeBy(5_001)
        assertEquals(2, calls.count { it == "fast" })
        assertEquals(1, calls.count { it == "slow" })
        assertEquals(listOf("fast" to true, "fast" to true), delivered)
        advanceTimeBy(5_000)
        assertEquals(3, delivered.count { it == ("fast" to true) })
        assertEquals(1, delivered.count { it == ("slow" to false) })
        observation.cancelAndJoin()
        advanceTimeBy(15_000)
        assertEquals(4, calls.size)
    }

    @Test fun aNewerLivePageWinsOverAnOlderPendingReadOnlyForTheExactPairing() = runTest {
        val key = FeedConnection("office", "server", "phone", "account")
        val pending = CompletableDeferred<ChatPage>()
        val catalog = CrossServerActiveCatalog { pending.await() }
        val delivered = mutableListOf<String?>()
        val observation = launch { catalog.observe(listOf(key)) { _, result -> delivered += result.page?.revision } }
        runCurrent()
        val first = page(emptyList(), emptyList(), "observed")
        catalog.publish(key.copy(accountEpoch = "retired"), catalog.beginRead(), first.copy(revision = "other"))
        runCurrent()
        assertEquals(emptyList<String>(), delivered)
        catalog.publish(key, catalog.beginRead(), first.copy(revision = "live"))
        runCurrent()
        pending.complete(first.copy(revision = "old"))
        runCurrent()
        assertEquals(listOf("live"), delivered)
        observation.cancelAndJoin()
    }

    @Test fun pollingLimitsConcurrentReadsAcrossAllSavedComputers() = runTest {
        val gates = (1..5).associate { it.toString() to CompletableDeferred<Unit>() }
        val started = mutableSetOf<String>()
        val catalog = CrossServerActiveCatalog { origin ->
            started += origin
            gates.getValue(origin).await()
            page(emptyList(), emptyList(), "observed")
        }
        val observer = launch { catalog.observe(gates.keys.map { FeedConnection(it, it, "phone", "owner") }) { _, _ -> } }
        runCurrent()
        assertEquals(3, started.size)
        gates.getValue(started.first()).complete(Unit)
        runCurrent()
        assertEquals(4, started.size)
        observer.cancelAndJoin()
    }

    @Test fun mergesOnlyPriorityRowsAndReportsOfflinePeersIndependently() = runTest {
        val running = Chat("same", "Running", 1, "running")
        val queued = Chat("same", "Queued", 2, "idle", queued = true)
        val recent = Chat("recent", "Recent", 3, "idle")
        val results = mutableMapOf<String, CrossServerActiveSource>()
        val reads = mutableListOf<String>()
        val catalog = CrossServerActiveCatalog { origin ->
            reads += origin
            when (origin) {
                "a" -> page(listOf(running, running), listOf(recent), "observed")
                "c" -> page(listOf(queued), listOf(recent), "complete")
                else -> throw IOException("Synthetic connection failure")
            }
        }

        catalog.refresh(listOf("a", "b", "c", "a")) { results[it.origin] = it }

        assertEquals(3, reads.size)
        assertEquals(CrossServerActiveSource("a", listOf(running), CrossServerActiveStatus.Available, "observed", listOf(recent)), results["a"])
        assertEquals(CrossServerActiveSource("b", status = CrossServerActiveStatus.Unavailable), results["b"])
        assertEquals(CrossServerActiveSource("c", listOf(queued), CrossServerActiveStatus.Available, "complete", listOf(recent)), results["c"])
    }

    @Test fun quickRowsLimitAndSortRecentsWithinFilterAndKeepPerServerIdentity() {
        val running = Chat("active", "Running", 21, "running")
        val waiting = Chat("waiting", "Waiting", 1, "waiting")
        val same = Chat("same", "Same ID", 20, "idle")
        val fromA = CrossServerActiveSource("a", chats = listOf(running, waiting), status = CrossServerActiveStatus.Available,
            recent = listOf(same.copy(updatedAt = 18), same, running.copy(phase = "idle")) +
                (2..12 step 2).map { Chat("a-$it", "Recent A", it.toLong(), "idle") })
        val fromB = CrossServerActiveSource("b", status = CrossServerActiveStatus.Available,
            recent = listOf(same.copy(updatedAt = 19), running.copy(phase = "idle", updatedAt = 17)) +
                (1..11 step 2).map { Chat("b-$it", "Recent B", it.toLong(), "idle") })
        val offline = CrossServerActiveSource("offline", status = CrossServerActiveStatus.Unavailable, recent = listOf(same.copy(updatedAt = 99)))

        val all = quickServerChatRows(listOf(fromA, fromB, offline))
        assertEquals(listOf("a" to waiting, "a" to running), all.active)
        assertEquals(listOf("a" to "same", "b" to "same", "b" to "active", "a" to "a-12", "b" to "b-11",
            "a" to "a-10", "b" to "b-9", "a" to "a-8", "b" to "b-7", "a" to "a-6"), all.recent.map { (origin, chat) -> origin to chat.id })
        assertEquals(listOf(20L, 19L, 17L, 12L, 11L, 10L, 9L, 8L, 7L, 6L), all.recent.map { (_, chat) -> chat.updatedAt })

        val filtered = quickServerChatRows(listOf(fromB))
        assertEquals(emptyList<Pair<String, Chat>>(), filtered.active)
        assertEquals(listOf("same", "active", "b-11", "b-9", "b-7", "b-5", "b-3", "b-1"), filtered.recent.map { (_, chat) -> chat.id })
        assertEquals(setOf("b"), filtered.recent.map { (origin, _) -> origin }.toSet())
    }

    @Test fun searchAcrossLoadedPagesPrecedesTheLimitAndKeepsPriorityAuthoritative() {
        val active = Chat("active", "Current title", 25, "running")
        val old = Chat("old", "Archive", 2, "idle", project = "Find me")
        val first = CrossServerActiveSource("a", listOf(active), CrossServerActiveStatus.Available,
            recent = (10..19).map { Chat("recent-$it", "Other", it.toLong(), "idle") })
        val second = CrossServerActiveSource("b", status = CrossServerActiveStatus.Available, recent = listOf(old))
        val stale = first.copy(recent = first.recent + active.copy(title = "Find me", phase = "idle"))
        val results = quickServerChatRows(listOf(stale, second)) { (_, chat) ->
            chat.title == "Find me" || chat.project == "Find me"
        }
        assertEquals(emptyList<Pair<String, Chat>>(), results.active)
        assertEquals(listOf("b" to old), results.recent)
    }

    @Test fun aSlowOriginDoesNotDelayAnotherAndTimesOut() = runTest {
        val results = mutableMapOf<String, CrossServerActiveSource>()
        val catalog = CrossServerActiveCatalog { origin ->
            if (origin == "slow") awaitCancellation()
            page(emptyList(), emptyList(), "observed")
        }
        val refresh = launch { catalog.refresh(listOf("slow", "fast")) { results[it.origin] = it } }

        runCurrent()
        assertFalse(refresh.isCompleted)
        assertEquals(setOf("fast"), results.keys)
        assertEquals(CrossServerActiveStatus.Available, results["fast"]?.status)

        advanceUntilIdle()
        assertEquals(CrossServerActiveStatus.Unavailable, results["slow"]?.status)
    }

    private fun page(priority: List<Chat>, recent: List<Chat>, coverage: String) =
        ChatPage(1, priority, recent, revision = "catalog", observedAt = 1, activityCoverage = coverage)
}
