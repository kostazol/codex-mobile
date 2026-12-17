package dev.codex.mobile

import kotlinx.serialization.Serializable

@Serializable data class ComposerPrediction(val turnId: String, val text: String? = null)

internal data class ComposerPredictionTarget(val owner: HistoryThreadOwner, val turnId: String)

@ConsistentCopyVisibility
data class ComposerPredictionOffer internal constructor(internal val target: ComposerPredictionTarget, val text: String)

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
