package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class ScheduledReads : ApplicationReads {
    var identityReads = 0; var begins = 0; var preparations = 0
    val catalogs = mutableListOf<Boolean>(); val histories = mutableListOf<Boolean>()
    val projects = mutableListOf<Boolean>(); val failures = mutableListOf<Exception>()
    var identity: suspend () -> Unit = {}
    var onCatalog: suspend (Boolean) -> Unit = {}
    var onHistory: suspend (Boolean) -> Unit = {}
    var onWait: suspend () -> Boolean = { false }
    var onStream: (suspend (() -> Unit, () -> Unit) -> Boolean)? = null
    override fun prepare() { preparations++ }
    override suspend fun validateIdentity() { identityReads++; identity() }
    override fun begin() { begins++ }
    override fun projectChats(reset: Boolean) { projects += reset }
    override suspend fun catalog(reset: Boolean) { catalogs += reset; onCatalog(reset) }
    override suspend fun history(reset: Boolean) { histories += reset; onHistory(reset) }
    override suspend fun observeLiveEvents(onConnected: () -> Unit, onChanged: () -> Unit): Boolean =
        onStream?.invoke(onConnected, onChanged) ?: false
    override suspend fun waitForNextCycle(): Boolean = onWait()
    override suspend fun failed(error: Exception) { failures += error }
}

@OptIn(ExperimentalCoroutinesApi::class)
class ReadObservationSchedulerTest {
    @Test fun immediateCatalogFailureCannotStarveTheParallelHistoryRead() = runTest {
        val reads = ScheduledReads().apply { onCatalog = { throw ApiFailure(503, "Synthetic catalog outage", true) } }
        val scheduler = ReadObservationScheduler(backgroundScope, { ObservationAvailability(true, true) }, reads)
        scheduler.foreground(); runCurrent()
        advanceTimeBy(32000); runCurrent()
        assertEquals(6, reads.catalogs.size); assertEquals(reads.catalogs.size, reads.histories.size)
        assertTrue("Primary failures retain their source feedback without being reported again as application failures", reads.failures.isEmpty())
        assertEquals(1, reads.begins); scheduler.background()
    }
    @Test fun networkOutageKeepsRetryingWithCappedBackoffAndRecoversWithoutATap() = runTest {
        val reads = ScheduledReads().apply { onHistory = { throw transportFailure(java.net.SocketException("Synthetic lost connection")) } }
        val scheduler = ReadObservationScheduler(backgroundScope, { ObservationAvailability(true, true) }, reads)
        scheduler.foreground(); runCurrent()
        for ((index, wait) in listOf(1000L, 2000L, 4000L, 8000L, 16000L, 30000L, 30000L).withIndex()) {
            advanceTimeBy(wait - 1); runCurrent(); assertEquals(index + 1, reads.histories.size)
            advanceTimeBy(1); runCurrent(); assertEquals(index + 2, reads.histories.size)
        }
        reads.onHistory = {}
        advanceTimeBy(30000); runCurrent(); assertEquals(9, reads.histories.size)
        advanceTimeBy(5000); runCurrent(); assertEquals(10, reads.histories.size)
        assertEquals(1, reads.begins)
        scheduler.background(); advanceTimeBy(60000); runCurrent(); assertEquals(10, reads.histories.size)
    }

    @Test fun parallelReadsPreserveRecoveryWindowAndTheFiveSecondCadence() = runTest {
        val catalog = CompletableDeferred<Unit>(); val history = CompletableDeferred<Unit>()
        val reads = ScheduledReads().apply { onCatalog = { catalog.await() }; onHistory = { history.await() } }
        val scheduler = ReadObservationScheduler(backgroundScope, { ObservationAvailability(true, true) }, reads)
        val first = CompletableDeferred<Unit>()
        scheduler.foreground(preserveHistory = true, firstRead = first); runCurrent()
        assertEquals(listOf(true), reads.catalogs); assertEquals(listOf(false), reads.histories)
        assertEquals(listOf(true), reads.projects); assertFalse(first.isCompleted)
        history.complete(Unit); runCurrent(); assertFalse(first.isCompleted)
        catalog.complete(Unit); runCurrent(); assertTrue(first.isCompleted)
        advanceTimeBy(4999); runCurrent(); assertEquals(1, reads.catalogs.size)
        advanceTimeBy(1); runCurrent()
        assertEquals(listOf(true, false), reads.catalogs); assertEquals(listOf(false, false), reads.histories)
        assertEquals(1, reads.identityReads); assertEquals(1, reads.begins)
        scheduler.background(); advanceTimeBy(10_000); runCurrent()
        assertFalse(scheduler.visible); assertEquals(2, reads.catalogs.size)
    }

    @Test fun transientAndRateLimitedFailuresRetainTheirBudgetAndExplicitRecovery() = runTest {
        for (rateLimited in listOf(false, true)) {
            val reads = ScheduledReads().apply { identity = {
                if (rateLimited) throw ApiFailure(429, "Synthetic read throttle", retryable = true)
                else throw IllegalStateException("Synthetic invalid response")
            } }
            val scheduler = ReadObservationScheduler(backgroundScope, { ObservationAvailability(true, true) }, reads)
            val first = CompletableDeferred<Unit>()
            scheduler.foreground(firstRead = first); runCurrent()
            assertTrue(first.isCompleted); assertEquals(1, reads.identityReads); assertEquals(0, reads.begins)
            for ((index, delay) in (if (rateLimited) listOf(60_000L, 60_000L) else listOf(1000L, 2000L)).withIndex()) {
                advanceTimeBy(delay - 1); runCurrent(); assertEquals(index + 1, reads.identityReads)
                advanceTimeBy(1); runCurrent(); assertEquals(index + 2, reads.identityReads)
            }
            advanceTimeBy(if (rateLimited) 59_999 else 120_000); runCurrent(); assertEquals(3, reads.identityReads)
            if (rateLimited) { advanceTimeBy(1); runCurrent(); assertEquals(4, reads.identityReads) }
            assertEquals(if (rateLimited) 4 else 3, reads.failures.size); assertTrue(reads.catalogs.isEmpty())
            reads.identity = {}; scheduler.foreground(); runCurrent()
            assertEquals(if (rateLimited) 5 else 4, reads.identityReads); assertEquals(1, reads.begins); assertEquals(listOf(true), reads.catalogs)
            scheduler.background()
        }
    }

    @Test fun permanentFailureStopsAutomaticReadsWithoutPreventingExplicitRetry() = runTest {
        val reads = ScheduledReads().apply { identity = { throw ApiFailure(403, "Synthetic permanent read refusal") } }
        val scheduler = ReadObservationScheduler(backgroundScope, { ObservationAvailability(true, true) }, reads)
        scheduler.foreground(); runCurrent(); advanceTimeBy(120_000); runCurrent()
        assertEquals(1, reads.identityReads); assertEquals(1, reads.failures.size)
        reads.identity = {}; scheduler.foreground(validateIdentity = false); runCurrent()
        assertEquals(1, reads.identityReads); assertEquals(1, reads.begins); assertEquals(listOf(true), reads.histories)
        scheduler.background()
    }

    @Test fun retiredValidationCannotInitializeReportFailureOrClearTheNextLoop() = runTest {
        val release = CompletableDeferred<Unit>(); var oldJob: Job? = null
        val reads = ScheduledReads().apply { identity = {
            oldJob = currentCoroutineContext().job
            withContext(NonCancellable) { release.await() }
            throw ApiFailure(401, "Synthetic obsolete validation")
        } }
        val scheduler = ReadObservationScheduler(backgroundScope, { ObservationAvailability(true, true) }, reads)
        try {
            val old = CompletableDeferred<Unit>(); scheduler.foreground(firstRead = old); runCurrent()
            reads.identity = {}; scheduler.foreground(); runCurrent()
            assertTrue(old.isCompleted); assertEquals(1, reads.begins); assertEquals(1, reads.catalogs.size)
            release.complete(Unit); runCurrent(); assertTrue(oldJob!!.isCompleted)
            assertTrue(reads.failures.isEmpty()); assertEquals(1, reads.begins)
            advanceTimeBy(5000); runCurrent(); assertEquals(2, reads.catalogs.size)
        } finally { release.complete(Unit); scheduler.background(); runCurrent() }
    }

    @Test fun retirementInsideIdentityOrParallelCatalogLetsPrivateCleanupFinish() = runTest {
        for (fromCatalog in listOf(false, true)) {
            var connected = true; var cleaned = false
            val reads = ScheduledReads()
            val scheduler = ReadObservationScheduler(backgroundScope, { ObservationAvailability(true, connected) }, reads)
            val cleanup: suspend () -> Unit = {
                scheduler.stop(currentCoroutineContext().job)
                delay(1)
                connected = false; cleaned = true
            }
            if (fromCatalog) reads.onCatalog = { cleanup() } else reads.identity = cleanup
            val first = CompletableDeferred<Unit>(); scheduler.foreground(firstRead = first); runCurrent()
            assertTrue(first.isCompleted); assertFalse(cleaned)
            advanceTimeBy(1); runCurrent(); assertTrue("Retiring a read must not cancel its durable cleanup ancestor", cleaned)
            advanceTimeBy(10_000); runCurrent(); assertEquals(if (fromCatalog) 1 else 0, reads.catalogs.size)
            assertTrue(reads.failures.isEmpty()); scheduler.background()
        }
    }

    @Test fun unreadyRestoreAndCancelledScopeSettleWaitersWithoutAdmittingReads() = runTest {
        var ready = false
        val parent = Job(backgroundScope.coroutineContext.job)
        val reads = ScheduledReads()
        val scheduler = ReadObservationScheduler(CoroutineScope(backgroundScope.coroutineContext + parent), { ObservationAvailability(ready, ready) }, reads)
        val unready = CompletableDeferred<Unit>(); scheduler.foreground(firstRead = unready)
        assertTrue(unready.isCompleted); assertTrue(scheduler.visible); assertEquals(0, reads.preparations)
        ready = true
        val cancelled = CompletableDeferred<Unit>(); scheduler.foreground(firstRead = cancelled)
        parent.cancel(); runCurrent()
        assertTrue(cancelled.isCompleted); assertEquals(0, reads.identityReads); assertTrue(reads.catalogs.isEmpty())
        scheduler.background(); assertFalse(scheduler.visible)
    }

    @Test fun hybridWaitWakesImmediatelyOnChangeAndFallsBackToFiveSecondPolling() = runTest {
        val gate = CompletableDeferred<Boolean>()
        var calls = 0
        val reads = ScheduledReads().apply {
            onWait = {
                calls++
                if (calls == 1) gate.await() else false
            }
        }
        val scheduler = ReadObservationScheduler(backgroundScope, { ObservationAvailability(true, true) }, reads)
        scheduler.foreground(); runCurrent()
        assertEquals(1, reads.catalogs.size)
        advanceTimeBy(100); runCurrent()
        assertEquals(1, reads.catalogs.size)
        gate.complete(true); runCurrent()
        assertEquals("Hybrid long-poll wake must refresh immediately without waiting 5s", 2, reads.catalogs.size)
        advanceTimeBy(4999); runCurrent()
        assertEquals(2, reads.catalogs.size)
        advanceTimeBy(1); runCurrent()
        assertEquals("Fallback wait must preserve the 5s polling cadence", 3, reads.catalogs.size)
        scheduler.background()
    }

    @Test fun sseStreamWakesImmediatelyAndFallsBackWhenDisconnected() = runTest {
        val emit = CompletableDeferred<Unit>()
        val closeStream = CompletableDeferred<Unit>()
        var streamStarts = 0
        val reads = ScheduledReads().apply {
            onStream = { onConnected, onChanged ->
                streamStarts++
                if (streamStarts == 1) {
                    onConnected()
                    emit.await()
                    onChanged()
                    closeStream.await()
                    false
                } else {
                    false
                }
            }
        }
        val scheduler = ReadObservationScheduler(backgroundScope, { ObservationAvailability(true, true) }, reads)
        scheduler.foreground(); runCurrent()
        assertEquals(1, reads.catalogs.size)
        advanceTimeBy(10_000); runCurrent()
        assertEquals("Active SSE stream must suppress 5s polling", 1, reads.catalogs.size)
        emit.complete(Unit); runCurrent()
        assertEquals("SSE change signal must trigger an immediate read", 2, reads.catalogs.size)
        closeStream.complete(Unit); runCurrent()
        assertEquals("Stream disconnect wakes the loop to re-enter fallback", 3, reads.catalogs.size)
        advanceTimeBy(5000); runCurrent()
        assertEquals("After SSE becomes unsupported, scheduler falls back to 5s polling", 4, reads.catalogs.size)
        scheduler.background()
    }
}
