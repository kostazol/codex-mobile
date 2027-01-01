package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch

/** Retries and continuations share an attempt fence tied to the selected turn. */
internal class TurnRetryCoordinator(
    private val sessions: AuthorizedSession,
    private val state: MutableStateFlow<ScreenState>,
    private val scope: CoroutineScope,
    private val currentSelection: () -> Int,
    private val currentAccount: () -> Int,
    private val isVisible: () -> Boolean,
    private val canChangeServer: () -> Boolean,
    private val refreshActivity: () -> Unit
) {
    private val accountGeneration get() = currentAccount()
    private val selectionGeneration get() = currentSelection()

    fun retryTurn(turnId: String) {
        val current = state.value
        val progress = current.activityProgressUi()
        if (progress.failure?.turnId != turnId || !progress.failure.canRetry ||
            progress.retry?.let { it.busy || it.locked } == true || current.continuingInterruptedTurn) return
        submitTurnRetry(current, turnId, continuingInterrupted = false)
    }

    internal fun continueInterruptedTurn(owner: HistoryThreadOwner, turnId: String): Boolean {
        val current = state.value
        val continuation = current.composerUi().continueAction ?: return false
        if (!isVisible() || !canChangeServer() || continuation.owner != owner || continuation.turnId != turnId || !continuation.enabled) return false
        submitTurnRetry(current, turnId, continuingInterrupted = true, afterUsageLimit = continuation.afterUsageLimit)
        return true
    }

    private fun submitTurnRetry(current: ScreenState, turnId: String, continuingInterrupted: Boolean, afterUsageLimit: Boolean = false) {
        val id = current.selectedId ?: return
        val epoch = accountGeneration
        val generation = selectionGeneration
        val attempt = TurnRetryState(id, turnId, busy = true, continuingInterrupted = continuingInterrupted)
        state.value = current.copy(turnRetry = attempt)
        scope.launch {
            fun stillSelected() = epoch == accountGeneration && generation == selectionGeneration && state.value.selectedId == id
            fun ownsAttempt() = epoch == accountGeneration && state.value.turnRetry === attempt
            try {
                if (!stillSelected()) {
                    if (ownsAttempt()) state.value = state.value.copy(turnRetry = null)
                    return@launch
                }
                val result = sessions.authorized {
                    if (continuingInterrupted) {
                        val continuation = state.value.composerUi().continueAction
                        if (!isVisible() || !canChangeServer() || !stillSelected() || continuation == null ||
                            continuation.turnId != turnId || continuation.afterUsageLimit != afterUsageLimit) {
                            throw CancellationException("Continuation target changed.")
                        }
                        if (afterUsageLimit) this.continueAfterUsageLimit(it, id, turnId)
                        else this.continueInterruptedTurn(it, id, turnId)
                    } else this.retryTurn(it, id, turnId)
                }
                require(result.action == "retry_turn" && result.status in setOf("accepted", "uncertain"))
                if (ownsAttempt()) state.value = state.value.copy(turnRetry =
                    attempt.copy(busy = false, locked = true, uncertain = result.status == "uncertain"))
            } catch (error: Exception) {
                if (error is CancellationException) {
                    if (continuingInterrupted && ownsAttempt()) state.value = state.value.copy(turnRetry = null)
                    throw error
                }
                if (ownsAttempt()) {
                    val latest = state.value
                    val issue = if (continuingInterrupted && stillSelected()) desktopCompatibilityIssue(error) else null
                    state.value = latest.copy(turnRetry = attempt.copy(busy = false, failed = issue == null),
                        composerCompatibilityIssue = issue ?: latest.composerCompatibilityIssue)
                }
            } finally {
                if (stillSelected()) refreshActivity()
            }
        }
    }
}
