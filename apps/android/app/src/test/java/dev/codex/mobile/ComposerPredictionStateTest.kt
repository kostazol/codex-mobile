package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class PredictionApi(directSend: Boolean = false) : MobileApi by SharedQueueApi() {
    val capabilities = Capabilities(activity = true, commands = directSend, composer = directSend, composerPredictions = true)
    val session = Session(1, "test-server", "test-account", capabilities, "test-device", "access", "refresh",
        Long.MAX_VALUE, Long.MAX_VALUE)
    data class Request(val threadId: String, val turnId: String, val manual: Boolean)

    val requests = mutableListOf<Request>()
    var turnId = "turn-one"
    var status = "completed"
    var phase = "idle"
    var gate: CompletableDeferred<Unit>? = null
    var result: (String) -> ComposerPrediction = { ComposerPrediction(it, "Run the focused checks.") }
    val sentMessages = mutableListOf<MessageRequest>()
    var sendFailure: ApiFailure? = null
    val sends get() = sentMessages.size
    var availableModels = listOf(
        ComposerModel("draft-model", "Current composer", efforts = listOf("low"), defaultEffort = "low"),
        ComposerModel("last-model", "Prior reply", efforts = listOf("high"), defaultEffort = "high"),
    )

    override suspend fun composer(token: String, id: String) = ComposerOptions(
        models = availableModels,
        selectedModel = "draft-model", selectedEffort = "low", canSend = true,
    )

    override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
    override suspend fun activity(token: String, id: String, revision: String?) =
        Reply(ActivityPage(1, id, turnId, phase, emptyList(), revision = "$turnId:$phase", observedAt = 1))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) =
        Reply(HistoryPage(1, id, listOf(Turn(turnId, status, messages = emptyList())),
            revision = "$turnId:$status", observedAt = 1))

    override suspend fun composerPrediction(token: String, id: String, turnId: String, manual: Boolean): ComposerPrediction {
        assertEquals(session.accessToken, token)
        requests += Request(id, turnId, manual)
        gate?.await()
        return result(turnId)
    }

    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
        sentMessages += body
        check(body.delivery == "prediction") { "Accepting a prediction must only edit the local draft." }
        sendFailure?.let { throw it }
        return CommandResult(body.operationId, "accepted", "send")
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
        assertNull(state.composerUi(predictionsVisible = false).predictionTarget)
        val unknownRuntime = state.copy(activity = activity.copy(phase = "unknown"))
        assertNull(unknownRuntime.composerPredictionTarget())
        assertEquals(latest.id, unknownRuntime.composerPredictionTarget(manual = true)?.turnId)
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
        )) {
            assertNull(blocked.composerPredictionTarget())
            assertNull(blocked.composerPredictionTarget(manual = true))
        }
    }

    @Test fun directSendExplainsItsBlockAndRejectsRetiredOffers() {
        val session = PredictionApi(directSend = true).session
        val latest = Turn("latest", "completed", messages = emptyList())
        val history = HistoryPage(1, "chat", listOf(latest), revision = "history", observedAt = 1)
        val activity = ActivityPage(1, "chat", latest.id, "idle", emptyList(), revision = "activity", observedAt = 1)
        val model = ComposerModel("last-model", "Prior reply", efforts = listOf("high"))
        val options = ComposerOptions(models = listOf(model), canSend = true)
        val state = ScreenState(session = session, selectedId = "chat", history = history, activity = activity,
            activityCurrent = true, composer = options)
        val target = requireNotNull(state.composerPredictionTarget())
        val settings = ComposerPredictionSettings("last-model", "high")
        val offer = ComposerPredictionOffer(target, "Read the results.", settings)
        val panel = ComposerPredictionPanelState.Offered(offer)
        val ready = state.copy(composerPredictionPanel = panel)

        assertNull(ready.composerUi().predictionSendBlock)
        assertTrue(ready.composerUi().predictionCanSend)
        assertFalse(state.composerUi().predictionCanSend)
        val withoutSettings = ComposerPredictionOffer(target, offer.text)
        val blockedStates = listOf(
            ready.copy(composerPredictionPanel = ComposerPredictionPanelState.Offered(withoutSettings)) to
                ComposerPredictionSendBlock.PreviousSettingsUnavailable,
            ready.copy(composer = options.copy(models = emptyList())) to ComposerPredictionSendBlock.ModelUnavailable,
            ready.copy(composer = options.copy(models = listOf(model.copy(efforts = listOf("low"))))) to
                ComposerPredictionSendBlock.ModelUnavailable,
            ready.copy(composer = options.copy(queueOnly = true, canSend = false, models = emptyList())) to
                ComposerPredictionSendBlock.DesktopOwner,
            ready.copy(pendingQueueMutation = true) to ComposerPredictionSendBlock.ChatBusy,
            ready.copy(composer = null) to ComposerPredictionSendBlock.ConnectionUnavailable,
            ready.copy(composer = null, composerBusy = true) to ComposerPredictionSendBlock.Loading,
        )
        for ((blocked, reason) in blockedStates) {
            assertEquals(reason, blocked.composerUi().predictionSendBlock)
            assertFalse(blocked.composerUi().predictionCanSend)
        }

        val reopened = ComposerPredictionOffer(target, offer.text, settings)
        val replacement = ComposerPredictionPanelState.Offered(reopened)
        assertNotEquals(panel, replacement)
        val current = ready.copy(composerPredictionPanel = replacement)
        assertEquals(ComposerPredictionSendBlock.ChatBusy, current.composerPredictionSendBlock(offer))
        assertEquals(ComposerPredictionSendBlock.ChatBusy,
            ready.copy(activity = activity.copy(phase = "running")).composerPredictionSendBlock(offer))
        assertTrue(current.canSendComposerPrediction(reopened))
    }

    @Test fun acceptsPredictionOnlyIntoPersistedDraft() = runTest {
        val api = PredictionApi().apply {
            status = "inProgress"
            phase = "running"
        }
        val store = api.store()
        val controller = MobileController({ api }, store, backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        assertTrue("Mounted conversation starts observation", api.requests.isEmpty())
        val observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        try {
            runCurrent()
            assertNull(controller.state.value.composerUi().predictionTarget)
            assertTrue(api.requests.isEmpty())
            api.status = "completed"
            api.phase = "idle"
            advanceTimeBy(5000); runCurrent()
            assertEquals(listOf(PredictionApi.Request("parent", "turn-one", manual = false)), api.requests)
            val prediction = requireNotNull(controller.state.value.composerUi().prediction)
            assertEquals("Run the focused checks.", prediction.text)
            assertFalse(controller.state.value.composerUi().predictionCanSend)
            assertFalse(controller.sendComposerPrediction(prediction))
            assertEquals("", controller.state.value.draft)
            val edited = "Run the checks for both builds."
            assertTrue(controller.acceptComposerPrediction(prediction, edited))
            assertFalse(controller.acceptComposerPrediction(prediction, "Retired edit"))
            advanceTimeBy(5000); runCurrent()
            assertEquals(edited, controller.state.value.draft)
            assertEquals(edited, store.value.drafts["parent"])
            assertEquals(1, api.requests.size)
            assertEquals(0, api.sends)
        } finally {
            observer.cancel()
            controller.background()
        }
    }

    @Test fun choosingPredictionEffortUsesTheDisplayedModelAndPersistsAnOrdinaryDraft() = runTest {
        val api = PredictionApi(directSend = true).apply {
            availableModels = availableModels.map { model ->
                if (model.id == "last-model") model.copy(efforts = listOf("medium", "high")) else model
            }
            result = { ComposerPrediction(it, "Keep the suggested text.", ComposerPredictionSettings("last-model", "high")) }
        }
        val store = api.store()
        val controller = MobileController({ api }, store, backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        val observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        try {
            runCurrent()
            controller.requestComposerPrediction(requireNotNull(controller.state.value.composerUi().predictionTarget)); runCurrent()
            val prediction = requireNotNull(controller.state.value.composerUi().prediction)
            assertEquals("draft-model", controller.state.value.selectedModel)
            assertFalse(controller.chooseComposerPredictionEffort(prediction, "high"))
            assertFalse(controller.chooseComposerPredictionEffort(prediction, "low"))
            assertSame(prediction, controller.state.value.composerUi().prediction)
            assertEquals("", controller.state.value.draft)
            assertTrue(controller.state.value.canSendComposerPrediction(prediction))

            assertTrue(controller.chooseComposerPredictionEffort(prediction, "medium"))
            assertNull(controller.state.value.composerUi().prediction)
            assertEquals(prediction.text, controller.state.value.draft)
            assertEquals("last-model", controller.state.value.selectedModel)
            assertEquals("medium", controller.state.value.selectedEffort)
            assertFalse(controller.chooseComposerPredictionModel(prediction, "draft-model"))
            assertFalse(controller.sendComposerPrediction(prediction))
            advanceTimeBy(5000); runCurrent()
            assertEquals(prediction.text, store.value.drafts["parent"])
            val saved = requireNotNull(store.value.composerSelections["parent"])
            assertEquals("last-model", saved.model)
            assertEquals("medium", saved.effort)
            assertTrue(saved.pendingModelChoice == true)
            assertEquals(0, api.sends)
        } finally {
            observer.cancel()
            controller.background()
        }
    }

    @Test fun choosingPredictionModelUsesItsPriorEffortOrTheCurrentPairWhenUnknown() = runTest {
        for (priorKnown in listOf(true, false)) {
            val api = PredictionApi(directSend = true).apply {
                availableModels = availableModels.map { model ->
                    if (model.id == "draft-model") model.copy(efforts = listOf("low", "medium")) else model
                }
                result = { ComposerPrediction(it, "Keep this request.", ComposerPredictionSettings("last-model", "high").takeIf { priorKnown }) }
            }
            val store = api.store()
            val controller = MobileController({ api }, store, backgroundScope, now = { testScheduler.currentTime })
            runCurrent(); controller.foreground(); runCurrent()
            val observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
            try {
                runCurrent()
                controller.requestComposerPrediction(requireNotNull(controller.state.value.composerUi().predictionTarget)); runCurrent()
                val prediction = requireNotNull(controller.state.value.composerUi().prediction)
                assertEquals(priorKnown, controller.state.value.composerUi().predictionCanSend)
                assertEquals("draft-model", controller.state.value.selectedModel)
                assertEquals("low", controller.state.value.selectedEffort)
                assertTrue(controller.chooseComposerPredictionModel(prediction, "draft-model"))
                advanceTimeBy(5000); runCurrent()
                assertNull(controller.state.value.composerUi().prediction)
                assertEquals(prediction.text, store.value.drafts["parent"])
                val saved = requireNotNull(store.value.composerSelections["parent"])
                assertEquals("draft-model", saved.model)
                assertEquals(if (priorKnown) "medium" else "low", saved.effort)
                assertTrue(saved.pendingModelChoice == true)
                assertEquals(0, api.sends)
            } finally {
                observer.cancel()
                controller.background()
            }
        }
    }

    @Test fun sendingPredictionUsesPriorTurnSettingsWithoutDraftAndRetriesTheOriginalRequest() = runTest {
        val api = PredictionApi(directSend = true).apply {
            result = { ComposerPrediction(it, "Send this follow-up.", ComposerPredictionSettings("last-model", "high")) }
            sendFailure = ApiFailure(503, "Delivery could not be confirmed.")
        }
        val store = api.store()
        val controller = MobileController({ api }, store, backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        val observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        try {
            runCurrent()
            assertEquals("draft-model", controller.state.value.selectedModel)
            assertEquals("low", controller.state.value.selectedEffort)
            val target = requireNotNull(controller.state.value.composerUi().predictionTarget)
            controller.requestComposerPrediction(target); runCurrent()
            val dismissed = requireNotNull(controller.state.value.composerUi().prediction)
            controller.dismissComposerPrediction(target)
            controller.requestComposerPrediction(target); runCurrent()
            val prediction = requireNotNull(controller.state.value.composerUi().prediction)

            val state = controller.state.value
            assertTrue(state.composerUi().predictionCanSend)
            val options = requireNotNull(state.composer)
            val retired = state.copy(composer = options.copy(models = options.models.filter { it.id != "last-model" }))
            assertFalse(retired.canSendComposerPrediction(prediction))
            assertFalse(controller.sendComposerPrediction(dismissed))
            assertTrue(controller.sendComposerPrediction(prediction))
            assertFalse(controller.sendComposerPrediction(prediction))
            assertEquals("", controller.state.value.draft)
            runCurrent()

            val sent = api.sentMessages.single()
            assertEquals("Send this follow-up.", sent.text)
            assertEquals(target.turnId, sent.predictionTurnId)
            assertEquals("last-model", sent.model)
            assertEquals("high", sent.effort)
            assertEquals("prediction", sent.delivery)
            assertTrue(sent.attachmentIds.isEmpty())
            assertTrue(sent.pluginIds.isEmpty())
            assertEquals("", controller.state.value.draft)
            assertFalse(store.value.drafts.containsKey("parent"))
            val pending = requireNotNull(store.value.pendingCommands["parent"])
            assertEquals(sent, pending.message)
            assertNull(controller.state.value.composerUi().prediction)

            api.sendFailure = null
            assertTrue(controller.retryCommand("parent", controller.state.value.pendingCommand))
            runCurrent()
            assertEquals(listOf(sent, sent), api.sentMessages)
            assertFalse(store.value.pendingCommands.containsKey("parent"))
            assertFalse(store.value.drafts.containsKey("parent"))
            assertEquals("draft-model", controller.state.value.selectedModel)
            assertEquals("low", controller.state.value.selectedEffort)
        } finally {
            observer.cancel()
            controller.background()
        }
    }

    @Test fun predictionRetryRetainsUncertaintyWhenBridgeCannotReadItsWireFormat() = runTest {
        val api = PredictionApi(directSend = true).apply {
            result = { ComposerPrediction(it, "Send this follow-up.", ComposerPredictionSettings("last-model", "high")) }
            sendFailure = ApiFailure(503, "Delivery could not be confirmed.")
        }
        val store = api.store()
        val controller = MobileController({ api }, store, backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        val observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        try {
            runCurrent()
            controller.requestComposerPrediction(requireNotNull(controller.state.value.composerUi().predictionTarget))
            runCurrent()
            assertTrue(controller.sendComposerPrediction(requireNotNull(controller.state.value.composerUi().prediction)))
            runCurrent()
            val original = requireNotNull(store.value.pendingCommands["parent"])

            api.sendFailure = ApiFailure(400, "Invalid request.", code = "invalid_request")
            assertTrue(controller.retryCommand("parent", controller.state.value.pendingCommand))
            runCurrent()

            assertEquals(listOf(original.message, original.message), api.sentMessages)
            assertEquals(original.copy(uncertain = true), store.value.pendingCommands["parent"])
            assertTrue(controller.state.value.commandUncertain)
            assertEquals("", controller.state.value.draft)
        } finally {
            observer.cancel()
            controller.background()
        }
    }

    @Test fun completedChatOpensQuietlyAndManualRequestCanReopenDismissedOffer() = runTest {
        val api = PredictionApi().apply {
            phase = "unknown"
            gate = CompletableDeferred()
        }
        val controller = MobileController({ api }, api.store(), backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        val observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        try {
            runCurrent()
            val target = requireNotNull(controller.state.value.composerUi().predictionTarget)
            assertTrue(api.requests.isEmpty())
            controller.requestComposerPrediction(target)
            controller.requestComposerPrediction(target)
            assertTrue(controller.state.value.composerUi().predictionBusy)
            runCurrent()
            val explicit = PredictionApi.Request("parent", "turn-one", manual = true)
            assertEquals(listOf(explicit), api.requests)
            api.gate?.complete(Unit); runCurrent()
            val dismissed = requireNotNull(controller.state.value.composerUi().prediction)
            controller.dismissComposerPrediction(target)
            assertNull(controller.state.value.composerUi().prediction)
            assertEquals("", controller.state.value.draft)

            controller.requestComposerPrediction(target)
            runCurrent()
            assertEquals(listOf(explicit, explicit), api.requests)
            val reopened = requireNotNull(controller.state.value.composerUi().prediction)
            assertEquals(dismissed.text, reopened.text)
            controller.dismissComposerPrediction(dismissed)
            assertSame(reopened, controller.state.value.composerUi().prediction)
            assertFalse(controller.acceptComposerPrediction(dismissed, dismissed.text))
            assertTrue(controller.acceptComposerPrediction(reopened, ""))
            assertNull(controller.state.value.composerUi().prediction)
            assertEquals("", controller.state.value.draft)
            assertEquals(0, api.sends)
        } finally {
            observer.cancel()
            controller.background()
        }
    }

    @Test fun latePredictionCannotReplaceDraftOrReturnAfterLeaving() = runTest {
        val api = PredictionApi().apply { gate = CompletableDeferred() }
        val store = api.store()
        val controller = MobileController({ api }, store, backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        var observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        try {
            runCurrent()
            assertTrue(api.requests.isEmpty())
            val original = requireNotNull(controller.state.value.composerUi().predictionTarget)
            controller.requestComposerPrediction(original)
            runCurrent()
            assertEquals(listOf(PredictionApi.Request("parent", "turn-one", manual = true)), api.requests)
            controller.draft("My draft")
            api.gate?.complete(Unit)
            runCurrent()
            assertEquals("My draft", controller.state.value.draft)
            assertNull(controller.state.value.composerUi().prediction)
            assertFalse(controller.state.value.composerUi().predictionBusy)
            controller.draft("")
            runCurrent()
            assertEquals(1, api.requests.size)

            api.turnId = "turn-two"
            api.gate = CompletableDeferred()
            advanceTimeBy(5000); runCurrent()
            assertEquals(PredictionApi.Request("parent", "turn-two", manual = false), api.requests.last())
            observer.cancel(); runCurrent()
            api.gate?.complete(Unit); runCurrent()
            observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
            runCurrent()
            assertNull(controller.state.value.composerUi().prediction)
            assertEquals(2, api.requests.size)
            assertEquals("", controller.state.value.draft)

            val reopened = requireNotNull(controller.state.value.composerUi().predictionTarget)
            assertEquals("turn-two", reopened.turnId)
            controller.requestComposerPrediction(original)
            controller.requestComposerPrediction(reopened)
            controller.dismissComposerPrediction(original)
            runCurrent()
            assertEquals(PredictionApi.Request("parent", "turn-two", manual = true), api.requests.last())
            assertNotNull(controller.state.value.composerUi().prediction)
            assertEquals(3, api.requests.size)
            assertEquals(0, api.sends)
        } finally {
            observer.cancel()
            controller.background()
        }
    }

    @Test fun completionPushRequestsOnlyTheExactLatestTurnAndKeepsTheDraft() = runTest {
        val api = PredictionApi().apply {
            turnId = "turn-two"
            phase = "unknown"
            gate = CompletableDeferred()
        }
        val controller = MobileController({ api }, api.store(), backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        val profile = requireNotNull(controller.state.value.pushUiBinding())
        val observer = backgroundScope.launch { controller.observeComposerPredictions(controller.state.value.historyThreadOwner()) }
        fun tap(eventId: String, epoch: String = api.session.accountEpoch) {
            assertTrue(controller.openPushTarget(profile.serverId, profile.deviceId, "parent", profile.profileId,
                PushPredictionTap(eventId, epoch, null)))
        }

        try {
            val completion = "45e5735e30e88a42704cb3aa0dda3bb9cf64361add2666f373764ec307c21b4a"
            controller.draft("Keep this draft.")
            tap(completion)
            runCurrent()
            assertEquals("Keep this draft.", controller.state.value.draft)
            assertTrue(api.requests.isEmpty())
            controller.draft("")
            runCurrent()
            assertTrue(api.requests.isEmpty())

            tap(sha256("completed:parent:turn-one".encodeToByteArray()))
            runCurrent()
            tap(completion, epoch = "previous-account")
            runCurrent()
            assertTrue(api.requests.isEmpty())
            tap(completion)
            runCurrent()
            val request = PredictionApi.Request("parent", "turn-two", manual = true)
            assertEquals(listOf(request), api.requests)
            assertFalse(controller.state.value.composerUi().predictionBusy)
            assertNull(controller.state.value.composerUi().prediction)
            api.gate?.complete(Unit); runCurrent()
            assertNotNull(controller.state.value.composerUi().prediction)
            assertEquals("", controller.state.value.draft)

            controller.dismissComposerPrediction(requireNotNull(controller.state.value.composerUi().predictionTarget))
            tap(completion)
            runCurrent()
            assertEquals(listOf(request), api.requests)
            assertNull(controller.state.value.composerUi().prediction)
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
            assertTrue(api.requests.isEmpty())
            api.turnId = "turn-two"
            advanceTimeBy(5000); runCurrent()
            assertEquals(listOf(PredictionApi.Request("parent", "turn-two", manual = false)), api.requests)
            assertNull(controller.state.value.composerUi().prediction)
            assertFalse(controller.state.value.composerUi().predictionUnavailable)

            api.result = { ComposerPrediction("turn-one", "Old prediction") }
            val target = requireNotNull(controller.state.value.composerUi().predictionTarget)
            controller.requestComposerPrediction(target); runCurrent()
            assertEquals(PredictionApi.Request("parent", "turn-two", manual = true), api.requests.last())
            assertNull(controller.state.value.composerUi().prediction)
            assertTrue(controller.state.value.composerUi().predictionUnavailable)
            assertTrue(conversationReadFailures(controller.state.value).isEmpty())
            controller.dismissComposerPrediction(target)
            assertFalse(controller.state.value.composerUi().predictionUnavailable)
            assertEquals("", controller.state.value.draft)
        } finally {
            observer.cancel()
            controller.background()
        }
    }
}
