package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch

internal class SessionStatusCoordinator(
    private val scope: CoroutineScope,
    private val sessions: AuthorizedSession,
    private val state: MutableStateFlow<ScreenState>,
    private val visible: () -> Boolean,
    private val generation: () -> Pair<Int, Int>
) {
    private var job: Job? = null

    fun clear(except: Job? = null) {
        job?.takeIf { it != except }?.cancel(); job = null
        state.value = state.value.copy(sessionStatus = null, sessionStatusReceivedNanos = null, sessionStatusBusy = false, sessionStatusError = null, sessionStatusVisible = false)
    }
    fun close() { state.value = state.value.copy(sessionStatusVisible = false) }
    fun open() { state.value = state.value.copy(sessionStatusVisible = true); refresh() }
    fun refresh() {
        val id = state.value.selectedId ?: return
        if (!visible() || job?.isActive == true) return
        val requestedGeneration = generation()
        state.value = state.value.copy(sessionStatusBusy = true, sessionStatusError = null)
        job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val page = sessions.authorized { this.sessionStatus(it, id) }
                require(page.threadId == id && page.schemaVersion == 1) { "Invalid session status." }
                if (requestedGeneration == generation() && state.value.selectedId == id) state.value = state.value.copy(sessionStatus = page, sessionStatusReceivedNanos = System.nanoTime(), sessionStatusBusy = false)
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (requestedGeneration == generation() && state.value.selectedId == id) state.value = state.value.copy(sessionStatus = null, sessionStatusReceivedNanos = null, sessionStatusBusy = false, sessionStatusError = error.message ?: "Status unavailable.")
            }
        }.also { it.start() }
    }
}
