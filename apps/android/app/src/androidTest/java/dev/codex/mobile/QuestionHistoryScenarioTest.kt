package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createEmptyComposeRule
import androidx.compose.ui.geometry.Offset
import androidx.lifecycle.ViewModelProvider
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Uses the production history card, native modal and authenticated source reply. */
class QuestionHistoryScenarioTest {
    @get:Rule val compose = createEmptyComposeRule()
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private val id = "[\"request_user_input_async\",\"chat-01-question\",0]"
    private val tag get() = "history-question-$id"
    private lateinit var controller: MobileController
    private fun saved() = runBlocking { EncryptedStore(context).load() }
    private fun card() {
        compose.waitUntil(15000) { controller.state.value.history != null }
        if (conversationRows(controller.state.value).none { row -> row.event?.message?.questions?.any { it.id == id } == true }) {
            compose.onAllNodesWithTag("scroll-to-latest").fetchSemanticsNodes().singleOrNull()?.let {
                compose.onNodeWithTag("scroll-to-latest").performTouchInput { click(center) }
                compose.waitForIdle()
            }
            for (attempt in 0 until 16) {
                if (conversationRows(controller.state.value).any { row -> row.event?.message?.questions?.any { it.id == id } == true }) break
                compose.loadEarlierPageFromTop(controller)
            }
        }
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag(tag))
        // Bring the whole card below the floating header before inspecting or
        // tapping it. Lazy scroll-to-node only guarantees partial visibility.
        repeat(3) {
            val bounds = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot
            val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
            val viewport = compose.onNodeWithTag("history-list").fetchSemanticsNode().boundsInRoot
            val safeTop = maxOf(header.bottom + 12f, viewport.top + 12f)
            if (bounds.top >= safeTop && bounds.bottom <= viewport.bottom - 12f) return@repeat
            val delta = ((safeTop + viewport.bottom) / 2 - bounds.center.y).coerceIn(-viewport.height * .3f, viewport.height * .3f)
            compose.onNodeWithTag("history-list").performTouchInput {
                val start = Offset(width * .8f, height * .5f)
                swipe(start, start + Offset(0f, delta), 300)
            }
            compose.mainClock.advanceTimeBy(700)
            compose.waitForIdle()
        }
        compose.onNodeWithTag(tag).assertIsDisplayed()
    }
    private fun captureFailure() {
        runCatching {
            val state = controller.state.value
            val rows = conversationRows(state)
            File(context.getExternalFilesDir(null), "question-history-diagnostic.txt").writeText("selected=${state.selectedId}; questions=${rows.count { it.event?.message?.questions?.isNotEmpty() == true }}; replyRows=${rows.count { it.event?.message?.questionReplies?.isNotEmpty() == true }}; answerReceipts=${state.questionAnswerReceipts.size}")
            val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
            device.takeScreenshot(File(context.getExternalFilesDir(null), "question-history-failure.png"))
            device.dumpWindowHierarchy(File(context.getExternalFilesDir(null), "question-history-hierarchy.xml"))
        }
    }
    @Test fun sourceCardOpensExactQuestionAndKeepsReadableAnswerAfterRelaunch() {
        val initialDraft = saved().drafts["chat-01"].orEmpty()
        val alreadyAnswered = InstrumentationRegistry.getArguments().getString("historyAlreadyAnswered") == "true"
        val expectedAnswer = if (alreadyAnswered) requireNotNull(saved().acknowledgedAnswers["chat-01"].orEmpty().find { it.questionId == id }?.answer)
            else "Smoke test\n\nInclude the attachment flow."
        assertTrue(expectedAnswer.startsWith("Smoke test\n\n") && expectedAnswer.contains("Include the attachment flow."))
        ActivityScenario.launch(MainActivity::class.java).use { scenario ->
            compose.openRetainedChat()
            try {
            scenario.onActivity { controller = ViewModelProvider(it)[MobileViewModel::class.java].controller }
            compose.waitUntil(15000) { controller.state.value.questionsCurrent && controller.state.value.questions?.questions?.any { it.id == id } == true }
            card()
            val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
            assertTrue(device.takeScreenshot(File(context.getExternalFilesDir(null), "question-history-pending.png")))
            if (!alreadyAnswered) {
            compose.onNodeWithTag(tag).performClick()
            compose.onNodeWithTag("question-skip").performScrollTo().performClick()
            compose.onNodeWithTag("answer-question").assertDoesNotExist()
            assertTrue(saved().pendingAnswers.isEmpty())
            card()
            compose.onNodeWithTag(tag).performClick()
            val reopened = controller.state.value
            println("Question reopen: requested=${reopened.requestedQuestionId == id}, skipped=${id in reopened.skippedQuestionIds}, sourcePending=${reopened.questions?.questions?.any { it.id == id && it.answer == null }}, sourceCurrent=${reopened.questionsCurrent}, turnMatches=${reopened.questions?.questions?.find { it.id == id }?.turnId == "chat-01-turn-35"}")
            assertTrue(device.takeScreenshot(File(context.getExternalFilesDir(null), "question-history-reopened.png")))
            compose.waitUntil(8000) { compose.onAllNodesWithTag("question-prompt").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("question-prompt").assertTextEquals("Which verification should run next?")
            compose.onNodeWithTag("question-option-0").performClick()
            compose.onNodeWithTag("question-answer-input").performTextReplacement("Include the attachment flow.")
            device.waitForIdle()
            if (device.executeShellCommand("dumpsys input_method").contains("mInputShown=true")) device.pressBack()
            compose.onNodeWithTag("question-send").performScrollTo().assertIsEnabled().performClick()
            compose.waitUntil(15000) { saved().acknowledgedAnswers["chat-01"].orEmpty().any { it.questionId == id && it.answer == expectedAnswer } && saved().pendingAnswers.isEmpty() }
            compose.onNodeWithTag("question-dialog").assertDoesNotExist()
            }
            card()
            assertTrue(device.takeScreenshot(File(context.getExternalFilesDir(null), "question-history-answered.png")))
            compose.onNode(hasText(expectedAnswer) and hasAnyAncestor(hasTestTag(tag)), useUnmergedTree = true).assertIsDisplayed()
            compose.waitUntil(15000) { controller.state.value.history?.turns.orEmpty().flatMap { it.messages }.any { it.role == "user" && it.questionReplies.any { reply -> reply.questionId == id && reply.answer == expectedAnswer } } }
            assertTrue(controller.state.value.history!!.turns.flatMap { it.messages }.filter { it.role == "user" }.all { !questionHistoryMessage(it).text.contains("<send_user_message_question_reply>") })
            compose.onAllNodesWithText("<send_user_message_question_reply>", substring = true).assertCountEquals(0)
            val visibleReplies = conversationRows(controller.state.value).mapNotNull { it.event?.message }.filter { it.role == "user" && questionHistoryMessage(it).text == expectedAnswer }
            assertTrue("A linked answer must appear only inside its visible source question card", visibleReplies.isEmpty())
            compose.onAllNodesWithText(expectedAnswer, useUnmergedTree = true).assertCountEquals(1)
            assertEquals(initialDraft, saved().drafts["chat-01"].orEmpty())
            } catch (failure: Throwable) { captureFailure(); throw failure }
        }
        ActivityScenario.launch(MainActivity::class.java).use { scenario ->
            compose.openRetainedChat()
            try {
            scenario.onActivity { controller = ViewModelProvider(it)[MobileViewModel::class.java].controller }
            compose.waitUntil(15000) { compose.onAllNodesWithTag("history-list").fetchSemanticsNodes().isNotEmpty() }
            card()
            compose.onNodeWithTag(tag).performClick()
            compose.onNodeWithTag("history-question-details").assertIsDisplayed()
            val questionSection = compose.onNodeWithTag("history-question-details-question").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val divider = compose.onNodeWithTag("history-question-details-divider").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val answerSection = compose.onNodeWithTag("history-question-details-answer").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Question and answer must be separated by a visible divider", questionSection.bottom <= divider.top + 1f && divider.bottom <= answerSection.top + 1f)
            compose.onNode(hasText("Which verification should run next?") and hasAnyAncestor(hasTestTag("history-question-details-question")), useUnmergedTree = true).assertIsDisplayed()
            expectedAnswer.split("\n\n").forEach { paragraph ->
                compose.onNode(hasText(paragraph) and hasAnyAncestor(hasTestTag("history-question-details-answer")), useUnmergedTree = true).assertIsDisplayed()
            }
            assertTrue(UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).takeScreenshot(File(context.getExternalFilesDir(null), "question-history-details.png")))
            compose.onAllNodesWithText("<send_user_message_question_reply>", substring = true).assertCountEquals(0)
            compose.onNodeWithTag("question-send").assertDoesNotExist()
            assertEquals(initialDraft, saved().drafts["chat-01"].orEmpty())
            } catch (failure: Throwable) { captureFailure(); throw failure }
        }
    }
}
