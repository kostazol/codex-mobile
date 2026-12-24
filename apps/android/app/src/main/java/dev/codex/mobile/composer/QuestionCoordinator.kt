package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import java.util.UUID

internal interface QuestionStorage {
    fun pendingAnswer(threadId: String): PendingAnswer?
    val pendingAnswerCount: Int
    fun setPendingAnswer(threadId: String, answer: PendingAnswer?)
    fun questionDrafts(threadId: String): Map<String, String>
    fun setQuestionDrafts(threadId: String, drafts: Map<String, String>)
    fun skippedQuestions(threadId: String): List<SkippedQuestion>
    fun setSkippedQuestions(threadId: String, skipped: List<SkippedQuestion>)
    fun acknowledgedAnswers(threadId: String): List<AcknowledgedAnswer>
    fun acceptAnswer(threadId: String, drafts: Map<String, String>, acknowledged: List<AcknowledgedAnswer>)
}

internal data class QuestionContext(
    val threadId: String?, val selection: Int, val visible: Boolean, val isSubagent: Boolean,
    val enabled: Boolean, val dictating: String?, val recordedQuestionId: String?
)

internal data class QuestionView(
    val questions: QuestionPage? = null, val questionsBusy: Boolean = false,
    val questionsCurrent: Boolean = false, val questionsError: String? = null,
    val questionDrafts: Map<String, String> = emptyMap(), val answering: Boolean = false,
    val pendingAnswer: Boolean = false, val pendingAnswerQuestionId: String? = null,
    val answerUncertain: Boolean = false, val answerError: String? = null,
    val skippedQuestionIds: Set<String> = emptySet(), val requestedQuestionId: String? = null,
    val questionAnswerReceipts: List<AcknowledgedAnswer> = emptyList(),
    val backgroundRetry: Boolean = false
)

internal class QuestionCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: QuestionStorage,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val context: () -> QuestionContext,
    private val persistLatest: suspend () -> Unit,
    private val scheduleSave: () -> Unit,
    private val revoked: suspend (String?) -> Unit,
    private val storageFailed: () -> Unit,
    private val refreshHistory: suspend () -> Unit,
    private val questionsChanged: () -> Unit,
    private val cancelQuestionDictation: (String) -> Unit,
    private val cancelRecordedDictation: () -> Unit,
    private val changed: (QuestionView) -> Unit,
    private val questionsObserved: (QuestionPage) -> Unit = {},
    private val answerAccepted: (String, String, String) -> Unit = { _, _, _ -> },
) {
    private var account = 0
    private var questionsGeneration = 0
    private var questionsPoll: Job? = null
    private var questionsJob: Job? = null
    private val questionsRetry = ReadRetryBackoff()
    private val nativeObservationRetry = ReadRetryBackoff()
    private var visibleConversation: String? = null
    private var pendingNativeTurn: String? = null
    private var nativeObservationSettled = false
    private var nativeObservationError: String? = null
    private val answerJobs = mutableMapOf<String, Job>()
    private var view = QuestionView()
        set(value) { field = value; changed(value) }

    fun stopObservation(except: Job? = null) {
        questionsGeneration++
        listOfNotNull(questionsJob, questionsPoll).filter { it != except }.forEach { it.cancel() }
        questionsJob = null
        questionsPoll = null
        view = view.copy(questionsCurrent = false, questionsBusy = false)
    }

    fun clear(except: Job?) {
        account++
        stopObservation(except)
        visibleConversation = null
        trackNativeTurn(null)
        val retired = answerJobs.values.toList()
        answerJobs.clear()
        retired.filter { it != except }.forEach { it.cancel() }
        view = QuestionView()
    }

    fun select(threadId: String?) {
        stopObservation()
        if (visibleConversation != threadId) visibleConversation = null
        trackNativeTurn(null)
        val pending = threadId?.let(storage::pendingAnswer)
        val answering = answerJobs[threadId]?.isActive == true
        view = QuestionView(
            questionDrafts = threadId?.let(storage::questionDrafts).orEmpty(),
            questionAnswerReceipts = threadId?.let(storage::acknowledgedAnswers).orEmpty(),
            answering = answering, pendingAnswer = pending != null,
            pendingAnswerQuestionId = pending?.request?.questionId, answerUncertain = pending?.uncertain == true,
            answerError = when {
                pending?.uncertain == true -> "Answer delivery is uncertain. Check the conversation on the PC before answering again."
                !answering && pending != null -> "The last answer needs confirmation. Retry checks the same operation."
                else -> null
            }
        )
    }

    suspend fun awaitRead() { questionsJob?.join() }

    fun startPolling() {
        questionsRetry.reset()
        if (context().isSubagent || !context().enabled) { view = view.copy(questions = null, questionsCurrent = false); return }
        val generation = questionsGeneration; val epoch = account
        questionsPoll = scope.launch {
            while (context().visible && context().enabled && context().threadId != null && generation == questionsGeneration && epoch == account) {
                loadQuestions(resetFailures = false); delay(5000)
            }
        }
    }
    fun refreshQuestions() = loadQuestions(resetFailures = true)
    fun onLiveUpdate() = loadQuestions(resetFailures = false)
    fun conversationVisible(threadId: String, visible: Boolean) {
        if (visible && context().threadId == threadId) {
            visibleConversation = threadId
            if (view.questions?.pendingNativeTurnId != null) loadQuestions(resetFailures = false)
        } else if (!visible && visibleConversation == threadId) {
            visibleConversation = null
        }
    }
    private fun trackNativeTurn(turn: String?) {
        if (pendingNativeTurn == turn) return
        pendingNativeTurn = turn
        nativeObservationSettled = false
        nativeObservationError = null
        nativeObservationRetry.reset()
    }
    fun openHistoryQuestion(questionId: String, turnId: String) {
        val id = context().threadId ?: return
        val page = view.questions?.takeIf { it.threadId == id } ?: return
        val question = page.questions.find { it.id == questionId && it.turnId == turnId && it.answer == null } ?: return
        // Explicitly reopening a skipped source question is different from
        // automatically resurrecting it after a refresh or process restart.
        storage.setSkippedQuestions(id, storage.skippedQuestions(id).filterNot { it.questionId == questionId && it.turnId == turnId })
        view = view.copy(skippedQuestionIds = skippedQuestionIds(id, page), requestedQuestionId = question.id)
        scheduleSave()
    }
    fun closeQuestion() {
        val questionId = view.requestedQuestionId
        if (questionId != null && context().recordedQuestionId == questionId) cancelRecordedDictation()
        view = view.copy(requestedQuestionId = null)
    }
    private fun loadQuestions(resetFailures: Boolean) {
        val target = context()
        val id = target.threadId ?: return
        if (resetFailures) {
            questionsRetry.reset()
            nativeObservationRetry.reset()
        }
        if (!target.visible || target.isSubagent || !target.enabled || questionsJob?.isActive == true || !questionsRetry.canRead(now())) return
        val epoch = account; val requestGeneration = questionsGeneration
        val current = view.questions?.takeIf { it.threadId == id }
        fun sameSelection() = epoch == account && requestGeneration == questionsGeneration &&
            context().let { it.selection == target.selection && it.threadId == id }
        suspend fun requireCurrent() {
            currentCoroutineContext().ensureActive()
            if (!sameSelection() || !context().visible || context().isSubagent || !context().enabled)
                throw CancellationException("Question observation changed.")
        }
        var fetched: QuestionPage? = null
        suspend fun read(retained: QuestionPage?): QuestionPage {
            val response = sessions.authorized {
                requireCurrent()
                this.questions(it, id, retained?.revision)
            }
            requireCurrent()
            val result = response.body ?: retained ?: throw ApiFailure(502, "Server returned no question snapshot.")
            require(result.threadId == id && result.schemaVersion == 1)
            fetched = response.body
            return result
        }
        questionsJob = scope.launch {
            view = view.copy(questionsBusy = true)
            try {
                var next = read(current)
                val turn = next.pendingNativeTurnId
                trackNativeTurn(turn)
                if (turn != null && visibleConversation == id && !nativeObservationSettled && nativeObservationRetry.canRead(now())) {
                    try {
                        val observed = sessions.authorized {
                            requireCurrent()
                            if (visibleConversation != id) false
                            else {
                                observeQuestions(it, id, turn)
                                true
                            }
                        }
                        requireCurrent()
                        nativeObservationSettled = observed
                        nativeObservationError = null
                    } catch (error: Exception) {
                        if (error is CancellationException || error is ApiFailure && error.status == 401) throw error
                        requireCurrent()
                        if (error is ApiFailure && error.status == 409 && error.code == "question_changed") {
                            nativeObservationSettled = true
                            nativeObservationError = null
                        } else {
                            nativeObservationRetry.failed(error, now())
                            nativeObservationError = error.message ?: "The pending question could not be opened."
                        }
                    }
                    if (nativeObservationSettled) {
                        next = read(retained = null)
                        trackNativeTurn(next.pendingNativeTurnId)
                    }
                }
                questionsRetry.reset()
                // A retained view may include locally acknowledged answers.
                // Notify only from the actual successful source page.
                fetched?.let(questionsObserved)
                val acknowledged = storage.acknowledgedAnswers(id)
                val displayed = next.copy(questions = next.questions.map { question ->
                    val answer = acknowledged.lastOrNull { it.questionId == question.id && it.turnId == question.turnId }
                    if (question.answer == null && answer != null) question.copy(answer = answer.answer) else question
                })
                view = view.copy(questions = displayed, questionsCurrent = true, questionsError = nativeObservationError, backgroundRetry = false,
                    skippedQuestionIds = skippedQuestionIds(id, displayed))
                questionsChanged()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!sameSelection()) return@launch
                if (error is ApiFailure && error.status == 401) revoked(error.message)
                else {
                    questionsRetry.failed(error, now())
                    // The separate Desktop executor cannot expose live questions.
                    // Keep polling and leave any retained question read-only.
                    val observationLimited = error is ApiFailure && error.status == 503 && error.retryable &&
                        error.code == "desktop_incompatible" && error.requiredAction == "adapt_pc_server"
                    view = view.copy(
                        questionsCurrent = false,
                        questionsError = if (observationLimited) null else error.message ?: "Questions could not be refreshed.",
                        backgroundRetry = !resetFailures && error.isTransientReadFailure()
                    )
                }
            } finally {
                if (sameSelection()) view = view.copy(questionsBusy = false)
            }
        }
    }
    fun questionDraft(questionId: String, value: String) {
        if (context().isSubagent) return
        val id = context().threadId ?: return
        if (questionId in view.skippedQuestionIds || storage.pendingAnswer(id) != null) return
        val question = view.questions?.takeIf { it.threadId == id }?.questions?.find { it.id == questionId && it.answer == null } ?: return
        if (question.choicesOnly && value !in question.options) return
        val drafts = (storage.questionDrafts(id) - questionId) + (questionId to value.take(4000))
        storage.setQuestionDrafts(id, drafts); view = view.copy(questionDrafts = drafts); scheduleSave()
    }
    private fun skippedQuestionIds(id: String, page: QuestionPage): Set<String> {
        val skipped = storage.skippedQuestions(id).toSet()
        return page.questions.filter { SkippedQuestion(it.id, it.turnId) in skipped }.map { it.id }.toSet()
    }
    fun skipQuestion(questionId: String): Boolean {
        val reading = context()
        val id = reading.threadId ?: return false
        // A callback captured before recording began can outlive disabled UI.
        // Stop/transcription must not turn that callback into a local dismissal.
        if (reading.recordedQuestionId == questionId || storage.pendingAnswer(id) != null) return false
        val page = view.questions?.takeIf { it.threadId == id } ?: return false
        val question = page.questions.find { it.id == questionId && it.answer == null } ?: return false
        val skipped = (storage.skippedQuestions(id) + SkippedQuestion(question.id, question.turnId)).distinct().takeLast(64)
        storage.setSkippedQuestions(id, skipped)
        cancelQuestionDictation(questionId)
        view = view.copy(skippedQuestionIds = skippedQuestionIds(id, page))
        scheduleSave()
        return true
    }
    fun answerQuestion(questionId: String, answer: String) {
        if (context().isSubagent || questionId in view.skippedQuestionIds || context().dictating != null) return
        val id = context().threadId ?: return
        if (storage.pendingAnswer(id) != null) { view = view.copy(answerError = "Confirm the previous answer before starting another one."); return }
        val page = view.questions?.takeIf { it.threadId == id }
        if (!view.questionsCurrent || page?.canAnswer != true) { view = view.copy(answerError = page?.unavailableReason ?: "Refresh the questions before answering."); return }
        val question = page.questions.find { it.id == questionId && it.answer == null } ?: run { view = view.copy(answerError = "This question is no longer awaiting an answer."); return }
        if (question.choicesOnly && answer !in question.options) return
        if (answer.isBlank() || answer.length > 4000) { view = view.copy(answerError = "Enter an answer of up to 4,000 characters."); return }
        if (storage.pendingAnswerCount >= 20) { view = view.copy(answerError = "Review pending answers in other conversations first."); return }
        questionDraft(questionId, answer)
        dispatchAnswer(id, PendingAnswer(AnswerRequest(UUID.randomUUID().toString(), questionId, question.turnId, answer)))
    }
    fun retryAnswer() {
        if (context().isSubagent) return
        val id = context().threadId ?: return; val pending = storage.pendingAnswer(id) ?: return
        if (pending.uncertain) { view = view.copy(answerError = "Check the conversation on the PC and confirm the answer outcome before trying again."); return }
        dispatchAnswer(id, pending)
    }
    private fun dispatchAnswer(id: String, pending: PendingAnswer) {
        if (answerJobs[id]?.isActive == true) return
        if (!context().enabled) { view = view.copy(answerError = "Update the PC backend to answer questions."); return }
        val epoch = account; val request = pending.request
        storage.setPendingAnswer(id, pending)
        view = view.copy(answering = true, pendingAnswer = true, pendingAnswerQuestionId = request.questionId, answerUncertain = false, answerError = null)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                persistLatest()
                if (epoch != account) return@launch
                val result = sessions.authorized { this.answer(it, id, request) }
                if (epoch != account) return@launch
                require(result.operationId == request.operationId && result.action == "answer" && result.status in setOf("accepted", "uncertain")) { "The PC returned an unrecognized answer acknowledgement." }
                if (result.status == "uncertain") {
                    storage.setPendingAnswer(id, pending.copy(uncertain = true))
                    if (context().threadId == id) view = view.copy(answerError = "Answer delivery is uncertain. Check the conversation on the PC before answering again.")
                } else {
                    val drafts = storage.questionDrafts(id).let { if (it[request.questionId] == request.answer) it - request.questionId else it }
                    val acknowledged = (storage.acknowledgedAnswers(id).filterNot { it.questionId == request.questionId && it.turnId == request.turnId } + AcknowledgedAnswer(request.questionId, request.turnId, request.answer)).takeLast(12)
                    storage.acceptAnswer(id, drafts, acknowledged)
                    answerAccepted(id, request.questionId, request.turnId)
                    if (context().threadId == id) {
                        view = view.copy(answerError = null, questionDrafts = drafts, questionAnswerReceipts = acknowledged,
                            questions = view.questions?.let { page -> page.copy(questions = page.questions.map { if (it.id == request.questionId && it.turnId == request.turnId) it.copy(answer = request.answer) else it }) })
                        if (context().visible) {
                            refreshQuestions()
                            // A follow-up read failure cannot turn an accepted
                            // answer into uncertain delivery or requeue it.
                            scope.launch {
                                if (epoch == account && context().threadId == id && context().visible) try { refreshHistory() }
                                catch (error: Exception) { if (error is CancellationException) throw error }
                            }
                        }
                    }
                }
                persistLatest()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (epoch != account) return@launch
                if (error is ApiFailure && error.status == 401) { revoked(error.message); return@launch }
                if (error is ApiFailure) {
                    val refused = error.code in setOf("invalid_answer", "question_unavailable", "question_changed", "question_already_answered", "desktop_owner_unavailable", "command_rejected", "subagent_read_only", "not_supported", "operation_storage_full") || (error.status in 400..499 && error.status !in setOf(409, 429))
                    if (refused) storage.setPendingAnswer(id, null)
                    else if (error.status == 409) storage.setPendingAnswer(id, pending.copy(uncertain = true))
                    try { persistLatest() } catch (failure: Exception) {
                        if (failure is CancellationException) throw failure
                        if (epoch == account) storageFailed()
                    }
                }
                if (epoch == account && context().threadId == id) view = view.copy(answerError = error.message ?: "The answer could not be confirmed. Retry checks the same operation.")
            } finally {
                if (answerJobs[id] === kotlinx.coroutines.currentCoroutineContext()[Job]) {
                    answerJobs.remove(id)
                    if (epoch == account && context().threadId == id) {
                        val remaining = storage.pendingAnswer(id)
                        view = view.copy(answering = false, pendingAnswer = remaining != null, pendingAnswerQuestionId = remaining?.request?.questionId, answerUncertain = remaining?.uncertain == true)
                    }
                }
            }
        }
        answerJobs[id] = job
        job.start()
    }
    fun confirmAnswerReviewed() {
        val id = context().threadId ?: return
        if (storage.pendingAnswer(id)?.uncertain != true || answerJobs[id]?.isActive == true) return
        storage.setPendingAnswer(id, null)
        view = view.copy(pendingAnswer = false, pendingAnswerQuestionId = null, answerUncertain = false, answerError = null); scheduleSave()
    }
}
