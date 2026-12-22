package dev.codex.mobile

import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

internal data class DictationContext(val threadId: String?, val visible: Boolean, val paired: Boolean,
    val isSubagent: Boolean, val capabilities: Capabilities?, val commandPending: Boolean,
    val draft: String, val goalText: String?, val queueEdit: QueueEditState?, val queueEditError: String?,
    val questions: QuestionPage?, val questionsCurrent: Boolean, val questionDrafts: Map<String, String>,
    val skippedQuestions: Set<String>, val answerPending: Boolean)
internal data class DictationObservation(val recorded: RecordedDictationState? = null,
    val mainActive: Boolean = false, val mainPreview: String = "", val questionId: String? = null,
    val questionPreview: String = "", val questionError: String? = null)

/** Owns capture/transcription and text targets; the physical microphone gate spans connections. */
internal class DictationCoordinator(
    private val sessions: AuthorizedSession,
    private val scope: CoroutineScope,
    private val captureFactory: () -> PcmCapture,
    private val context: () -> DictationContext,
    private val insert: (DictationTarget, String) -> Unit,
    private val send: () -> Unit,
    private val mainError: (String?) -> Unit,
    private val revoked: suspend (String?) -> Unit,
    private val changed: (DictationObservation) -> Unit,
    private val startRecordingService: suspend (() -> Unit) -> AutoCloseable? = { null },
    private val resolveTranscription: (suspend () -> DictationTranscriber)? = null,
    private val prepareCapture: suspend () -> Unit = {}
) {
    private class Audio(val operationId: String, val pcm: PcmRecording) {
        val parts = mutableMapOf<Int, String>()
        var transcript: String? = null
        var route: DictationTranscriber? = null
    }
    private class Attempt(val target: DictationTarget) {
        var capture: PcmCapture? = null; var captureJob: Job? = null; var transcriptionJob: Job? = null
        var audio: Audio? = null; var finishRequested = false; var sendRequested = false
    }
    private data class LegacyAnswer(val target: DictationTarget, val owner: Any)
    private val microphone = Mutex()
    private var owner = Any()
    private var attempt: Attempt? = null
    private var mainTarget: Pair<String, Any>? = null
    private var questionTarget: LegacyAnswer? = null
    private val mutable = MutableStateFlow(DictationObservation())
    val state = mutable.asStateFlow()
    private var view: DictationObservation
        get() = mutable.value
        set(value) { mutable.value = value; changed(value) }
    private fun display(recording: RecordedDictationState?) {
        view = view.copy(recorded = recording, mainActive = recording != null && recording.target.questionId == null,
            mainPreview = "", questionId = recording?.target?.questionId, questionPreview = "")
    }
    fun targetExists(target: DictationTarget): Boolean {
        val reading = context()
        if (!reading.paired || reading.isSubagent || reading.threadId != target.threadId) return false
        if (target.queueItemId != null) {
            val edit = reading.queueEdit ?: return false
            return target.questionId == null && edit.threadId == target.threadId && edit.itemId == target.queueItemId && edit.contextId == target.queueEditContextId && !reading.commandPending
        }
        if (target.questionId == null) return reading.queueEdit == null && !reading.commandPending
        return !reading.answerPending && target.questionId !in reading.skippedQuestions && reading.questions?.questions?.any {
            it.id == target.questionId && it.turnId == target.turnId && it.answer == null && !it.choicesOnly
        } == true
    }
    private fun current(expected: Attempt) = attempt === expected && view.recorded?.target == expected.target && targetExists(expected.target)
    fun startMain() { context().let { it.threadId?.let { id -> start(DictationTarget(id, queueItemId = it.queueEdit?.itemId, queueEditContextId = it.queueEdit?.contextId)) } } }
    fun startQuestion(questionId: String, turnId: String) { context().threadId?.let { start(DictationTarget(it, questionId, turnId)) } }
    private fun start(target: DictationTarget) {
        val reading = context()
        if (!canStart(target, reading)) return
        if (resolveTranscription == null && reading.capabilities?.dictation != true) {
            val message = "Update the PC backend to use recorded dictation. Your draft has been kept."
            if (target.questionId == null) mainError(message) else questionError(target.questionId, message)
            return
        }
        if (target.questionId != null && (!reading.questionsCurrent || reading.questions?.canAnswer != true)) return
        val next = Attempt(target); attempt = next; display(RecordedDictationState(target, "starting"))
        if (target.questionId == null) mainError(null) else view = view.copy(questionError = null)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            var device: PcmCapture? = null
            try {
                prepareCapture()
                if (!current(next)) return@launch
                if (!context().visible) {
                    cancel(currentCoroutineContext()[Job])
                    return@launch
                }
                val pcm = microphone.withLock {
                    if (!current(next)) throw CancellationException()
                    val capture = captureFactory(); device = capture; next.capture = capture
                    startRecordingService {
                        if (attempt === next) {
                            if (current(next)) finish(allowShortCapture = true) else cancel()
                        }
                    }.use {
                        if (!current(next)) throw CancellationException()
                        capture.capture { duration, level -> scope.launch {
                            if (current(next) && view.recorded?.phase in setOf("starting", "recording"))
                                display(view.recorded!!.copy(phase = "recording", durationMs = duration.coerceAtLeast(0), level = level.coerceIn(0f, 1f)))
                        } }
                    }
                }
                if (!current(next)) { pcm.close(); return@launch }
                next.capture = null; next.audio = Audio(UUID.randomUUID().toString(), pcm)
                display(view.recorded!!.copy(phase = "recorded", durationMs = pcm.durationMs, level = 0f, stoppedForSilence = pcm.stoppedForSilence))
                if (next.finishRequested) transcribe(next)
            } catch (failure: Exception) {
                if (failure is CancellationException) throw failure
                if (current(next)) {
                    next.sendRequested = false; next.audio?.pcm?.close(); next.audio = null
                    display(view.recorded!!.copy(phase = "error", level = 0f, error = failure.message ?: "The microphone could not record audio. Your draft has been kept.", canRetry = false, problem = captureProblem(failure)))
                }
            } finally {
                if (next.capture === device) next.capture = null
                if (next.captureJob == currentCoroutineContext()[Job]) next.captureJob = null
            }
        }
        next.captureJob = job; job.start()
    }
    private fun canStart(target: DictationTarget, reading: DictationContext) =
        reading.visible && view.recorded == null && targetExists(target) && (target.queueItemId == null || reading.queueEditError == null)

    fun finish(sendAfter: Boolean = false, allowShortCapture: Boolean = false) {
        val recording = view.recorded ?: return; val active = attempt ?: return
        if (sendAfter && (recording.target.questionId != null || recording.target.queueItemId != null)) return
        if (!allowShortCapture && recording.durationMs < 250) return
        when (recording.phase) {
            "starting", "recording" -> {
                if (active.finishRequested) return
                active.sendRequested = sendAfter; active.finishRequested = true
                display(recording.copy(phase = "finishing", level = 0f)); active.capture?.finish()
            }
            "recorded" -> { active.sendRequested = sendAfter; transcribe(active) }
        }
    }
    fun cancel(except: Job? = null) {
        val retired = attempt; attempt = null
        retired?.capture?.cancel(); retired?.capture = null
        listOfNotNull(retired?.captureJob, retired?.transcriptionJob).filter { it != except }.forEach { it.cancel() }
        retired?.audio?.pcm?.close(); retired?.audio = null
        if (view.recorded != null) display(null)
    }
    fun clear(except: Job? = null) {
        owner = Any(); cancel(except); mainTarget = null; questionTarget = null; view = DictationObservation()
    }
    fun background() {
        attempt?.sendRequested = false
        resetLegacy()
    }
    fun resetLegacy(clearError: Boolean = false) {
        mainTarget = null; questionTarget = null
        val recorded = view.recorded
        view = view.copy(mainActive = recorded != null && recorded.target.questionId == null, mainPreview = "",
            questionId = recorded?.target?.questionId, questionPreview = "", questionError = if (clearError) null else view.questionError)
    }
    fun resetMainLegacy() { mainTarget = null; view = view.copy(mainActive = false, mainPreview = "") }
    fun retry() {
        val active = attempt ?: return; active.sendRequested = false
        if (view.recorded?.phase == "error" && view.recorded?.canRetry == true) transcribe(active)
    }
    fun recordingError(message: String, questionId: String?, turnId: String?, queueItemId: String?, queueEditContextId: String?, problem: DictationProblem? = null) {
        val reading = context()
        val id = reading.threadId ?: return; val target = DictationTarget(id, questionId, turnId, queueItemId, queueEditContextId)
        if (!canStart(target, reading)) return
        attempt = Attempt(target); display(RecordedDictationState(target, "error", error = message, problem = problem))
    }
    private fun transcribe(active: Attempt) {
        val recording = view.recorded ?: return; val audio = active.audio ?: return
        if (!current(active) || active.transcriptionJob?.isActive == true) return
        audio.transcript?.let { insertTranscript(active, recording, it); return }
        display(recording.copy(phase = "transcribing", level = 0f, error = null, canRetry = false, canEditDraft = false, problem = null))
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val route = audio.route ?: (resolveTranscription?.invoke() ?: DictationTranscriber { id, wav ->
                    sessions.authorized { transcribe(it, id, wav) }
                }).also { audio.route = it }
                val text = StringBuilder()
                for (index in 0 until audio.pcm.partCount) {
                    if (!current(active)) return@launch
                    val part = audio.parts[index] ?: run {
                        val id = if (audio.pcm.partCount == 1) audio.operationId else UUID.nameUUIDFromBytes("${audio.operationId}:$index".toByteArray(Charsets.UTF_8)).toString()
                        val wav = audio.pcm.readWavPart(index)
                        if (!current(active)) return@launch
                        val result = route.transcribe(id, wav)
                        if (!current(active)) return@launch
                        dictationValidationRequire(result.operationId == id && result.text.toByteArray(Charsets.UTF_8).size <= 16 * 1024, DictationProblemKind.InvalidResponse) { "The dictation source returned an invalid response." }
                        result.text.trim().also { audio.parts[index] = it }
                    }
                    if (part.isNotBlank()) { if (text.isNotEmpty()) text.append(' '); text.append(part) }
                    dictationValidationRequire(text.toString().toByteArray(Charsets.UTF_8).size <= 256 * 1024, DictationProblemKind.TranscriptTooLarge) { "The transcript is too large for a chat draft. Your original draft has been kept." }
                }
                if (text.isBlank()) {
                    active.sendRequested = false; audio.pcm.close(); active.audio = null
                    display(recording.copy(phase = "error", level = 0f, error = "No speech was recognized. Record again when you are ready.", canRetry = false, problem = DictationProblem(DictationProblemKind.NoSpeech)))
                } else { audio.transcript = text.toString(); insertTranscript(active, recording, text.toString()) }
            } catch (failure: Exception) {
                if (failure is CancellationException) throw failure
                if (!current(active)) return@launch
                active.sendRequested = false
                if (failure is ApiFailure && failure.status == 401) { revoked(failure.message); return@launch }
                val retryable = when (failure) {
                    is DictationRouteFailure -> failure.retryable
                    is DictationProviderFailure -> failure.retryable
                    is ApiFailure -> failure.retryable || failure.status == 0 || failure.status == 429
                    else -> false
                }
                display(recording.copy(phase = "error", level = 0f, error = failure.message ?: "Transcription failed. Your draft has been kept.", canRetry = retryable, problem = transcriptionProblem(failure)))
            } finally {
                if (active.transcriptionJob == currentCoroutineContext()[Job]) active.transcriptionJob = null
                if (attempt !== active) audio.pcm.close()
            }
        }
        active.transcriptionJob = job; job.start()
    }
    private fun insertTranscript(active: Attempt, recording: RecordedDictationState, transcript: String) {
        if (!current(active)) return
        val target = active.target; val reading = context()
        val combined = if (target.questionId == null) listOf((if (target.queueItemId != null) reading.queueEdit!!.text else reading.goalText ?: reading.draft).trimEnd(), transcript.trim()).filter { it.isNotEmpty() }.joinToString(" ")
            else combinedAnswer(target.questionId, target.turnId!!, transcript) ?: return
        val limit = if (target.questionId == null) 16_000 else 4_000
        if (combined.length > limit || target.questionId == null && target.queueItemId == null && reading.goalText != null && combined.toByteArray().size > 16000) {
            active.sendRequested = false
            display(recording.copy(phase = "error", level = 0f,
                error = "The ${if (target.questionId == null) "draft" else "answer"} would exceed its $limit-character limit. Shorten your text, then retry to insert the saved transcript. Your original text is unchanged.", canRetry = true, canEditDraft = true,
                problem = DictationProblem(DictationProblemKind.InsertionLimit, limit, target.questionId != null)))
            return
        }
        val requestedSend = active.sendRequested && target.questionId == null && target.queueItemId == null
        active.sendRequested = false; active.audio?.pcm?.close(); active.audio = null; attempt = null; display(null)
        insert(target, combined); if (requestedSend) send()
    }
    fun dictating(active: Boolean) {
        val reading = context(); if (active && reading.isSubagent) return
        if (active) mainTarget = (reading.threadId ?: return) to owner
        view = view.copy(mainActive = active, mainPreview = "")
    }
    fun preview(value: String) { if (view.mainActive) view = view.copy(mainPreview = value.take(16_000)) }
    fun append(value: String) {
        val target = mainTarget; mainTarget = null; view = view.copy(mainActive = false, mainPreview = "")
        val reading = context(); if (target != (reading.threadId to owner)) return
        if (value.isNotBlank()) insert(DictationTarget(reading.threadId!!), listOf((reading.goalText ?: reading.draft).trimEnd(), value.trim()).filter { it.isNotEmpty() }.joinToString(" "))
    }
    private fun validQuestion(target: LegacyAnswer) = target.owner === owner && context().visible && targetExists(target.target)
    fun validateQuestion() { questionTarget?.let { if (!validQuestion(it)) cancelQuestion(it.target.questionId!!) } }
    fun questionDictating(questionId: String, active: Boolean) {
        if (active) {
            val reading = context(); val id = reading.threadId ?: return
            val question = reading.questions?.questions?.find { it.id == questionId && it.answer == null } ?: return
            val target = LegacyAnswer(DictationTarget(id, question.id, question.turnId), owner)
            if (!validQuestion(target)) return; questionTarget = target
        } else if (questionTarget?.target?.questionId != questionId) return
        view = view.copy(questionId = questionId.takeIf { active }, questionPreview = "", questionError = null)
    }
    fun questionPreview(questionId: String, value: String) {
        val target = questionTarget ?: return
        if (target.target.questionId == questionId && view.questionId == questionId && validQuestion(target)) view = view.copy(questionPreview = value.take(4000))
    }
    fun appendQuestion(questionId: String, value: String) {
        val target = questionTarget?.takeIf { it.target.questionId == questionId } ?: return
        val valid = validQuestion(target); cancelQuestion(questionId)
        if (!valid || value.isBlank()) return
        combinedAnswer(questionId, target.target.turnId!!, value)?.let { insert(target.target, it) }
    }
    private fun combinedAnswer(questionId: String, turnId: String, value: String): String? {
        val reading = context(); val question = reading.questions?.questions?.find {
            it.id == questionId && it.turnId == turnId && it.answer == null && !it.choicesOnly
        } ?: return null
        val draft = reading.questionDrafts[questionId].orEmpty()
        val option = question.options.sortedByDescending { it.length }.find { draft == it || draft.startsWith("$it\n\n") }
        val freeform = if (option != null) draft.removePrefix(option).removePrefix("\n\n") else draft
        val answer = listOf(freeform.trimEnd(), value.trim()).filter { it.isNotBlank() }.joinToString(" ")
        return listOfNotNull(option, answer).joinToString("\n\n")
    }
    fun questionError(questionId: String, message: String?) {
        val reading = context()
        if (reading.questions?.questions?.none { it.id == questionId && it.answer == null } != false || questionId in reading.skippedQuestions) return
        if (questionTarget != null && questionTarget?.target?.questionId != questionId) return
        cancelQuestion(questionId); view = view.copy(questionError = message)
    }
    fun cancelQuestion(questionId: String) {
        if (questionTarget?.target?.questionId == questionId) questionTarget = null
        if (view.questionId == questionId || view.questionId == null) view = view.copy(questionId = null, questionPreview = "")
    }
}
