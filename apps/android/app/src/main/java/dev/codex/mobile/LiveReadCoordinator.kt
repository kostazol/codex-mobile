package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.isActive

/** Capture matching revisions once per request. A late event from a retired
 * observation must not wake the new selection, even after returning to the same ID. */
internal class LiveReadCoordinator(
    private val sessions: AuthorizedSession,
    private val enabled: () -> Boolean,
    private val current: () -> ScreenState,
    private val selection: () -> Int,
    private val visible: () -> Boolean,
    private val refreshActivityAndQuestions: () -> Unit,
) {
    private class Revisions(state: ScreenState) {
        val thread = state.selectedId
        val catalog = state.catalog?.revision
        val history = state.history?.takeIf { it.threadId == thread }?.revision
        val activity = state.activity?.takeIf { state.activityCurrent && it.threadId == thread }?.revision
    }

    suspend fun observe(onConnected: () -> Unit, onChanged: () -> Unit): Boolean {
        if (!enabled()) return false
        val owner = currentCoroutineContext()
        val generation = selection()
        val revisions = Revisions(current())
        fun active() = owner.isActive && visible() && generation == selection()
        return try {
            sessions.authorized { token ->
                streamEvents(token, revisions.thread, revisions.catalog, revisions.history, revisions.activity,
                    onConnected = { if (active()) onConnected() }) { event ->
                    if (!active()) return@streamEvents
                    if (event.activityChanged || event.historyChanged) refreshActivityAndQuestions()
                    onChanged()
                }
            }
            true
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: ApiFailure) {
            // Unsupported or permanently invalid streams fall back to bounded reads.
            error.status != 404 && error.status != 501 && error.code != "live_event_too_large"
        } catch (_: Exception) {
            true
        }
    }

    suspend fun waitForNextCycle(): Boolean {
        if (!enabled()) return false
        val revisions = Revisions(current())
        if (revisions.catalog == null && revisions.history == null && revisions.activity == null) return false
        return try {
            sessions.authorized { token ->
                waitForChanges(token, revisions.thread, revisions.catalog, revisions.history, revisions.activity, timeoutMs = 15_000)
            }
            true
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            false
        }
    }
}
