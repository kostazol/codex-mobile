package dev.codex.mobile

internal data class ComposerSettingsUiState(
    val selectedId: String?, val queueEdit: QueueEditState?, val composer: ComposerOptions?,
    val composerBusy: Boolean, val composerError: String?, val composerErrorIsLoad: Boolean, val composerHandoffWaiting: Boolean,
    val settingsBusy: Boolean, val selectedModel: String?, val selectedEffort: String?,
    val selectedPermission: String?, val sessionConnect: Boolean, val recording: Boolean,
    val newDraft: Boolean = false,
) {
    val offersDesktopHandoff get() = sessionConnect && composer.offersDesktopHandoff
}

internal data class ComposerUiState(
    val settings: ComposerSettingsUiState, val queueUi: QueueUiState, val goal: GoalUiState,
    val dictation: DictationUiState, val draft: String, val attachments: List<DraftAttachment>,
    val selectedPluginIds: List<String>, val sending: Boolean, val pendingSend: Boolean,
    val pendingStop: Boolean, val commandUncertain: Boolean, val isSubagent: Boolean,
    val recordedDictation: RecordedDictationState?, val pendingCommand: PendingCommand?,
    val continuation: InterruptedContinuationUiState? = null, val continuingInterruptedTurn: Boolean = false,
    val prediction: ComposerPredictionOffer? = null,
    val predictionTarget: ComposerPredictionTarget? = null,
    val predictionBusy: Boolean = false,
    val predictionUnavailable: Boolean = false,
    val predictionSendBlock: ComposerPredictionSendBlock? = null,
) {
    val predictionCanSend get() = prediction != null && predictionSendBlock == null
    val selectedId get() = settings.selectedId
    val connection get() = dictation.connection
    val continueAction get() = continuation?.takeIf {
        queueUi.queueEdit == null && goal.goalEditor == null && draft.isBlank() && attachments.isEmpty() && !pendingSend && !pendingStop
    }
}

internal fun ScreenState.composerUi(predictionsVisible: Boolean = true): ComposerUiState {
    val queueState = queueUi()
    val predictionTarget = if (predictionsVisible) composerPredictionTarget(manual = true) else null
    val panel = composerPredictionPanel?.takeIf { it.target == predictionTarget }
    val prediction = (panel as? ComposerPredictionPanelState.Offered)?.prediction
    // The independent draft can have an unsent override. A native waiting row
    // instead uses the chat's next-turn settings when it has no pair of its own.
    val queuedPair = queueEdit?.item?.message?.let { row ->
        if (row.model != null || row.effort != null) SavedDesktopComposerSettings(row.model, row.effort)
        else composer?.let { chatModel(it) } ?: SavedDesktopComposerSettings()
    }
    return ComposerUiState(ComposerSettingsUiState(selectedId, queueEdit, composer, composerBusy,
        composerError, composerErrorIsLoad, composerHandoffWaiting, settingsBusy,
        if (queuedPair != null) queuedPair.model else selectedModel, if (queuedPair != null) queuedPair.effort else selectedEffort, selectedPermission,
        session?.capabilities?.sessionConnect == true, recordedDictation != null), queueState, queueState.goal, dictationUi(), draft,
        attachments, selectedPluginIds, sending, pendingSend, pendingStop, commandUncertain, isSubagent, recordedDictation,
        pendingCommand, interruptedContinuationUi(), continuingInterruptedTurn,
        prediction = prediction, predictionTarget = predictionTarget,
        predictionBusy = panel is ComposerPredictionPanelState.Loading, predictionUnavailable = panel is ComposerPredictionPanelState.Unavailable,
        predictionSendBlock = prediction?.let { composerPredictionSendBlock(it) })
}

internal interface ComposerSettingsUiActions {
    fun connectComposer()
    fun refreshComposer()
    fun model(id: String)
    fun effort(value: String)
    fun permission(value: String?)
    fun changeSpeed(tier: String?)
}

internal interface ComposerUiActions : ComposerSettingsUiActions {
    val goalActions: GoalUiActions
    val queueActions: QueueUiActions
    val dictationUiActions: DictationUiActions
    fun connectDesktopHandoff()
    fun draft(value: String)
    fun acceptPrediction(prediction: ComposerPredictionOffer, text: String): Boolean = false
    fun sendPrediction(prediction: ComposerPredictionOffer): Boolean = false
    fun choosePredictionModel(prediction: ComposerPredictionOffer, id: String): Boolean = false
    fun choosePredictionEffort(prediction: ComposerPredictionOffer, effort: String): Boolean = false
    fun requestPrediction(target: ComposerPredictionTarget) {}
    fun dismissPrediction(target: ComposerPredictionTarget) {}
    fun dismissPrediction(prediction: ComposerPredictionOffer) {}
    fun attach(source: AttachmentSource)
    suspend fun previewAttachment(threadId: String, attachmentId: String): DraftPreviewContent?
    fun attachAll(sources: List<AttachmentSource>) { sources.forEach(::attach) }
    fun composerError(message: String?)
    fun togglePlugin(id: String)
    fun retryAttachment(localId: String)
    fun removeAttachment(attachmentId: String)
    fun send()
    fun sendNow()
    fun stop()
    fun continueInterruptedTurn(owner: HistoryThreadOwner, turnId: String): Boolean
    fun retryCommand(threadId: String?, pending: PendingCommand?): Boolean
    fun confirmDeliveryReviewed(threadId: String?, pending: PendingCommand)
}

internal class ControllerComposerUiActions(private val controller: MobileController) : ComposerUiActions {
    override val goalActions get() = controller.goalUiActions
    override val queueActions get() = controller.queueUiActions
    override val dictationUiActions get() = controller.dictationUiActions
    override fun connectComposer() { controller.connectComposer() }
    override fun connectDesktopHandoff() { controller.connectDesktopHandoff() }
    override fun refreshComposer() { controller.refreshComposer() }
    override fun model(id: String) { controller.model(id) }
    override fun effort(value: String) { controller.effort(value) }
    override fun permission(value: String?) { controller.permission(value) }
    override fun changeSpeed(tier: String?) { controller.changeSpeed(tier) }
    override fun draft(value: String) { controller.draft(value) }
    override fun acceptPrediction(prediction: ComposerPredictionOffer, text: String) = controller.acceptComposerPrediction(prediction, text)
    override fun sendPrediction(prediction: ComposerPredictionOffer) = controller.sendComposerPrediction(prediction)
    override fun choosePredictionModel(prediction: ComposerPredictionOffer, id: String) = controller.chooseComposerPredictionModel(prediction, id)
    override fun choosePredictionEffort(prediction: ComposerPredictionOffer, effort: String) = controller.chooseComposerPredictionEffort(prediction, effort)
    override fun requestPrediction(target: ComposerPredictionTarget) = controller.requestComposerPrediction(target)
    override fun dismissPrediction(target: ComposerPredictionTarget) = controller.dismissComposerPrediction(target)
    override fun dismissPrediction(prediction: ComposerPredictionOffer) = controller.dismissComposerPrediction(prediction)
    override fun attach(source: AttachmentSource) { controller.attach(source) }
    override suspend fun previewAttachment(threadId: String, attachmentId: String) = controller.previewDraftAttachment(threadId, attachmentId)
    override fun composerError(message: String?) { controller.composerError(message) }
    override fun togglePlugin(id: String) { controller.togglePlugin(id) }
    override fun retryAttachment(localId: String) { controller.retryAttachment(localId) }
    override fun removeAttachment(attachmentId: String) { controller.removeAttachment(attachmentId) }
    override fun send() { controller.send() }
    override fun sendNow() { controller.sendNow() }
    override fun stop() { controller.stop() }
    override fun continueInterruptedTurn(owner: HistoryThreadOwner, turnId: String) = controller.continueInterruptedTurn(owner, turnId)
    override fun retryCommand(threadId: String?, pending: PendingCommand?) = controller.retryCommand(threadId, pending)
    override fun confirmDeliveryReviewed(threadId: String?, pending: PendingCommand) { controller.confirmDeliveryReviewed(threadId, pending) }
}
