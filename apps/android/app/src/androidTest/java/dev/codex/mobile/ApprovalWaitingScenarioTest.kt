package dev.codex.mobile

import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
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

    @Test fun commandApprovalStaysDiscoverableAndSendsOnlyAnExplicitNativeChoice() {
        val ordinary = Question("question", "turn", "Which branch?", listOf("dev"))
        val approval = Question(
            "native-command-approval:fixture", "turn",
            "Working directory\nC:\\fixture\n\nCommand\ngit ls-remote origin refs/heads/dev",
            listOf("Allow once", "Decline"), choicesOnly = true
        )
        val page = QuestionPage(1, "fixture", listOf(ordinary, approval), revision = "received", observedAt = 1, canAnswer = true)
        val state = mutableStateOf(ScreenState(
            selectedId = "fixture", questions = page, questionsCurrent = true,
            skippedQuestionIds = setOf(approval.id)
        ))
        var response: Pair<String, String>? = null
        val actions = object : QuestionsUiActions {
            override val dictationUiActions = object : DictationUiActions {
                override fun currentDictationUi() = state.value.dictationUi()
                override fun startMainDictation() = error("No dictation starts for an approval.")
                override fun startQuestionDictation(questionId: String, turnId: String) = error("No dictation starts for an approval.")
                override fun cancelRecordedDictation() = error("No recording was started.")
                override fun finishRecordedDictation() = error("No recording was started.")
                override fun sendRecordedDictation() = error("No recording was started.")
                override fun retryRecordedDictation() = error("No recording was started.")
                override fun recordedDictationError(message: String, questionId: String?, turnId: String?, queueItemId: String?, queueEditContextId: String?) = error(message)
            }
            override fun answerQuestion(questionId: String, answer: String) { response = questionId to answer }
            override fun closeQuestion() { state.value = state.value.copy(requestedQuestionId = null) }
            override fun openHistoryQuestion(questionId: String, turnId: String) {
                assertEquals(approval.turnId, turnId)
                state.value = state.value.copy(requestedQuestionId = questionId, skippedQuestionIds = emptySet())
            }
            override fun questionDraft(questionId: String, value: String) {
                state.value = state.value.copy(questionDrafts = mapOf(questionId to value))
            }
            override fun confirmAnswerReviewed() = Unit
            override fun refreshQuestions() = Unit
            override fun retryAnswer() = Unit
            override fun skipQuestion(questionId: String) = error("An approval cannot be skipped.")
        }

        compose.setFixtureContent { ChatTheme("dark") { ChatQuestions(state.value.questionsUi(), actions) } }
        val review = compose.onNodeWithTag("answer-question")
        review.assertTextEquals(compose.activity.getString(R.string.ui_review_command_approval)).assertIsEnabled().performClick()
        compose.onNodeWithText(compose.activity.getString(R.string.ui_command_approval)).assertIsDisplayed()
        compose.onNodeWithTag("question-prompt").assertTextEquals(approval.question).assertIsDisplayed()
        compose.onNodeWithText(compose.activity.getString(R.string.ui_approval_allow_once)).assertIsDisplayed()
        compose.onNodeWithText(compose.activity.getString(R.string.ui_approval_decline)).assertIsDisplayed()
        compose.onNodeWithTag("question-skip").assertDoesNotExist()
        val submit = compose.onNodeWithTag("question-send")
        submit.assertIsNotEnabled()
        compose.onNodeWithTag("question-option-0").assertIsEnabled().performClick()
        compose.onNodeWithTag("question-close").performClick()
        compose.onNodeWithTag("question-dialog").assertDoesNotExist()
        compose.runOnIdle { assertNull(response) }

        review.assertIsDisplayed().performClick()
        compose.runOnIdle { state.value = state.value.copy(questionsCurrent = false) }
        submit.assertIsNotEnabled()
        compose.onNodeWithTag("question-option-1").assertIsNotEnabled()
        compose.runOnIdle { state.value = state.value.copy(questionsCurrent = true) }
        compose.onNodeWithTag("question-option-1").assertIsEnabled().performClick()
        submit.assertIsEnabled().performClick()
        compose.runOnIdle { assertEquals(approval.id to "Decline", response) }
    }
}
