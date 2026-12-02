package dev.codex.mobile

import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import org.junit.Rule
import org.junit.Test

class ApprovalWaitingScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun exactApprovalWaitIsVisibleUntilTheRequestArrives() {
        val waiting = QuestionPage(
            1, "fixture", emptyList(), revision = "waiting", observedAt = 1,
            pendingNativeTurnId = "turn", pendingNativeApproval = true
        )
        val state = mutableStateOf(ScreenState(selectedId = "fixture", questions = waiting, questionsCurrent = true))
        val actions = object : QuestionsUiActions {
            override val dictationUiActions get() = error("No question editor is open.")
            override fun answerQuestion(questionId: String, answer: String) = error("Observation never sends an answer.")
            override fun closeQuestion() = Unit
            override fun confirmAnswerReviewed() = Unit
            override fun openHistoryQuestion(questionId: String, turnId: String) = Unit
            override fun questionDraft(questionId: String, value: String) = Unit
            override fun refreshQuestions() = Unit
            override fun retryAnswer() = Unit
            override fun skipQuestion(questionId: String) = false
        }
        compose.setFixtureContent { ChatTheme("dark") { ChatQuestions(state.value.questionsUi(), actions) } }
        compose.onNodeWithTag("waiting-for-approval").assertIsDisplayed()
        compose.onNodeWithTag("answer-question").assertDoesNotExist()

        compose.runOnIdle { state.value = state.value.copy(questionsCurrent = false) }
        compose.onNodeWithTag("waiting-for-approval").assertDoesNotExist()

        val received = Question("native-file-permission:fixture", "turn", "Read a synthetic file?", listOf("Allow for this turn", "Decline"), choicesOnly = true)
        compose.runOnIdle {
            state.value = state.value.copy(questionsCurrent = true, questions = waiting.copy(
                questions = listOf(received), revision = "received", canAnswer = true,
                pendingNativeTurnId = null, pendingNativeApproval = false))
        }
        compose.onNodeWithTag("waiting-for-approval").assertDoesNotExist()
        compose.onNodeWithTag("answer-question").assertIsDisplayed()
    }
}
