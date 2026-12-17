package dev.codex.mobile

import kotlinx.serialization.Serializable

@Serializable data class ComposerPrediction(val turnId: String, val text: String? = null)

internal data class ComposerPredictionTarget(val owner: HistoryThreadOwner, val turnId: String)

@ConsistentCopyVisibility
data class ComposerPredictionOffer internal constructor(internal val target: ComposerPredictionTarget, val text: String)

internal fun ScreenState.composerPredictionTarget(): ComposerPredictionTarget? {
    val threadId = selectedId ?: return null
    if (session?.capabilities?.composerPredictions != true || isSubagent || retainedHistory || historyError != null ||
        draft.isNotEmpty() || attachments.isNotEmpty() || selectedPluginIds.isNotEmpty() ||
        queueEdit != null || goalEditor != null || messageEdit != null || recordedDictation != null || dictating ||
        sending || pendingSend || pendingStop || commandUncertain || settingsBusy || continuingInterruptedTurn) return null

    val observed = activity?.takeIf {
        activityCurrent && it.threadId == threadId && it.phase == "idle" && it.failure == null && !it.canContinue
    } ?: return null
    val completed = history?.takeIf { it.threadId == threadId }?.turns?.lastOrNull()
        ?.takeIf { it.status == "completed" && it.id.isNotBlank() && it.id == observed.turnId } ?: return null
    return ComposerPredictionTarget(historyThreadOwner(), completed.id)
}
