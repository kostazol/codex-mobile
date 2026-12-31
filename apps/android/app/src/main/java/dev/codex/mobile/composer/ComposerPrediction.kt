package dev.codex.mobile

import kotlinx.serialization.Serializable

@Serializable data class ComposerPredictionSettings(val model: String, val effort: String) {
    internal fun isValid(): Boolean = listOf(model, effort).all { value ->
        value.length in 1..200 && value.none { it.isWhitespace() || it.isISOControl() || it == '\uFFFD' }
    }
}

@Serializable data class ComposerPrediction(
    val turnId: String,
    val text: String? = null,
    val settings: ComposerPredictionSettings? = null,
)

internal data class ComposerPredictionTarget(val owner: HistoryThreadOwner, val turnId: String)

class ComposerPredictionOffer internal constructor(
    internal val target: ComposerPredictionTarget,
    val text: String,
    val settings: ComposerPredictionSettings? = null,
)

internal fun ComposerPredictionOffer.displaySettings(model: String?, effort: String?): SavedDesktopComposerSettings =
    settings?.let { SavedDesktopComposerSettings(it.model, it.effort) }
        ?: SavedDesktopComposerSettings(model, effort)

sealed class ComposerPredictionPanelState {
    internal abstract val target: ComposerPredictionTarget

    internal data class Offered(val prediction: ComposerPredictionOffer) : ComposerPredictionPanelState() {
        override val target get() = prediction.target
    }
    internal data class Loading(override val target: ComposerPredictionTarget) : ComposerPredictionPanelState()
    internal data class Unavailable(override val target: ComposerPredictionTarget) : ComposerPredictionPanelState()
}

internal data class ComposerPredictionActivity(val turnId: String?, val phase: String)

@ConsistentCopyVisibility
data class PendingPushPrediction internal constructor(val eventId: String, val expiresAt: Long)

internal enum class ComposerPredictionSendBlock {
    PreviousSettingsUnavailable,
    ModelUnavailable,
    DesktopOwner,
    ChatBusy,
    ConnectionUnavailable,
    Loading,
}

internal fun ScreenState.canSendComposerPrediction(prediction: ComposerPredictionOffer): Boolean =
    composerPredictionSendBlock(prediction) == null

internal fun ScreenState.composerPredictionSendBlock(prediction: ComposerPredictionOffer): ComposerPredictionSendBlock? {
    val settings = prediction.settings
    val options = composer
    return when {
        (composerPredictionPanel as? ComposerPredictionPanelState.Offered)?.prediction !== prediction ||
            composerPredictionTarget(manual = true) != prediction.target ||
            queueMutating || pendingQueueMutation || queueMutationUncertain ||
            answering || pendingAnswer || answerUncertain || goalBusy || goalPending -> ComposerPredictionSendBlock.ChatBusy
        settings == null -> ComposerPredictionSendBlock.PreviousSettingsUnavailable
        composerBusy -> ComposerPredictionSendBlock.Loading
        options == null || session?.capabilities?.commands != true || composerErrorIsLoad -> ComposerPredictionSendBlock.ConnectionUnavailable
        options.queueOnly -> ComposerPredictionSendBlock.DesktopOwner
        !options.canSend -> ComposerPredictionSendBlock.ConnectionUnavailable
        options.models.none { it.id == settings.model && settings.effort in it.efforts } -> ComposerPredictionSendBlock.ModelUnavailable
        else -> null
    }
}

internal fun ScreenState.currentComposerPredictionActivity() =
    activity?.takeIf { activityCurrent && it.threadId == selectedId }

internal fun ScreenState.composerPredictionTarget(manual: Boolean = false): ComposerPredictionTarget? {
    val threadId = selectedId ?: return null
    if (session?.capabilities?.composerPredictions != true || isSubagent || retainedHistory || historyError != null ||
        draft.isNotEmpty() || attachments.isNotEmpty() || selectedPluginIds.isNotEmpty() ||
        queueEdit != null || goalEditor != null || messageEdit != null || recordedDictation != null || dictating ||
        sending || pendingSend || pendingStop || commandUncertain || settingsBusy || continuingInterruptedTurn) return null

    val observed = currentComposerPredictionActivity()?.takeIf {
        (it.phase == "idle" || manual && it.phase == "unknown") && it.failure == null && !it.canContinue
    } ?: return null
    val completed = history?.takeIf { it.threadId == threadId }?.turns?.lastOrNull()
        ?.takeIf { it.status == "completed" && it.id.isNotBlank() && it.id == observed.turnId } ?: return null
    return ComposerPredictionTarget(historyThreadOwner(), completed.id)
}
