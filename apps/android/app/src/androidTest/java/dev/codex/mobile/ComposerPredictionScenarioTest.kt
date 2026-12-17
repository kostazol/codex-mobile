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

    private class Fixture(private val alreadyCompleted: Boolean) {
        val reference = ComposerReferenceApi()
        val capabilities = reference.session.capabilities.copy(composerPredictions = true)
        val session = reference.session.copy(capabilities = capabilities)
        val suggestion = "Check that the combined workbook has the same column order as the earlier files. " +
            "Compare the contractor counts for each region, verify the existing hyperlinks, and review the contact and registration fields. " +
            "Summarize any rows that need a manual check and report the exact location of the verified workbook."
        val requests = mutableListOf<Triple<String, String, Boolean>>()
        var completed = alreadyCompleted
        var manuallyUnavailable = false
        var manualGate: CompletableDeferred<Unit>? = null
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
                return Reply(HistoryPage(1, id, listOf(Turn("source-turn", status,
                    messages = if (completed) listOf(Message("result", "assistant", "Synthetic result")) else emptyList())),
                    revision = status, observedAt = 1))
            }
            override suspend fun composerPrediction(token: String, id: String, turnId: String, manual: Boolean): ComposerPrediction {
                requests += Triple(id, turnId, manual)
                if (manual) manualGate?.await()
                return ComposerPrediction(turnId, suggestion.takeUnless { manual && manuallyUnavailable })
            }
        }
        val store = FixtureStore(session)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, store, scope)
    }

    private fun withConversation(alreadyCompleted: Boolean = false, checks: Fixture.() -> Unit) {
        val fixture = Fixture(alreadyCompleted)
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

        compose.onNodeWithTag("composer-prediction").assertIsDisplayed().assertHasClickAction().assertIsEnabled()
            .performTouchInput { click() }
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
        compose.onNodeWithTag("composer-prediction").performTouchInput { click() }
        assertEquals(suggestion, draftText())
        compose.runOnIdle {
            assertEquals(listOf(Triple("reference-chat", "source-turn", false), Triple("reference-chat", "source-turn", true)), requests)
            assertTrue(reference.sent.isEmpty())
        }
    }

    @Test fun openingCompletedChatOffersManualPredictionOnly() = withConversation(alreadyCompleted = true) {
        compose.onNodeWithTag("composer-prediction").assertDoesNotExist()
        compose.runOnIdle { assertTrue(requests.isEmpty()); manuallyUnavailable = true }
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
