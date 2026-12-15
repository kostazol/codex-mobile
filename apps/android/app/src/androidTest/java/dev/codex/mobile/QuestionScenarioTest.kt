package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.junit4.createEmptyComposeRule
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.geometry.Offset
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import androidx.lifecycle.ViewModelProvider
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Real native pending-question UI and authenticated BFF submission. */
class QuestionScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun duringQuestionRecording(action: () -> Unit) {
        // Microphone callbacks keep recomposing the recording strip. Step the
        // test clock explicitly until the real touch ends the capture.
        compose.mainClock.autoAdvance = false
        try {
            action()
        } finally {
            compose.mainClock.autoAdvance = true
        }
    }

    private fun waitForRecordingFrame(condition: () -> Boolean) {
        compose.waitUntil(10000) {
            compose.mainClock.advanceTimeByFrame()
            condition()
        }
    }

    @Test fun closeRetainsQuestionSkipPersistsAndDictationTargetsOnlyAnswer() {
        compose.waitUntil(20000) { compose.onAllNodesWithTag("answer-question").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("answer-question").performClick()
        compose.onNodeWithTag("question-dialog").assertIsDisplayed()
        compose.onNodeWithTag("question-prompt").assertTextEquals("Which verification should run next?")
        compose.onNodeWithTag("question-send").assertIsNotEnabled()
        compose.onNodeWithTag("question-option-0").performClick()
        compose.onNodeWithTag("question-option-0").assertIsSelected()
        compose.onNodeWithTag("question-close").performClick()
        compose.onNodeWithTag("question-dialog").assertDoesNotExist()
        compose.onNodeWithTag("answer-question").assertIsDisplayed().performClick()
        compose.onNodeWithTag("question-option-0").assertIsSelected()
        compose.onNodeWithTag("question-answer-input").performTextReplacement("Include the attachment flow.")
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle()
        if (device.executeShellCommand("dumpsys input_method").contains("mInputShown=true")) device.pressBack()
        compose.waitForIdle()
        if (InstrumentationRegistry.getArguments().getString("recordedDictation") == "true") {
            compose.onNodeWithTag("question-voice").performScrollTo()
            duringQuestionRecording {
                compose.onNodeWithTag("question-voice").performClick()
                waitForRecordingFrame { compose.onAllNodesWithTag("question-voice-recording").fetchSemanticsNodes().isNotEmpty() }
                compose.onNodeWithTag("question-voice-cancel").assertIsDisplayed().performClick()
            }
            compose.onNodeWithTag("question-answer-input").assertTextEquals("Include the attachment flow.")
            duringQuestionRecording {
                compose.onNodeWithTag("question-voice").performClick()
                waitForRecordingFrame { compose.onAllNodesWithTag("question-voice-recording").fetchSemanticsNodes().isNotEmpty() }
                compose.onNodeWithTag("question-close").assertIsDisplayed().performClick()
            }
            compose.onNodeWithTag("question-dialog").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals("Remember this private draft")
            compose.onNodeWithTag("answer-question").performClick()
            compose.onNodeWithTag("question-option-0").assertIsSelected()
            compose.onNodeWithTag("question-answer-input").assertTextEquals("Include the attachment flow.")
            duringQuestionRecording {
                compose.onNodeWithTag("question-voice").performClick()
                waitForRecordingFrame {
                    runCatching { compose.onNodeWithTag("question-voice-duration").fetchSemanticsNode().config[SemanticsProperties.StateDescription].substringBefore(' ').toLong() >= 300 }.getOrDefault(false)
                }
                compose.onNodeWithTag("question-voice-finish").assertIsDisplayed().performClick()
            }
            compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("question-answer-input").assertIsEnabled().assertTextEquals("Include the attachment flow. Synthetic dictated text.") }.isSuccess }
            compose.onNodeWithTag("question-option-0").assertIsSelected()
            // Exercise the actual Stop touch, separately from the checkmark's
            // semantics action. Transcription must leave this exact form open.
            compose.onNodeWithTag("question-answer-input").performTextReplacement("Short")
            val staleSkip = requireNotNull(compose.onNodeWithTag("question-skip").fetchSemanticsNode().config[SemanticsActions.OnClick].action)
            var stopPoint = Offset.Zero
            duringQuestionRecording {
                compose.onNodeWithTag("question-voice").performClick()
                waitForRecordingFrame {
                    runCatching { compose.onNodeWithTag("question-voice-stop").assertIsEnabled() }.isSuccess
                }
                compose.runOnUiThread {
                    staleSkip()
                    val current = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller.state.value
                    assertNotNull(current.requestedQuestionId)
                    assertTrue(current.skippedQuestionIds.isEmpty())
                    assertNotNull(current.recordedDictation)
                }
                val stopBounds = compose.onNodeWithTag("question-voice-stop").fetchSemanticsNode().boundsInRoot
                stopPoint = stopBounds.center + Offset(0f, stopBounds.height * .4f)
                compose.onNodeWithTag("question-voice-stop").assertIsDisplayed().performTouchInput { click(Offset(stopBounds.width / 2, stopBounds.height * .9f)) }
            }
            compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("question-answer-input").assertIsEnabled().assertTextEquals("Short Synthetic dictated text.") }.isSuccess }
            compose.onNodeWithTag("question-dialog").assertIsDisplayed()
            assertFalse("The Stop touch area must not become Send after transcription", compose.onNodeWithTag("question-send").fetchSemanticsNode().boundsInRoot.contains(stopPoint))
            assertFalse("The Stop touch area must not become Skip after transcription", compose.onNodeWithTag("question-skip").fetchSemanticsNode().boundsInRoot.contains(stopPoint))
            val dialogOrigin = compose.onNodeWithTag("question-dialog").fetchSemanticsNode().boundsInRoot.topLeft
            compose.onNodeWithTag("question-dialog").performTouchInput { click(stopPoint - dialogOrigin) }
            compose.onNodeWithTag("question-dialog").assertIsDisplayed()
            assertTrue(saved().skippedQuestions["chat-01"].orEmpty().isEmpty())
            assertTrue(saved().pendingAnswers.isEmpty())
            assertTrue(saved().acknowledgedAnswers["chat-01"].orEmpty().isEmpty())
            compose.onNodeWithTag("question-answer-input").performTextReplacement("Corrected dictated answer.")
            duringQuestionRecording {
                compose.onNodeWithTag("question-voice").performClick()
                waitForRecordingFrame {
                    runCatching { compose.onNodeWithTag("question-voice-stop").assertIsEnabled() }.isSuccess
                }
                compose.onNodeWithTag("question-voice-stop").assertIsDisplayed().performTouchInput { click() }
            }
            compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("question-answer-input").assertIsEnabled().assertTextEquals("Corrected dictated answer. Synthetic dictated text.") }.isSuccess }
            compose.onNodeWithTag("question-option-0").assertIsSelected()
            assertTrue(saved().skippedQuestions["chat-01"].orEmpty().isEmpty())
            assertTrue(saved().pendingAnswers.isEmpty())
            assertTrue(saved().acknowledgedAnswers["chat-01"].orEmpty().isEmpty())
            compose.onNodeWithTag("draft-input").assertTextEquals("Remember this private draft")
            // Preserve the original cold-launch answer fixture as well.
            compose.onNodeWithTag("question-answer-input").performTextReplacement("Include the attachment flow. Synthetic dictated text.")
        }
        clearKnownLauncherDialog(compose.activity, device, "question")
        assertTrue(UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).takeScreenshot(File(compose.activity.getExternalFilesDir(null), "remote-question.png")))
        compose.onNodeWithTag("question-skip").performScrollTo().performClick()
        compose.onNodeWithTag("answer-question").assertDoesNotExist()
        compose.waitUntil(10000) { saved().skippedQuestions["chat-01"].orEmpty().isNotEmpty() }
        compose.activityRule.scenario.recreate()
        compose.waitUntil(15000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("answer-question").assertDoesNotExist()
        assertEquals("Remember this private draft", saved().drafts["chat-01"])
    }
}

class QuestionAnswerFixtureTest {
    @get:Rule val compose = createEmptyComposeRule()

    @Test fun verifyDismissalAfterColdLaunch() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val store = EncryptedStore(context)
        ActivityScenario.launch(MainActivity::class.java).use {
            compose.openRetainedChat()
            compose.waitUntil(15000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
            val state = runBlocking { store.load() }
            assertEquals("chat-01", state.selectedId)
            val questionId = state.skippedQuestions["chat-01"].orEmpty().single().questionId
            assertEquals(questionId, state.questionDrafts["chat-01"].orEmpty().keys.single())
            compose.onNodeWithTag("answer-question").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Remember this private draft")
        }
    }
}

class QuestionAnswerScenarioTest {
    @get:Rule val compose = createEmptyComposeRule()
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun saved() = runBlocking { EncryptedStore(context).load() }
    private fun waitTag(tag: String) = compose.waitUntil(15000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun sourceQuestions(controller: MobileController): QuestionPage {
        val before = saved()
        val credential = requireNotNull(before.session)
        if (InstrumentationRegistry.getArguments().getString("forceQuestionReadCredentialRollover") == "true") {
            // A separate synthetic client rotates only the short-lived access
            // token. The real mounted controller must recover its own session.
            runBlocking { HttpApi(before.serverUrl).refresh(credential.refreshToken, java.util.UUID.randomUUID().toString()) }
        }
        try { return runBlocking { HttpApi(before.serverUrl).questions(credential.accessToken, "chat-01").body!! } }
        catch (error: ApiFailure) {
            if (error.status != 401 || error.code == "device_revoked") throw error
            // This independent read does not own the mounted controller's auth
            // mutex. Its disk snapshot can become stale during a normal refresh.
            // Never refresh/rotate the app credential from the verifier itself.
            compose.runOnIdle { controller.refreshQuestions() }
            val changed = runCatching {
                compose.waitUntil(5000) { saved().session?.accessToken?.let { it != credential.accessToken } == true }
            }.isSuccess
            val after = saved()
            val evidence = "sourceReadStatus=${error.status}; sourceReadCode=${error.code}; credentialChanged=$changed; pendingRefresh=${after.pendingRefreshId != null}; beforeExpired=${credential.accessExpiresAt <= System.currentTimeMillis()}"
            File(context.getExternalFilesDir(null), "question-read-auth-diagnostic.txt").writeText(evidence)
            InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply { putString("questionReadAuth", evidence) })
            if (!changed) throw error
            val current = requireNotNull(after.session)
            assertEquals(before.serverUrl, after.serverUrl)
            assertEquals(credential.serverId, current.serverId)
            assertEquals(credential.accountEpoch, current.accountEpoch)
            assertEquals(credential.deviceId, current.deviceId)
            assertEquals("The independent read must preserve the permanent credential", credential.refreshToken, current.refreshToken)
            return runBlocking { HttpApi(after.serverUrl).questions(current.accessToken, "chat-01").body!! }
        }
    }

    @Test fun answerSurvivesColdLaunchAfterOnlyFixtureDismissalIsCleared() {
        val fixture = saved()
        assertEquals("chat-01", fixture.selectedId)
        val (questionId, expectedAnswer) = fixture.questionDrafts["chat-01"].orEmpty().entries.single()
        assertEquals(questionId, fixture.skippedQuestions["chat-01"].orEmpty().single().questionId)
        assertTrue(expectedAnswer.startsWith("Smoke test\n\n"))
        assertTrue(expectedAnswer.contains("Include the attachment flow."))
        // This phase starts in a fresh process, before the application owns the private state.
        runBlocking { EncryptedStore(context).save(fixture.copy(skippedQuestions = fixture.skippedQuestions - "chat-01")) }

        ActivityScenario.launch(MainActivity::class.java).use { scenario ->
            compose.openRetainedChat()
            waitTag("answer-question")
            compose.onNodeWithTag("answer-question").performClick()
            compose.onNodeWithTag("question-prompt").assertTextEquals("Which verification should run next?")
            compose.onNodeWithTag("question-option-0").assertIsSelected()
            compose.onNodeWithTag("question-answer-input").assertTextEquals(expectedAnswer.removePrefix("Smoke test\n\n"))
            compose.onNodeWithTag("question-send").performScrollTo().assertIsEnabled().performClick()
            compose.waitUntil(15000) {
                val state = saved()
                state.pendingAnswers.isEmpty() && state.acknowledgedAnswers["chat-01"].orEmpty().any { it.questionId == questionId && it.answer == expectedAnswer }
            }
            compose.onNodeWithTag("answer-question").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Remember this private draft")
            lateinit var controller: MobileController
            scenario.onActivity { controller = ViewModelProvider(it)[MobileViewModel::class.java].controller }
            val source = sourceQuestions(controller)
            assertEquals(expectedAnswer, source.questions.single { it.id == questionId }.answer)
        }
        ActivityScenario.launch(MainActivity::class.java).use {
            compose.openRetainedChat()
            waitTag("draft-input")
            compose.onNodeWithTag("answer-question").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Remember this private draft")
            assertTrue(saved().pendingAnswers.isEmpty())
            assertTrue(saved().acknowledgedAnswers["chat-01"].orEmpty().any { it.questionId == questionId && it.answer == expectedAnswer })
            assertEquals("Remember this private draft", saved().drafts["chat-01"])
        }
    }
}
