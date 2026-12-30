package dev.codex.mobile

internal data class HistoryQuestionUiState(val question: MessageQuestion, val selectedId: String?,
    val answer: String?, val pending: Boolean, val canOpen: Boolean, val canAnswer: Boolean)

internal fun ScreenState.historyQuestionUi(turnId: String, question: MessageQuestion, source: HistorySourceIndex? = null): HistoryQuestionUiState {
    val answer = historyQuestionAnswer(this, turnId, question.id, source)
    val page = questions?.takeIf { it.threadId == selectedId }
    val pending = page?.questions?.any {
        it.id == question.id && it.turnId == turnId && it.answer == null
    } == true && answer == null
    val canAnswer = pending && questionsCurrent && page?.canAnswer == true && !answering && !pendingAnswer && !answerUncertain
    return HistoryQuestionUiState(question, selectedId, answer, pending, recordedDictation == null, canAnswer)
}

internal data class HistoryThreadOwner(val connection: UiConnection, val deviceId: String?, val threadId: String?, val serverGeneration: Int)

internal fun ScreenState.historyThreadOwner() = HistoryThreadOwner(uiConnection(), session?.deviceId, selectedId, serverSelectionGeneration)

internal data class HistoryMessageUiState(val message: Message, val media: MessageMediaUiState,
    val questions: List<HistoryQuestionUiState>, val canBranch: Boolean, val branchBusy: Boolean, val threadOwner: HistoryThreadOwner,
    val canEdit: Boolean = false)

internal fun ScreenState.historyMessageUi(turnId: String, source: Message, index: HistorySourceIndex? = null): HistoryMessageUiState {
    val message = questionHistoryMessage(source)
    return HistoryMessageUiState(message, messageMediaUi(), message.questions.map { historyQuestionUi(turnId, it, index) },
        canBranchMessage(this, turnId, message), branch?.busy == true, historyThreadOwner(), canEditSentMessage(turnId, source))
}

internal interface HistoryMessageUiActions {
    val media: MessageMediaUiActions
    fun openHistoryQuestion(questionId: String, turnId: String)
    fun branchFromMessage(turnId: String, message: Message)
    fun editSentMessage(owner: HistoryThreadOwner, turnId: String, message: Message)
    suspend fun openHistoryThread(owner: HistoryThreadOwner, threadId: String): Boolean
}

internal class ControllerHistoryMessageUiActions(private val controller: MobileController) : HistoryMessageUiActions {
    override val media get() = controller.messageMediaUiActions
    override fun openHistoryQuestion(questionId: String, turnId: String) { controller.openHistoryQuestion(questionId, turnId) }
    override fun branchFromMessage(turnId: String, message: Message) { controller.branchFromMessage(turnId, message) }
    override fun editSentMessage(owner: HistoryThreadOwner, turnId: String, message: Message) { controller.openMessageEdit(owner, turnId, message) }
    override suspend fun openHistoryThread(owner: HistoryThreadOwner, threadId: String) = controller.openHistoryThread(owner, threadId)
}
