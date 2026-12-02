package dev.codex.mobile

/** Public owner coordinates only. UI callbacks never receive access/refresh credentials. */
internal data class UiConnection(val origin: String, val serverId: String?, val accountEpoch: String?)

internal fun ScreenState.uiConnection() = UiConnection(serverUrl, session?.serverId, session?.accountEpoch)

internal data class DictationEditorTarget(val itemId: String, val contextId: String)

internal data class DictationUiState(
    val connection: UiConnection,
    val selectedId: String?,
    val queueEdit: DictationEditorTarget?,
    val recordedTarget: DictationTarget?,
    val available: Boolean,
)

internal fun ScreenState.dictationUi() = DictationUiState(uiConnection(), selectedId,
    queueEdit?.let { DictationEditorTarget(it.itemId, it.contextId) }, recordedDictation?.target,
    session != null)

internal interface RecordedDictationCommands {
    fun startMainDictation()
    fun startQuestionDictation(questionId: String, turnId: String)
    fun cancelRecordedDictation()
    fun finishRecordedDictation()
    fun sendRecordedDictation()
    fun retryRecordedDictation()
    fun recordedDictationError(message: String, questionId: String? = null, turnId: String? = null,
        queueItemId: String? = null, queueEditContextId: String? = null)
    fun recordedDictationFailure(problem: DictationProblem, message: String, questionId: String? = null, turnId: String? = null,
        queueItemId: String? = null, queueEditContextId: String? = null) =
        recordedDictationError(message, questionId, turnId, queueItemId, queueEditContextId)
}

internal interface DictationUiActions : RecordedDictationCommands {
    /** Read at permission/disposal time, including before another composition is applied. */
    fun currentDictationUi(): DictationUiState
}

internal class ControllerDictationUiActions(private val controller: MobileController) : DictationUiActions {
    override fun currentDictationUi() = controller.state.value.dictationUi()
    override fun startMainDictation() { controller.startMainDictation() }
    override fun startQuestionDictation(questionId: String, turnId: String) { controller.startQuestionDictation(questionId, turnId) }
    override fun cancelRecordedDictation() { controller.cancelRecordedDictation() }
    override fun finishRecordedDictation() { controller.finishRecordedDictation() }
    override fun sendRecordedDictation() { controller.sendRecordedDictation() }
    override fun retryRecordedDictation() { controller.retryRecordedDictation() }
    override fun recordedDictationError(message: String, questionId: String?, turnId: String?, queueItemId: String?, queueEditContextId: String?) {
        controller.recordedDictationError(message, questionId, turnId, queueItemId, queueEditContextId)
    }
    override fun recordedDictationFailure(problem: DictationProblem, message: String, questionId: String?, turnId: String?, queueItemId: String?, queueEditContextId: String?) {
        controller.recordedDictationFailure(problem, message, questionId, turnId, queueItemId, queueEditContextId)
    }
}
