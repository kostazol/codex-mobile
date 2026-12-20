package dev.codex.mobile

import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.text.TextLayoutResult
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ComposerPredictionScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private class FixtureStore(session: Session) : PrivateStore {
        @Volatile var value = SavedState(serverUrl = "https://reference.invalid", session = session, selectedId = "reference-chat")
        override suspend fun load() = value
        override suspend fun save(value: SavedState) { this.value = value }
    }

    private class Fixture(private val alreadyCompleted: Boolean, private val longReply: Boolean) {
        val reference = ComposerReferenceApi()
        val capabilities = reference.session.capabilities.copy(composerPredictions = true)
        val session = reference.session.copy(capabilities = capabilities)
        val suggestion = "Check that the combined workbook has the same column order as the earlier files. " +
            "Compare the contractor counts for each region, verify the existing hyperlinks, and review the contact and registration fields. " +
            "Summarize any rows that need a manual check and report the exact location of the verified workbook."
        val requests = mutableListOf<Triple<String, String, Boolean>>()
        var completed = alreadyCompleted
        var manuallyUnavailable = false
        var predictionSettings: ComposerPredictionSettings? = ComposerPredictionSettings("reference-model-40", "high")
        var manualGate: CompletableDeferred<Unit>? = null
        var automaticGate: CompletableDeferred<Unit>? = null
        val api = object : MobileApi by reference {
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                val phase = when {
                    alreadyCompleted -> "unknown"
                    completed -> "idle"
                    else -> "running"
                }
                return Reply(ActivityPage(1, id, "source-turn", phase, emptyList(), revision = phase, observedAt = 1))
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                val status = if (completed) "completed" else "inProgress"
                val result = if (longReply) (1..45).joinToString("\n\n") { "Result paragraph $it with details to review." }
                    else "Synthetic result"
                return Reply(HistoryPage(1, id, listOf(Turn("source-turn", status,
                    messages = if (completed) listOf(Message("result", "assistant", result)) else emptyList())),
                    revision = status, observedAt = 1))
            }
            override suspend fun composerPrediction(token: String, id: String, turnId: String, manual: Boolean): ComposerPrediction {
                requests += Triple(id, turnId, manual)
                (if (manual) manualGate else automaticGate)?.await()
                return ComposerPrediction(turnId, suggestion.takeUnless { manual && manuallyUnavailable }, predictionSettings)
            }
        }
        val store = FixtureStore(session)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, store, scope)
    }

    private fun withConversation(alreadyCompleted: Boolean = false, longReply: Boolean = false, checks: Fixture.() -> Unit) {
        val fixture = Fixture(alreadyCompleted, longReply)
        try {
            compose.waitUntil(5000) { fixture.controller.state.value.ready }
            compose.setFixtureContent {
                val state by fixture.controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(state, fixture.controller) }
            }
            compose.waitUntil(5000) { fixture.controller.state.value.activityCurrent && fixture.controller.state.value.history != null }
            compose.runOnIdle { assertTrue(fixture.requests.isEmpty()) }
            compose.openRetainedChat()
            compose.onNodeWithTag("draft-input").assertIsDisplayed()
            fixture.checks()
        } finally {
            compose.runOnIdle { fixture.controller.background(); fixture.scope.cancel() }
        }
    }

    private fun Fixture.finishTurn() {
        compose.runOnIdle { completed = true; controller.retry() }
    }

    private fun waitForTag(tag: String) {
        compose.waitUntil(10000) {
            compose.onAllNodesWithTag(tag, useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty()
        }
    }

    private fun draftText() = compose.onNodeWithTag("draft-input").fetchSemanticsNode().config[SemanticsProperties.EditableText].text

    private fun openManualPrediction() {
        compose.onNodeWithTag("composer-add").assertIsEnabled().performClick()
        compose.onNodeWithTag("composer-prediction-request").assertIsDisplayed().assertIsEnabled().performClick()
    }

    @Test fun suggestionScrollsWithTheReplyAndRemainsAvailableAtTheEnd() = withConversation(longReply = true) {
        finishTurn()
        waitForTag("composer-prediction")
        val history = compose.onNodeWithTag("history-list")
        val card = compose.onNodeWithTag("composer-prediction")
        card.assertIsDisplayed().assert(hasAnyAncestor(hasTestTag("history-list")))

        history.performTouchInput {
            swipeDown(startY = height * 0.25f, endY = height * 0.85f, durationMillis = 450)
        }
        card.assertIsNotDisplayed()
        compose.onNodeWithTag("draft-input").assertIsDisplayed()
        history.performTouchInput {
            swipeUp(startY = height * 0.87f, endY = height * 0.13f, durationMillis = 240)
        }
        card.assertIsDisplayed()
        compose.onNodeWithTag("composer-prediction-text", useUnmergedTree = true).assertTextEquals(suggestion)
        compose.runOnIdle {
            assertEquals(listOf(Triple("reference-chat", "source-turn", false)), requests)
            assertTrue(reference.sent.isEmpty())
        }

        compose.onNodeWithTag("composer-prediction-dismiss").assertIsDisplayed().performTouchInput { click() }
        card.assertDoesNotExist()
        assertEquals("", draftText())
    }

    @Test fun suggestionArrivalPreservesTheCurrentReadingPosition() = withConversation(longReply = true) {
        val gate = CompletableDeferred<Unit>()
        compose.runOnIdle { automaticGate = gate }
        finishTurn()
        compose.waitUntil(5000) { controller.state.value.history?.turns?.lastOrNull()?.status == "completed" }
        compose.onNodeWithTag("history-list").performTouchInput {
            swipeDown(startY = height * 0.25f, endY = height * 0.85f, durationMillis = 450)
        }
        compose.onNodeWithTag("scroll-to-latest").assertIsDisplayed()
        val readingPosition = controller.state.value.historyPosition
        assertFalse(readingPosition.followLatest)
        assertNotNull(readingPosition.anchorKey)

        gate.complete(Unit)
        compose.waitUntil(5000) { controller.state.value.composerUi().prediction != null }
        compose.onNodeWithTag("composer-prediction").assertIsNotDisplayed()
        assertEquals(readingPosition, controller.state.value.historyPosition)

        compose.onNodeWithTag("scroll-to-latest").performClick()
        compose.onNodeWithTag("composer-prediction-text", useUnmergedTree = true).assertIsDisplayed().assertTextEquals(suggestion)
        compose.runOnIdle { assertEquals(listOf(Triple("reference-chat", "source-turn", false)), requests) }
    }

    @Test fun sendsSuggestionFromTheCardWithThePreviousTurnSettings() = withConversation {
        finishTurn()
        waitForTag("composer-prediction")
        compose.waitUntil(5000) { controller.state.value.composerUi().predictionCanSend }
        assertEquals("", draftText())

        val directSend = compose.onNodeWithTag("composer-prediction-send").assertIsDisplayed().assertIsEnabled()
        val composerSend = compose.onNodeWithTag("send-message").assertIsDisplayed()
        val directBounds = directSend.fetchSemanticsNode().boundsInRoot
        val composerBounds = composerSend.fetchSemanticsNode().boundsInRoot
        assertEquals(composerBounds.width, directBounds.width, 1f)
        assertEquals(composerBounds.height, directBounds.height, 1f)
        directSend.performTouchInput { click() }
        compose.waitUntil(5000) { reference.sent.size == 1 }
        compose.onNodeWithTag("composer-prediction").assertDoesNotExist()
        compose.onNodeWithTag("draft-input").assertIsNotFocused()
        assertEquals("", draftText())
        compose.runOnIdle {
            val sent = reference.sent.single()
            assertEquals(suggestion, sent.text)
            assertEquals("reference-model-40", sent.model)
            assertEquals("high", sent.effort)
            assertEquals("prediction", sent.delivery)
            assertEquals("source-turn", sent.predictionTurnId)
            assertNull(store.value.drafts["reference-chat"])
        }
    }

    @Test fun unverifiedPreviousSettingsStillAllowEditingTheSuggestion() = withConversation {
        compose.runOnIdle { predictionSettings = null }
        finishTurn()
        waitForTag("composer-prediction")
        compose.onNodeWithTag("composer-prediction-send").assertIsDisplayed().assertIsNotEnabled()
        compose.onNodeWithTag("composer-prediction-send-reason").assertTextEquals(
            compose.activity.getString(R.string.ui_composer_prediction_prior_settings_unavailable)
        )
        compose.onNodeWithTag("composer-prediction-edit").assertIsDisplayed().assertIsEnabled().performTouchInput { click() }
        compose.onNodeWithTag("draft-input").assertIsFocused().assertTextEquals(suggestion)
            .performTextReplacement("Review the edited suggestion.")
        compose.waitUntil(5000) { store.value.drafts["reference-chat"] == "Review the edited suggestion." }
        compose.runOnIdle { assertTrue(reference.sent.isEmpty()) }
    }

    @Test fun tappingPredictionInsertsEditableDraftWithoutSending() = withConversation {
        finishTurn()
        waitForTag("composer-prediction")
        val text = compose.onNodeWithTag("composer-prediction-text", useUnmergedTree = true)
        text.assertIsDisplayed().assertTextEquals(suggestion)
        val layout = mutableListOf<TextLayoutResult>()
        text.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layout) }
        val measured = layout.single()
        assertTrue("Long suggestions must wrap past the original two lines", measured.lineCount > 2)
        assertFalse("The actual text layout must retain every line", measured.hasVisualOverflow)
        assertEquals("", draftText())

        text.assertHasClickAction().assertIsEnabled().performTouchInput { click() }
        compose.onNodeWithTag("draft-input").assertIsFocused().assertTextEquals(suggestion)
            .performTextReplacement("Review my edited request.")
        compose.onNodeWithTag("composer-prediction").assertDoesNotExist()
        compose.waitUntil(5000) { store.value.drafts["reference-chat"] == "Review my edited request." }
        compose.runOnIdle {
            assertEquals(listOf(Triple("reference-chat", "source-turn", false)), requests)
            assertTrue(reference.sent.isEmpty())
        }
    }

    @Test fun focusingEditorDismissesPredictionAndPlusCanRequestAgainWithoutSending() = withConversation {
        finishTurn()
        waitForTag("composer-prediction")

        compose.onNodeWithTag("draft-input").assertIsEnabled().performTouchInput { click() }
        compose.onNodeWithTag("draft-input").assertIsFocused()
        compose.onNodeWithTag("composer-prediction").assertDoesNotExist()
        assertEquals("", draftText())
        compose.onNodeWithTag("draft-input").performTextReplacement("Write my own request")
        assertEquals("Write my own request", draftText())
        compose.onNodeWithTag("draft-input").performTextReplacement("")

        val gate = CompletableDeferred<Unit>()
        compose.runOnIdle { manualGate = gate }
        openManualPrediction()
        waitForTag("composer-prediction-generating")
        assertEquals("", draftText())
        compose.onNodeWithTag("composer-add").assertIsEnabled().performClick()
        compose.onNodeWithTag("composer-prediction-request").assertIsNotEnabled()
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.ui_close_options)).performClick()
        gate.complete(Unit)

        waitForTag("composer-prediction")
        compose.onNodeWithTag("composer-prediction-text").performTouchInput { click() }
        assertEquals(suggestion, draftText())
        compose.runOnIdle {
            assertEquals(listOf(Triple("reference-chat", "source-turn", false), Triple("reference-chat", "source-turn", true)), requests)
            assertTrue(reference.sent.isEmpty())
        }
    }

    @Test fun openingCompletedChatOffersManualPredictionOnly() = withConversation(alreadyCompleted = true, longReply = true) {
        compose.onNodeWithTag("composer-prediction").assertDoesNotExist()
        compose.runOnIdle { assertTrue(requests.isEmpty()); manuallyUnavailable = true }
        compose.onNodeWithTag("history-list").performTouchInput {
            swipeDown(startY = height * 0.25f, endY = height * 0.85f, durationMillis = 450)
        }
        compose.onNodeWithTag("scroll-to-latest").assertIsDisplayed()
        openManualPrediction()
        waitForTag("composer-prediction-unavailable")
        assertEquals("", draftText())
        compose.onNodeWithTag("composer-prediction").assertDoesNotExist()

        compose.runOnIdle { manuallyUnavailable = false }
        openManualPrediction()
        waitForTag("composer-prediction")
        compose.onNodeWithTag("composer-prediction-text", useUnmergedTree = true).assertTextEquals(suggestion)
        assertEquals("", draftText())
        compose.runOnIdle {
            assertEquals(List(2) { Triple("reference-chat", "source-turn", true) }, requests)
            assertTrue(reference.sent.isEmpty())
        }
    }
}
