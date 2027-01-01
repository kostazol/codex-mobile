package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch

internal data class UsageLimitContinuationTarget(val owner: HistoryThreadOwner, val turnId: String) {
    val threadId: String get() = requireNotNull(owner.threadId)
}

internal enum class UsageLimitContinuationReadiness { Loading, Current, Updating, Unavailable, UpdateUnconfirmed, Unsupported }

@ConsistentCopyVisibility
data class UsageLimitContinuationObservation internal constructor(
    internal val target: UsageLimitContinuationTarget,
    internal val readiness: UsageLimitContinuationReadiness = UsageLimitContinuationReadiness.Loading,
    val continuation: UsageLimitContinuation? = null,
) {
    val canSchedule: Boolean get() = readiness == UsageLimitContinuationReadiness.Current && continuation == null
    val canCancel: Boolean get() = readiness == UsageLimitContinuationReadiness.Current && continuation?.status == "waiting"
}

internal fun ScreenState.usageLimitContinuationTarget(): UsageLimitContinuationTarget? {
    val capabilities = session?.capabilities ?: return null
    if (capabilities.usageLimitAutoSettings || !capabilities.usageLimitContinuation || isSubagent || !activityCurrent) return null
    val page = activity?.takeIf { it.threadId == selectedId && it.phase != "running" && it.phase != "waiting" } ?: return null
    val failure = page.failure?.takeIf { it.kind == "usage_limit" && it.turnId == page.turnId && it.turnId.isNotBlank() } ?: return null
    return UsageLimitContinuationTarget(historyThreadOwner(), failure.turnId)
}

internal fun ScreenState.usageLimitContinuationUi(): UsageLimitContinuationObservation? {
    val target = usageLimitContinuationTarget() ?: return null
    return usageLimitContinuation?.takeIf { it.target == target } ?: UsageLimitContinuationObservation(target)
}

/** Observes and changes the Bridge's exact-turn reservation. Only the Bridge can dispatch it. */
internal class UsageLimitContinuationCoordinator(
    private val sessions: AuthorizedSession,
    private val state: MutableStateFlow<ScreenState>,
    private val scope: CoroutineScope,
    private val generation: () -> Pair<Int, Int>,
    private val available: () -> Boolean,
    private val refreshActivity: () -> Unit,
) {
    private var job: Job? = null

    fun clear(except: Job? = null) {
        job?.takeIf { it != except }?.cancel()
        job = null
        state.value = state.value.copy(usageLimitContinuation = null)
    }

    fun refresh(target: UsageLimitContinuationTarget) {
        if (!available() || job?.isActive == true) return
        val observation = state.value.usageLimitContinuationUi()?.takeIf { it.target == target } ?: return
        if (observation.readiness != UsageLimitContinuationReadiness.Unsupported) submit(observation, enabled = null)
    }

    fun change(target: UsageLimitContinuationTarget, enabled: Boolean) {
        val observation = state.value.usageLimitContinuationUi()?.takeIf { it.target == target } ?: return
        if (!available() || !(if (enabled) observation.canSchedule else observation.canCancel)) return
        job?.cancel()
        state.value = state.value.copy(usageLimitContinuation = observation.copy(readiness = UsageLimitContinuationReadiness.Updating))
        submit(observation, enabled)
    }

    private fun submit(observation: UsageLimitContinuationObservation, enabled: Boolean?) {
        val target = observation.target
        val expected = generation()
        job = scope.launch(start = CoroutineStart.LAZY) {
            val running = currentCoroutineContext()[Job]
            fun stillCurrent() = job === running && available() && expected == generation() && state.value.usageLimitContinuationTarget() == target
            try {
                val response = sessions.authorized { token ->
                    if (!stillCurrent()) throw CancellationException("Usage limit continuation target changed.")
                    if (enabled == null) usageLimitContinuation(token, target.threadId)
                    else setUsageLimitContinuation(token, target.threadId, target.turnId, enabled)
                }
                if (!stillCurrent()) return@launch
                val continuation = response.continuation?.takeIf { it.threadId == target.threadId && it.turnId == target.turnId }
                state.value = state.value.copy(usageLimitContinuation =
                    observation.copy(readiness = UsageLimitContinuationReadiness.Current, continuation = continuation))
                if (continuation?.status == "resumed" && observation.continuation?.status != "resumed") refreshActivity()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!stillCurrent()) return@launch
                val readiness = when {
                    error is ApiFailure && error.status == 501 -> UsageLimitContinuationReadiness.Unsupported
                    enabled == null -> UsageLimitContinuationReadiness.Unavailable
                    else -> UsageLimitContinuationReadiness.UpdateUnconfirmed
                }
                state.value = state.value.copy(usageLimitContinuation = observation.copy(readiness = readiness))
            }
        }.also { job = it; it.start() }
    }
}
