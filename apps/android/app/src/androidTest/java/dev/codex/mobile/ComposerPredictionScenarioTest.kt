package dev.codex.mobile

import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.TextRange
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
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

    private fun editor() = compose.onNodeWithTag("draft-input")

    private fun draftText() = editor().fetchSemanticsNode().config[SemanticsProperties.EditableText].text

    private fun composerShell() = compose.onNodeWithTag("composer-shell", useUnmergedTree = true)

    private fun compactPreview() = compose.onNodeWithTag("composer-prediction-preview")

    private fun captureSuggestion(filename: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle()
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), filename)))
    }

    private fun openManualPrediction() {
        compose.onNodeWithTag("composer-add").assertIsEnabled().performClick()
        compose.onNodeWithTag("composer-prediction-request").assertIsDisplayed().assertIsEnabled().performClick()
    }

    @Test fun suggestionScrollsWithTheReplyAndRemainsAvailableAtTheEnd() = withConversation(longReply = true) {
        val compactHeight = composerShell().fetchSemanticsNode().boundsInRoot.height
        finishTurn()
        waitForTag("composer-prediction")
        val history = compose.onNodeWithTag("history-list")
        val suggestionHeader = compose.onNodeWithTag("composer-prediction", useUnmergedTree = true)
        suggestionHeader.assertIsDisplayed().assert(hasAnyAncestor(hasTestTag("composer-shell")))
        editor().assertIsDisplayed().assertTextEquals(suggestion)
        assertTrue(composerShell().fetchSemanticsNode().boundsInRoot.height > compactHeight)

        history.performTouchInput {
            swipeDown(startY = height * 0.25f, endY = height * 0.85f, durationMillis = 450)
        }
        suggestionHeader.assertIsNotDisplayed()
        compactPreview().assertIsDisplayed().assertHasClickAction().assertTextEquals(suggestion)
            .assert(hasAnyAncestor(hasTestTag("composer-shell")))
        val previewTag = hasTestTag("composer-prediction-preview")
        val previewText = (previewTag or hasAnyAncestor(previewTag)) and hasText(suggestion)
        val layout = mutableListOf<TextLayoutResult>()
        compose.onNode(previewText and SemanticsMatcher.keyIsDefined(SemanticsActions.GetTextLayoutResult), useUnmergedTree = true)
            .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layout) }
        assertEquals("The compact composer shows one line of the suggestion", 1, layout.single().lineCount)
        assertEquals("The preview keeps the compact composer height", compactHeight,
            composerShell().fetchSemanticsNode().boundsInRoot.height, 1f)
        compose.onAllNodesWithTag("composer-shell", useUnmergedTree = true).assertCountEquals(1)
        compose.onAllNodesWithTag("send-message", useUnmergedTree = true).assertCountEquals(1)
        compose.onNodeWithTag("send-message").assertIsDisplayed().assertIsNotEnabled()
        captureSuggestion("composer-suggestion-compact.png")

        history.performTouchInput {
            swipeUp(startY = height * 0.87f, endY = height * 0.13f, durationMillis = 240)
        }
        suggestionHeader.assertIsDisplayed()
        compactPreview().assertDoesNotExist()
        editor().assertIsDisplayed().assertIsNotFocused().assertTextEquals(suggestion)
        compose.runOnIdle {
            assertEquals(listOf(Triple("reference-chat", "source-turn", false)), requests)
            assertNull(store.value.drafts["reference-chat"])
            assertTrue(reference.sent.isEmpty())
        }

        compose.onNodeWithTag("composer-prediction-dismiss").assertIsDisplayed().performTouchInput { click() }
        suggestionHeader.assertDoesNotExist()
        assertEquals("", draftText())
        compose.onNodeWithTag("send-message").assertIsNotEnabled()
    }

    @Test fun suggestionArrivalPreservesTheCurrentReadingPosition() = withConversation(longReply = true) {
        val generating = compose.onNodeWithTag("composer-prediction-generating", useUnmergedTree = true)
        generating.assertDoesNotExist()
        val activityProgress = compose.onNodeWithTag("activity-progress", useUnmergedTree = true)
        val activityBounds = activityProgress.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val compactHeight = composerShell().fetchSemanticsNode().boundsInRoot.height
        val gate = CompletableDeferred<Unit>()
        compose.runOnIdle { automaticGate = gate }
        finishTurn()
        compose.waitUntil(5000) { requests == listOf(Triple("reference-chat", "source-turn", false)) }
        // A manual request reveals progress for the existing automatic request.
        openManualPrediction()
        waitForTag("composer-prediction-generating")
        generating.assertIsDisplayed().assert(hasAnyAncestor(hasTestTag("conversation-support")))
        activityProgress.assertDoesNotExist()
        val shellBounds = composerShell().fetchSemanticsNode().boundsInRoot
        val statusBounds = generating.fetchSemanticsNode().boundsInRoot
        assertEquals("Generating a suggestion keeps the compact composer height", compactHeight, shellBounds.height, 1f)
        assertTrue("The suggestion loader is above the composer", statusBounds.bottom <= shellBounds.top + 1f)
        assertEquals("Activity and suggestion status start at the same horizontal position", activityBounds.left, statusBounds.left, 1f)
        assertEquals("Activity and suggestion status end at the same horizontal position", activityBounds.right, statusBounds.right, 1f)
        compactPreview().assertDoesNotExist()
        compose.onNodeWithTag("composer-prediction", useUnmergedTree = true).assertDoesNotExist()
        assertEquals("", draftText())
        captureSuggestion("composer-suggestion-loading.png")

        compose.onNodeWithTag("history-list").performTouchInput {
            val start = height * 0.35f
            swipeDown(startY = start, endY = start + 100f, durationMillis = 1000)
        }
        compose.waitUntil(5000) { !controller.state.value.historyPosition.followLatest }
        compose.onNodeWithTag("scroll-to-latest").assertDoesNotExist()
        val readingPosition = controller.state.value.historyPosition
        assertEquals(0, readingPosition.index)
        assertTrue("The reader has moved slightly away from the latest message", readingPosition.offset > 0)
        assertNotNull(readingPosition.anchorKey)

        gate.complete(Unit)
        compose.waitUntil(5000) { controller.state.value.composerUi().prediction != null }
        generating.assertDoesNotExist()
        compose.onNodeWithTag("composer-prediction", useUnmergedTree = true).assertIsNotDisplayed()
        val preview = compactPreview().assertIsDisplayed().assertHasClickAction().assertTextEquals(suggestion)
        compose.onNodeWithTag("send-message").assertIsNotEnabled()
        assertEquals(readingPosition, controller.state.value.historyPosition)

        preview.performTouchInput { click() }
        waitForTag("composer-prediction")
        compactPreview().assertDoesNotExist()
        compose.onNodeWithTag("scroll-to-latest").assertDoesNotExist()
        editor().assertIsDisplayed().assertIsNotFocused().assertTextEquals(suggestion)
        compose.waitUntil(5000) { controller.state.value.composerUi().predictionCanSend }
        compose.onNodeWithTag("send-message").assertIsEnabled()
        compose.runOnIdle {
            val insets = ViewCompat.getRootWindowInsets(compose.activity.window.decorView)
            assertFalse(insets?.isVisible(WindowInsetsCompat.Type.ime()) == true)
            assertEquals(listOf(Triple("reference-chat", "source-turn", false)), requests)
            assertNull(store.value.drafts["reference-chat"])
            assertTrue(reference.sent.isEmpty())
        }
    }

    @Test fun sendsSuggestionFromTheCardWithThePreviousTurnSettings() = withConversation {
        finishTurn()
        waitForTag("composer-prediction")
        compose.waitUntil(5000) { controller.state.value.composerUi().predictionCanSend }
        val shellTag = hasTestTag("composer-shell")
        listOf("composer-shell", "draft-input", "send-message").forEach { tag ->
            compose.onAllNodesWithTag(tag, useUnmergedTree = true).assertCountEquals(1)
        }
        compose.onNodeWithTag("composer-prediction-edit", useUnmergedTree = true).assertDoesNotExist()
        compose.onNodeWithTag("composer-prediction-text", useUnmergedTree = true).assertDoesNotExist()
        compose.onNodeWithTag("composer-prediction-send", useUnmergedTree = true).assertDoesNotExist()

        val field = compose.onNodeWithTag("draft-input", useUnmergedTree = true)
            .assertIsDisplayed().assert(hasAnyAncestor(shellTag)).assertTextEquals(suggestion)
        val dismiss = compose.onNodeWithTag("composer-prediction-dismiss", useUnmergedTree = true)
            .assertIsDisplayed().assert(hasAnyAncestor(shellTag))
        val send = compose.onNodeWithTag("send-message", useUnmergedTree = true)
            .assertIsDisplayed().assertIsEnabled().assert(hasAnyAncestor(shellTag))
        val shell = compose.onNodeWithTag("composer-shell", useUnmergedTree = true).fetchSemanticsNode().boundsInRoot
        val fieldNode = field.fetchSemanticsNode()
        assertEquals(TextRange.Zero, fieldNode.config[SemanticsProperties.TextSelectionRange])
        val fieldBounds = fieldNode.boundsInRoot
        val dismissBounds = dismiss.fetchSemanticsNode().boundsInRoot
        val sendBounds = send.fetchSemanticsNode().boundsInRoot
        assertTrue("Dismiss belongs at the top right of the composer",
            dismissBounds.center.x > shell.center.x && dismissBounds.center.y < fieldBounds.center.y)
        assertTrue("Send belongs in the lower right action row",
            sendBounds.center.x > shell.center.x && sendBounds.center.y > fieldBounds.center.y)

        val settingsTag = hasTestTag("composer-prediction-settings")
        val settings = settingsTag or hasAnyAncestor(settingsTag)
        val high = compose.activity.getString(R.string.composer_effort_high)
        compose.onNode(settings and hasText("Reference model 40", substring = true), useUnmergedTree = true).assertIsDisplayed()
        compose.onNode(settings and hasText(high, substring = true), useUnmergedTree = true).assertIsDisplayed()
        compose.runOnIdle { assertNull(store.value.drafts["reference-chat"]) }
        captureSuggestion("composer-suggestion-single.png")
        send.performTouchInput { click() }
        compose.waitUntil(5000) { reference.sent.size == 1 }
        compose.onNodeWithTag("composer-prediction", useUnmergedTree = true).assertDoesNotExist()
        editor().assertIsNotFocused()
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
        compose.onNodeWithTag("send-message").assertIsDisplayed().assertIsNotEnabled()
        compose.onNodeWithTag("composer-prediction-send-reason", useUnmergedTree = true).assertIsDisplayed().assertTextEquals(
            compose.activity.getString(R.string.ui_composer_prediction_prior_settings_unavailable)
        )
        editor().assertIsDisplayed().assertIsEnabled().assertTextEquals(suggestion).performTouchInput { click() }
        editor().assertIsFocused().assertTextEquals(suggestion)
        compose.waitUntil(5000) { store.value.drafts["reference-chat"] == suggestion }
        compose.onNodeWithTag("send-message").assertIsEnabled()
        compose.onNodeWithTag("composer-prediction-send-reason", useUnmergedTree = true).assertDoesNotExist()
        editor().performTextReplacement("Review the edited suggestion.")
        compose.waitUntil(5000) { store.value.drafts["reference-chat"] == "Review the edited suggestion." }
        compose.runOnIdle { assertTrue(reference.sent.isEmpty()) }
    }

    @Test fun manualSuggestionSupportsChangingModelAndEffortWithTheKeyboardOpen() = withConversation(alreadyCompleted = true) {
        openManualPrediction()
        waitForTag("composer-prediction")
        compose.waitUntil(5000) { controller.state.value.composerUi().predictionCanSend }
        val offer = requireNotNull(controller.state.value.composerUi().prediction)
        val field = editor().assertIsEnabled().assertTextEquals(suggestion)
        field.performTouchInput { click() }
        compose.waitUntil(5000) { compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true }
        field.assertIsFocused()
        val picker = hasAnyAncestor(hasTestTag("model-picker"))
        val high = compose.activity.getString(R.string.composer_effort_high)
        compose.onNode(picker and hasText(high), useUnmergedTree = true).assertIsDisplayed().performTouchInput { click() }
        compose.onNodeWithTag("effort-high").assertIsEnabled().assertIsDisplayed()
        compose.onNodeWithTag("model-menu").assertIsEnabled().assertIsDisplayed()
        assertTrue("The suggestion settings menu retains the open keyboard",
            compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true)
        compose.onNodeWithTag("effort-high").performClick()
        compose.runOnIdle {
            assertSame(offer, controller.state.value.composerUi().prediction)
            assertTrue(store.value.drafts["reference-chat"].orEmpty().isEmpty())
        }

        compose.onNode(picker and hasText("Reference model 40"), useUnmergedTree = true).assertIsDisplayed().performTouchInput { click() }
        compose.onNodeWithTag("model-menu").assertIsEnabled().performClick()
        compose.onNodeWithTag("model-reference-model-2").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(5000) {
            store.value.drafts["reference-chat"] == suggestion &&
                store.value.composerSelections["reference-chat"]?.let { it.model == "reference-model-2" && it.effort == "medium" && it.pendingModelChoice == true } == true
        }
        compose.runOnIdle { assertNull(controller.state.value.composerUi().prediction) }
        field.assertIsFocused().assertTextEquals(suggestion)
        compose.onNodeWithTag("model-picker").assertTextContains("Reference model 2")
        val medium = compose.activity.getString(R.string.composer_effort_medium)
        compose.onNode(picker and hasText(medium), useUnmergedTree = true).assertIsDisplayed().performTouchInput { click() }
        compose.onNodeWithTag("effort-xhigh").assertIsEnabled().assertIsDisplayed().performClick()
        compose.waitUntil(5000) { store.value.composerSelections["reference-chat"]?.effort == "xhigh" }
        field.assertIsFocused().assertTextEquals(suggestion)
        assertTrue("The accepted draft retains the open keyboard",
            compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true)
        compose.runOnIdle { assertTrue(reference.sent.isEmpty()) }

        compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
        compose.waitUntil(5000) { reference.sent.size == 1 }
        compose.runOnIdle {
            val sent = reference.sent.single()
            assertEquals(suggestion, sent.text)
            assertEquals("reference-model-2", sent.model)
            assertEquals("xhigh", sent.effort)
            assertEquals("queue", sent.delivery)
            assertNull(sent.predictionTurnId)
        }
    }

    @Test fun unknownPreviousPairCanUseTheCurrentCatalogWithoutEditingTheSuggestion() = withConversation {
        compose.runOnIdle { predictionSettings = null }
        finishTurn()
        waitForTag("composer-prediction")
        compose.waitUntil(5000) { controller.state.value.composer?.models?.isNotEmpty() == true && controller.state.value.selectedModel != null }
        compose.onNodeWithTag("send-message").assertIsNotEnabled()
        compose.onNodeWithTag("model-picker").assertIsDisplayed().assertTextContains("Reference model 1").performClick()
        compose.onNodeWithTag("effort-xhigh").assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(5000) { store.value.drafts["reference-chat"] == suggestion &&
            store.value.composerSelections["reference-chat"]?.let { it.model == "reference-model-1" && it.effort == "xhigh" } == true }
        editor().assertTextEquals(suggestion)
        compose.onNodeWithTag("send-message").assertIsEnabled()
        compose.runOnIdle {
            assertNull(controller.state.value.composerUi().prediction)
            assertTrue(reference.sent.isEmpty())
        }
    }

    @Test fun oversizedPasteCanBeCopiedOrCorrectedBeforeSending() = withConversation {
        val pasted = "a".repeat(15_999) + "\uD83C\uDF0D"
        editor().performTextReplacement("Last saved text")
        compose.waitUntil(5000) { store.value.drafts["reference-chat"] == "Last saved text" }
        editor().performTextReplacement(pasted)
        assertEquals(pasted, draftText())
        compose.onNodeWithTag("draft-limit-warning").assertIsDisplayed()
        compose.onNodeWithTag("draft-copy-all").assertIsEnabled().assertIsDisplayed()
        compose.onNodeWithTag("send-message").assertIsNotEnabled()
        compose.onNodeWithTag("voice-input").assertIsNotEnabled()
        compose.runOnIdle { assertTrue(reference.sent.isEmpty()) }
        editor().performTextReplacement("Corrected text")
        compose.onNodeWithTag("draft-limit-warning").assertDoesNotExist()
        compose.onNodeWithTag("send-message").assertIsEnabled()
        compose.waitUntil(5000) { store.value.drafts["reference-chat"] == "Corrected text" }
    }

    @Test fun tappingPredictionInsertsEditableDraftWithoutSending() = withConversation {
        finishTurn()
        waitForTag("composer-prediction")
        val field = editor().assertIsDisplayed().assertTextEquals(suggestion)
        val layout = mutableListOf<TextLayoutResult>()
        field.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layout) }
        assertTrue("Long suggestions must wrap inside the composer editor", layout.single().lineCount > 2)
        compose.runOnIdle { assertNull(store.value.drafts["reference-chat"]) }

        field.assertIsEnabled().performTouchInput { click() }
        field.assertIsFocused().assertTextEquals(suggestion)
        compose.onNodeWithTag("composer-prediction", useUnmergedTree = true).assertIsDisplayed()
        compose.runOnIdle { assertNull(store.value.drafts["reference-chat"]) }
        field.performTextReplacement("Review my edited request.")
        field.assertTextEquals("Review my edited request.")
        compose.waitUntil(5000) { store.value.drafts["reference-chat"] == "Review my edited request." }
        compose.runOnIdle { assertNull(controller.state.value.composerUi().prediction) }
        compose.onNodeWithTag("composer-prediction-dismiss").assertIsDisplayed().performTouchInput { click() }
        compose.onNodeWithTag("draft-clear-cancel").assertIsDisplayed().performClick()
        field.assertTextEquals("Review my edited request.")
        compose.runOnIdle { assertEquals("Review my edited request.", store.value.drafts["reference-chat"]) }
        compose.onNodeWithTag("composer-prediction-dismiss").assertIsDisplayed().performTouchInput { click() }
        compose.onNodeWithTag("draft-clear-confirm").assertIsDisplayed().performClick()
        assertEquals("", draftText())
        compose.waitUntil(5000) { store.value.drafts["reference-chat"].orEmpty().isEmpty() }
        compose.runOnIdle {
            assertEquals(listOf(Triple("reference-chat", "source-turn", false)), requests)
            assertTrue(reference.sent.isEmpty())
        }
    }

    @Test fun focusingEditorDismissesPredictionAndPlusCanRequestAgainWithoutSending() = withConversation {
        finishTurn()
        waitForTag("composer-prediction")

        editor().assertIsEnabled().performTouchInput { click() }
        editor().assertIsFocused().assertTextEquals(suggestion)
        compose.onNodeWithTag("composer-prediction", useUnmergedTree = true).assertIsDisplayed()
        compose.onNodeWithTag("composer-prediction-dismiss").assertIsDisplayed().performTouchInput { click() }
        compose.onNodeWithTag("composer-prediction", useUnmergedTree = true).assertDoesNotExist()
        assertEquals("", draftText())
        editor().performTouchInput { click() }
        editor().performTextReplacement("Write my own request")
        assertEquals("Write my own request", draftText())
        editor().performTextReplacement("")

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
        editor().assertIsDisplayed().assertTextEquals(suggestion)
        compose.runOnIdle {
            assertEquals(listOf(Triple("reference-chat", "source-turn", false), Triple("reference-chat", "source-turn", true)), requests)
            assertTrue(store.value.drafts["reference-chat"].orEmpty().isEmpty())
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
        editor().assertIsDisplayed().assertTextEquals(suggestion)
        compose.runOnIdle {
            assertEquals(List(2) { Triple("reference-chat", "source-turn", true) }, requests)
            assertNull(store.value.drafts["reference-chat"])
            assertTrue(reference.sent.isEmpty())
        }
    }
}
