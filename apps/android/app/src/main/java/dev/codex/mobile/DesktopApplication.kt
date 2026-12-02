package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.serialization.Serializable
import java.util.UUID

@Serializable data class DesktopApplicationStatus(val schemaVersion: Int, val supported: Boolean, val running: Boolean?, val hostInstance: String?, val canStart: Boolean, val unavailableReason: String?)
@Serializable data class DesktopApplicationStart(val operationId: String, val expectedHost: String)
@Serializable data class DesktopApplicationResult(val operationId: String, val status: String, val running: Boolean?)

internal data class DesktopApplicationUiState(val status: DesktopApplicationStatus? = null, val busy: Boolean = false,
    val error: Boolean = false, val uncertain: Boolean = false, val requested: Boolean = false)
internal interface DesktopApplicationUiActions { fun refresh(); fun start(); fun stop() }

/** Settings-only reads and explicit fixed-app activation. No chat polling, native session writes or automatic resend. */
internal class DesktopApplicationCoordinator(private val sessions: AuthorizedSession, private val scope: CoroutineScope,
    private val revoked: suspend (String?) -> Unit) : DesktopApplicationUiActions {
    private val mutable = MutableStateFlow(DesktopApplicationUiState())
    val state = mutable.asStateFlow()
    private var generation = 0L
    private var job: Job? = null
    private var launching = false
    override fun refresh() {
        if (job?.isActive == true) return
        val owner = ++generation
        mutable.value = mutable.value.copy(busy = true, error = false)
        job = scope.launch {
            try {
                val result = sessions.authorized { desktopStatus(it) }
                require(result.schemaVersion == 1 && (!result.canStart || result.supported && result.running == false && result.hostInstance != null))
                if (owner == generation) mutable.value = DesktopApplicationUiState(status = result)
            } catch (cancelled: CancellationException) { throw cancelled }
            catch (error: Exception) {
                if (owner == generation) {
                    mutable.value = mutable.value.copy(busy = false, error = true)
                    revokedIfNeeded(error)
                }
            }
        }
    }
    override fun start() {
        val current = mutable.value
        val host = current.status?.hostInstance ?: return
        if (job?.isActive == true || current.error || current.uncertain || current.status.canStart != true) return
        val owner = ++generation; val request = DesktopApplicationStart(UUID.randomUUID().toString(), host)
        launching = true; mutable.value = current.copy(busy = true, error = false)
        job = scope.launch {
            try {
                val result = sessions.authorized { startDesktop(it, request) }
                require(result.operationId == request.operationId && result.status in setOf("accepted", "uncertain"))
                if (owner == generation) mutable.value = current.copy(status = current.status.copy(running = if (result.running == true) true else null, canStart = false),
                    busy = false, uncertain = result.status == "uncertain", requested = result.status == "accepted")
            } catch (cancelled: CancellationException) { throw cancelled }
            catch (error: Exception) {
                if (owner == generation) {
                    mutable.value = current.copy(busy = false, error = true, uncertain = true)
                    revokedIfNeeded(error)
                }
            } finally { if (owner == generation) launching = false }
        }
    }
    private suspend fun revokedIfNeeded(error: Exception) {
        if (error is ApiFailure && error.status == 401 && error.code in setOf("device_revoked", "server_identity_changed")) revoked(error.message)
    }
    override fun stop() {
        generation++; job?.cancel(); job = null
        mutable.value = mutable.value.copy(busy = false, uncertain = mutable.value.uncertain || launching)
        launching = false
    }
    fun clear(currentJob: Job? = null) {
        generation++; if (job != currentJob) job?.cancel(); job = null; launching = false; mutable.value = DesktopApplicationUiState()
    }
}
