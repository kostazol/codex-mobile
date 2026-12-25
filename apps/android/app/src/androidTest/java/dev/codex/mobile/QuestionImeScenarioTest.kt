package dev.codex.mobile

import android.accessibilityservice.AccessibilityServiceInfo
import android.graphics.Rect
import android.view.accessibility.AccessibilityWindowInfo
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Mount the shipped dialog with a long prompt and exercise its real soft keyboard. */
class QuestionImeScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun growingFreeformAnswerStaysAboveOpenKeyboard() {
        val question = Question(
            id = "question", turnId = "turn",
            question = "The existing implementation collects information from several devices and stores their results. " +
                "Some devices report additional measurements, and the next step requires deciding how to retain those measurements. " +
                "Which parts should be included in the next development task?",
            options = listOf(
                "Correct the existing cache and retry behavior on a separate local branch; discuss additional measurements separately.",
                "Review all existing cases and prepare a report about the current behavior before making code changes.",
                "Correct all of the existing behavior and extend the record format for the additional measurements on separate branches."
            ),
        )
        val screen = mutableStateOf(ScreenState(
            selectedId = "chat",
            questions = QuestionPage(1, "chat", listOf(question), revision = "questions", observedAt = 1, canAnswer = true),
            questionsCurrent = true,
        ))
        val dictation = object : DictationUiActions {
            override fun currentDictationUi() = screen.value.dictationUi()
            override fun startMainDictation() = Unit
            override fun startQuestionDictation(questionId: String, turnId: String) = Unit
            override fun cancelRecordedDictation() = Unit
            override fun finishRecordedDictation() = Unit
            override fun sendRecordedDictation() = Unit
            override fun retryRecordedDictation() = Unit
            override fun recordedDictationError(message: String, questionId: String?, turnId: String?, queueItemId: String?, queueEditContextId: String?) = Unit
        }
        val actions = object : QuestionsUiActions {
            override val dictationUiActions = dictation
            override fun answerQuestion(questionId: String, answer: String) = error("Typing must not submit the form")
            override fun closeQuestion() { screen.value = screen.value.copy(requestedQuestionId = null) }
            override fun confirmAnswerReviewed() = Unit
            override fun openHistoryQuestion(questionId: String, turnId: String) {
                screen.value = screen.value.copy(requestedQuestionId = questionId)
            }
            override fun questionDraft(questionId: String, value: String) {
                screen.value = screen.value.copy(questionDrafts = screen.value.questionDrafts + (questionId to value))
            }
            override fun refreshQuestions() = Unit
            override fun retryAnswer() = Unit
            override fun skipQuestion(questionId: String) = false
        }
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val device = UiDevice.getInstance(instrumentation)
        val automation = instrumentation.uiAutomation
        val originalFlags = automation.serviceInfo.flags
        fun keyboardTop(): Int? = automation.windows
            .firstOrNull { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD }
            ?.let { window -> Rect().apply { window.getBoundsInScreen(this) }.top }
            ?.takeIf { it > 0 && it < device.displayHeight }

        val field = compose.onNodeWithTag("question-answer-input")
        fun visibility(): FieldVisibility {
            val node = field.fetchSemanticsNode()
            return compose.runOnIdle {
                val info = node.layoutInfo
                FieldVisibility(
                    info.height,
                    node.boundsInRoot.height,
                    info.coordinates.localToScreen(Offset.Zero).y + info.height,
                    keyboardTop(),
                )
            }
        }

        fun assertFullyVisible(line: Int): FieldVisibility {
            compose.waitUntil(5000) { visibility().fullyVisible }
            return visibility().also {
                assertTrue("Answer line $line must remain wholly above the open IME: $it", it.fullyVisible)
            }
        }

        try {
            automation.serviceInfo = automation.serviceInfo.apply {
                flags = flags or AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS
            }
            compose.setFixtureContent {
                ChatTheme("dark") {
                    Column(Modifier.fillMaxSize()) { ChatQuestions(screen.value.questionsUi(), actions) }
                }
            }
            compose.onNodeWithTag("answer-question").assertIsEnabled().performClick()
            field.performScrollTo().assertIsDisplayed().performTouchInput { click(center) }
            compose.waitUntil(5000) { keyboardTop() != null }
            field.performTextInput("First line")
            field.performScrollTo()
            val initial = assertFullyVisible(1)
            var measuredHeight = initial.fullHeight
            var answer = "First line"
            for (line in listOf("Second line", "Third line", "Fourth line")) {
                // Input into the same focused editor; never scroll or reopen the
                // dialog or keyboard to accommodate a newly added line.
                field.performTextInput("\n$line")
                answer += "\n$line"
                compose.waitUntil(5000) { visibility().fullHeight > measuredHeight }
                val current = assertFullyVisible(answer.lines().size)
                assertTrue("The multiline editor must actually grow", current.fullHeight > measuredHeight)
                measuredHeight = current.fullHeight
                compose.runOnIdle { assertEquals(answer, screen.value.questionDrafts[question.id]) }
            }
            field.assertIsFocused().assertTextEquals(answer)
            assertNotNull("The keyboard must remain open throughout typing", keyboardTop())
        } finally {
            if (keyboardTop() != null) device.pressBack()
            automation.serviceInfo = automation.serviceInfo.apply { flags = originalFlags }
        }
    }

    private data class FieldVisibility(
        val fullHeight: Int,
        val visibleHeight: Float,
        val bottomOnScreen: Float,
        val keyboardTop: Int?,
    ) {
        val fullyVisible get() = fullHeight > 0 && visibleHeight + 1 >= fullHeight &&
            keyboardTop != null && bottomOnScreen <= keyboardTop + 1f
    }
}
