package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class PredictionApi : MobileApi by SharedQueueApi() {
    val capabilities = Capabilities(activity = true, composerPredictions = true)
    val session = Session(1, "test-server", "test-account", capabilities, "test-device", "access", "refresh",
        Long.MAX_VALUE, Long.MAX_VALUE)
    val requests = mutableListOf<Pair<String, String>>()
    var turnId = "turn-one"
    var status = "completed"
    var phase = "idle"
    var gate: CompletableDeferred<Unit>? = null
    var result: (String) -> ComposerPrediction = { ComposerPrediction(it, "Run the focused checks.") }
    var sends = 0

    override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
    override suspend fun activity(token: String, id: String, revision: String?) =
        Reply(ActivityPage(1, id, turnId, phase, emptyList(), revision = "$turnId:$phase", observedAt = 1))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) =
        Reply(HistoryPage(1, id, listOf(Turn(turnId, status, messages = emptyList())),
            revision = "$turnId:$status", observedAt = 1))

    override suspend fun composerPrediction(token: String, id: String, turnId: String): ComposerPrediction {
        assertEquals(session.accessToken, token)
        requests += id to turnId
        gate?.await()
        return result(turnId)
    }

    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
        sends++
        error("Accepting a prediction must only edit the local draft.")
    }

    fun store() = SharedQueueStore(SavedState(serverUrl = "https://example.com", session = session, selectedId = "parent"))
}

@OptIn(ExperimentalCoroutinesApi::class)
class ComposerPredictionStateTest {
    @Test fun onlyLatestSuccessfulTurnIsEligible() {
        val api = PredictionApi()
        val latest = Turn("latest", "completed", messages = emptyList())
        val history = HistoryPage(1, "chat", listOf(Turn("older", "completed", messages = emptyList()), latest),
            revision = "history", observedAt = 1)
        val activity = ActivityPage(1, "chat", latest.id, "idle", emptyList(), revision = "activity", observedAt = 1)
        val state = ScreenState(session = api.session, selectedId = "chat", history = history, activity = activity, activityCurrent = true)
        assertEquals(latest.id, state.composerPredictionTarget()?.turnId)
        for (blocked in listOf(
            state.copy(session = api.session.copy(capabilities = Capabilities())),
            state.copy(activityCurrent = false),
            state.copy(retainedHistory = true),
            state.copy(history = history.copy(turns = history.turns + latest.copy(id = "failed", status = "failed"))),
            state.copy(activity = activity.copy(phase = "running")),
            state.copy(activity = activity.copy(turnId = "older")),
            state.copy(draft = " "),
            state.copy(selectedPluginIds = listOf("plugin")),
            state.copy(isSubagent = true),
            state.copy(pendingSend = true),
        )) assertNull(blocked.composerPredictionTarget())
    }

    @Test fun acceptsPredictionOnlyIntoPersistedDraft() = runTest {
        val api = PredictionApi()
        val store = api.store()
        val controller = MobileController({ api }, store, backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        assertTrue("Mounted conversation starts observation", api.requests.isEmpty())
        val observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        try {
            runCurrent()
            assertEquals(listOf("parent" to "turn-one"), api.requests)
            val prediction = requireNotNull(controller.state.value.composerUi().prediction)
            assertEquals("Run the focused checks.", prediction.text)
            assertTrue(controller.acceptComposerPrediction(prediction))
            assertFalse(controller.acceptComposerPrediction(prediction))
            advanceTimeBy(5000); runCurrent()
            assertEquals(prediction.text, controller.state.value.draft)
            assertEquals(prediction.text, store.value.drafts["parent"])
            assertEquals(1, api.requests.size)
            assertEquals(0, api.sends)
        } finally {
            observer.cancel()
            controller.background()
        }
    }

    @Test fun latePredictionCannotReplaceDraftOrReturnAfterLeaving() = runTest {
        val api = PredictionApi()
        val store = api.store()
        val controller = MobileController({ api }, store, backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        var observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        try {
            api.gate = CompletableDeferred()
            runCurrent()
            assertEquals(listOf("parent" to "turn-one"), api.requests)
            controller.draft("My draft")
            runCurrent()
            api.gate?.complete(Unit)
            runCurrent()
            assertEquals("My draft", controller.state.value.draft)
            assertNull(controller.state.value.composerUi().prediction)
            controller.draft("")
            runCurrent()
            assertEquals(1, api.requests.size)

            api.turnId = "turn-two"
            api.gate = CompletableDeferred()
            advanceTimeBy(5000); runCurrent()
            assertEquals("parent" to "turn-two", api.requests.last())
            observer.cancel(); runCurrent()
            api.gate?.complete(Unit)
            runCurrent()
            observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
            runCurrent()
            assertNull(controller.state.value.composerUi().prediction)
            assertEquals(2, api.requests.size)
            assertEquals("", controller.state.value.draft)
            assertEquals(0, api.sends)
        } finally {
            observer.cancel()
            controller.background()
        }
    }

    @Test fun unavailableOrMismatchedPredictionStaysQuiet() = runTest {
        val api = PredictionApi()
        api.result = { throw ApiFailure(404, "Old server") }
        val controller = MobileController({ api }, api.store(), backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        val observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        try {
            runCurrent()
            assertNull(controller.state.value.composerUi().prediction)
            assertTrue(conversationReadFailures(controller.state.value).isEmpty())
            api.turnId = "turn-two"
            api.result = { ComposerPrediction("turn-one", "Old prediction") }
            advanceTimeBy(5000); runCurrent()
            assertEquals(listOf("parent" to "turn-one", "parent" to "turn-two"), api.requests)
            assertNull(controller.state.value.composerUi().prediction)
            assertTrue(conversationReadFailures(controller.state.value).isEmpty())
        } finally {
            observer.cancel()
            controller.background()
        }
    }
}
