package dev.codex.mobile

internal data class QuestionsUiState(
    val selectedId: String?, val questions: QuestionPage?, val questionsBusy: Boolean,
    val questionsCurrent: Boolean, val questionsError: String?, val questionDrafts: Map<String, String>,
    val answering: Boolean, val pendingAnswer: Boolean, val pendingAnswerQuestionId: String?,
    val answerUncertain: Boolean, val answerError: String?, val skippedQuestionIds: Set<String>,
    val requestedQuestionId: String?, val recordedDictation: RecordedDictationState?, val dictation: DictationUiState,
) {
    val page get() = questions?.takeIf { it.threadId == selectedId }
    val canAnswer get() = questionsCurrent && page?.canAnswer == true
}

internal fun ScreenState.questionsUi() = QuestionsUiState(selectedId, questions, questionsBusy,
    questionsCurrent, questionsError, questionDrafts, answering, pendingAnswer, pendingAnswerQuestionId,
    answerUncertain, answerError, skippedQuestionIds, requestedQuestionId, recordedDictation, dictationUi())

internal interface QuestionsUiActions {
    val dictationUiActions: DictationUiActions
    fun answerQuestion(questionId: String, answer: String)
    fun closeQuestion()
    fun confirmAnswerReviewed()
    fun openHistoryQuestion(questionId: String, turnId: String)
    fun questionDraft(questionId: String, value: String)
    fun refreshQuestions()
    fun retryAnswer()
    /** False means the form stays open; callers must not cancel capture first. */
    fun skipQuestion(questionId: String): Boolean
}

internal class ControllerQuestionsUiActions(private val controller: MobileController) : QuestionsUiActions {
    override val dictationUiActions get() = controller.dictationUiActions
    override fun answerQuestion(questionId: String, answer: String) { controller.answerQuestion(questionId, answer) }
    override fun closeQuestion() { controller.closeQuestion() }
    override fun confirmAnswerReviewed() { controller.confirmAnswerReviewed() }
    override fun openHistoryQuestion(questionId: String, turnId: String) { controller.openHistoryQuestion(questionId, turnId) }
    override fun questionDraft(questionId: String, value: String) { controller.questionDraft(questionId, value) }
    override fun refreshQuestions() { controller.refreshQuestions() }
    override fun retryAnswer() { controller.retryAnswer() }
    override fun skipQuestion(questionId: String) = controller.skipQuestion(questionId)
}
