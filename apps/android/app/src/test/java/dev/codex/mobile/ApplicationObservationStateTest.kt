package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class ApplicationObservationStore : PrivateStore {
    var value = SavedState(serverUrl = "https://observation.example.invalid", session = observationSession,
        selectedId = "old", drafts = mapOf("old" to "Independent main draft"))
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}

@OptIn(ExperimentalCoroutinesApi::class)
class ApplicationObservationStateTest {
    @Test fun catalogFailureCannotMarkFreshMessagesOfflineAndRecoveryClearsItsOwnWarning() = runTest {
        var catalogUnavailable = false
        var historyNotModified = false
        var historyReads = 0
        val api = object : ObservationApi() {
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                if (catalogUnavailable) throw ApiFailure(503, "Synthetic catalog outage", true)
                if (revision != null) return Reply(notModified = true)
                return super.chats(token, cursor, revision)
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                if (historyNotModified) return Reply(notModified = true)
                historyReads++
                return Reply(HistoryPage(1, id, listOf(Turn("$id-turn", "completed",
                    messages = listOf(Message("message-$historyReads", "assistant", "Fresh message $historyReads")))),
                    revision = "history-$historyReads", observedAt = 1000))
            }
        }
        val store = ApplicationObservationStore()
        val controller = MobileController({ api }, store, backgroundScope) { testScheduler.currentTime }
        try {
            runCurrent(); controller.foreground(); runCurrent()
            assertEquals("Fresh message 1", controller.state.value.history?.turns?.single()?.messages?.single()?.text)
            assertTrue(conversationReadFailures(controller.state.value).isEmpty())
            catalogUnavailable = true
            advanceTimeBy(5000); runCurrent()
            assertEquals("Fresh message 2", controller.state.value.history?.turns?.single()?.messages?.single()?.text)
            assertNull("A failed catalog cannot replace a successful history observation", controller.state.value.historyError)
            assertEquals("Up to date", controller.state.value.freshness)
            assertEquals("Synthetic catalog outage", controller.state.value.listError)
            assertEquals(listOf(ConversationReadArea.Catalog), conversationReadFailures(controller.state.value).map { it.area })
            advanceTimeBy(1000); runCurrent()
            assertEquals("Fresh message 3", controller.state.value.history?.turns?.single()?.messages?.single()?.text)
            assertNull(controller.state.value.historyError)
            catalogUnavailable = false
            historyNotModified = true
            advanceTimeBy(2000); runCurrent()
            assertEquals("Fresh message 3", controller.state.value.history?.turns?.single()?.messages?.single()?.text)
            assertTrue("Successful recovery must leave no stale Retry cause", conversationReadFailures(controller.state.value).isEmpty())
            assertEquals("Independent main draft", controller.state.value.draft)
            assertEquals(observationSession.refreshToken, store.value.session?.refreshToken)
        } finally { controller.background(); runCurrent() }
    }

    @Test fun identityFailureRemainsVisibleUntilTheCurrentReadOwnerRecovers() = runTest {
        var identityUnavailable = true
        var historyReads = 0
        val api = object : ObservationApi() {
            override suspend fun identity(token: String): Identity {
                if (identityUnavailable) throw ApiFailure(503, "Synthetic identity outage", true)
                return super.identity(token)
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                historyReads++
                return super.history(token, id, cursor, revision)
            }
        }
        val store = ApplicationObservationStore()
        val controller = MobileController({ api }, store, backgroundScope) { testScheduler.currentTime }
        try {
            runCurrent(); controller.foreground(); runCurrent()
            assertEquals(0, historyReads)
            assertEquals("Synthetic identity outage", controller.state.value.historyError)
            assertEquals(listOf(ConversationReadArea.History), conversationReadFailures(controller.state.value).map { it.area })
            identityUnavailable = false
            advanceTimeBy(1000); runCurrent()
            assertEquals(1, historyReads)
            assertTrue(conversationReadFailures(controller.state.value).isEmpty())
            assertEquals("Independent main draft", controller.state.value.draft)
            assertEquals(observationSession.refreshToken, store.value.session?.refreshToken)
        } finally { controller.background(); runCurrent() }
    }

    @Test fun parallelPrimaryFailuresRetainTheirOwnCausesAndRecoverIndependently() = runTest {
        var catalogUnavailable = true
        var historyUnavailable = true
        val api = object : ObservationApi() {
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                if (catalogUnavailable) throw ApiFailure(503, "Synthetic catalog outage", true)
                return super.chats(token, cursor, revision)
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                if (historyUnavailable) throw ApiFailure(503, "Synthetic history outage", true)
                return super.history(token, id, cursor, revision)
            }
        }
        val controller = MobileController({ api }, ApplicationObservationStore(), backgroundScope) { testScheduler.currentTime }
        try {
            runCurrent(); controller.foreground(); runCurrent()
            assertEquals("Synthetic catalog outage", controller.state.value.listError)
            assertEquals("Synthetic history outage", controller.state.value.historyError)
            assertEquals(setOf("Synthetic catalog outage", "Synthetic history outage"), conversationProblemMessages(conversationReadFailures(controller.state.value)).toSet())
            catalogUnavailable = false
            advanceTimeBy(1000); runCurrent()
            assertNull(controller.state.value.listError)
            assertEquals("Synthetic history outage", controller.state.value.historyError)
            assertEquals(listOf(ConversationReadArea.History), conversationReadFailures(controller.state.value).map { it.area })
            historyUnavailable = false
            advanceTimeBy(2000); runCurrent()
            assertTrue(conversationReadFailures(controller.state.value).isEmpty())
            assertEquals("Up to date", controller.state.value.freshness)
        } finally { controller.background(); runCurrent() }
    }

    @Test fun replacingOrStoppingBeforeDispatchSettlesTheOriginalFirstRead() = runTest {
        for (replace in listOf(true, false)) {
            val store = ApplicationObservationStore()
            val controller = MobileController({ ObservationApi() }, store, backgroundScope) { 1000 }
            try {
                runCurrent()
                val previous = CompletableDeferred<Unit>()
                val current = CompletableDeferred<Unit>()
                controller.foreground(firstRead = previous)
                if (replace) controller.foreground(firstRead = current) else controller.background()
                assertTrue("A first-read waiter cannot depend on a cancelled loop ever starting", previous.isCompleted)
                runCurrent()
                if (replace) {
                    assertTrue(current.isCompleted)
                    assertEquals("old", controller.state.value.history?.threadId)
                }
                assertEquals("Independent main draft", controller.state.value.draft)
                assertNotNull(store.value.session)
            } finally { controller.background(); runCurrent() }
        }
    }
}
