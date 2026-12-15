package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Backend-compatible pending confirmation in the unchanged production APK. */
class PendingConfirmationScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    @Test fun pendingConfirmationUsesNativeFormWithoutSendingConsentAsChatText() {
        lateinit var controller: MobileController
        compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.session != null }
        compose.runOnIdle { controller.select("chat-03") }
        compose.waitUntil(15000) { controller.state.value.questionsCurrent && controller.state.value.questions?.questions?.any { it.id.startsWith("mcp-confirmation:") } == true }
        val question = controller.state.value.questions!!.questions.single()
        compose.onNodeWithTag("draft-input").performTextReplacement("Keep the main draft")
        compose.onNodeWithTag("answer-question").assertIsDisplayed().performClick()
        compose.onNodeWithTag("question-prompt").assertTextContains("Allow access to Example Browser?\nComputer use\nApp: Example Browser")
        compose.onNodeWithTag("question-option-0").assertIsDisplayed().performClick()
        assertEquals("", compose.onNodeWithTag("question-answer-input").fetchSemanticsNode().config[SemanticsProperties.EditableText].text)
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle(); android.os.SystemClock.sleep(400)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "pending-confirmation.png")))
        compose.onNodeWithTag("question-send").performScrollTo().assertIsEnabled().performClick()
        compose.waitUntil(15000) { !controller.state.value.answering && controller.state.value.questionAnswerReceipts.any { it.questionId == question.id && it.answer == "Allow once" } }
        compose.onNodeWithTag("answer-question").assertDoesNotExist()
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep the main draft")
        assertFalse(controller.state.value.history!!.turns.flatMap { it.messages }.any { it.text == "Allow once" })
        compose.activityRule.scenario.recreate()
        compose.waitUntil(15000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("answer-question").assertDoesNotExist()
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep the main draft")
    }
}
