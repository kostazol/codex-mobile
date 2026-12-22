package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch

/** Owns automatic, push-triggered and manual next-message prediction observation. */
internal class ComposerPredictionCoordinator(
    private val sessions: AuthorizedSession,
    private val scope: CoroutineScope,
    private val state: StateFlow<ScreenState>,
    private val now: () -> Long,
    private val isVisible: () -> Boolean,
    private val canChangeServer: () -> Boolean,
    private val selectionGeneration: () -> Int,
    private val accountGeneration: () -> Int,
    private val isCommandPending: (String) -> Boolean,
    private val updateState: ((ScreenState) -> ScreenState) -> Unit,
    private val onUnauthorized: suspend (Int, String?) -> Unit,
    private val onAcceptDraft: (String) -> Unit,
    private val onSubmitPrediction: (ComposerPredictionOffer) -> Boolean,
) {
    private class Observer(val owner: HistoryThreadOwner, val scope: CoroutineScope, var selection: Int) {
        private var previousActivity: ComposerPredictionActivity? = null
        var automaticTurnId: String? = null
            private set
        var handledTurnId: String? = null
        var request: Request? = null

        fun reset(selection: Int) {
            this.selection = selection
            previousActivity = null
            automaticTurnId = null
            handledTurnId = null
        }

        fun observe(activity: ComposerPredictionActivity) {
            val previous = previousActivity
            if (activity == previous) return
            previousActivity = activity
            // The first current activity is the opening baseline. A turn can finish between two polls.
            automaticTurnId = activity.turnId.takeIf {
                activity.phase == "idle" && previous != null &&
                    (previous.turnId != activity.turnId || previous.phase == "running" || previous.phase == "waiting")
            }
        }
    }

    private enum class Origin {
        ObservedTurn, CompletionPush, Manual;

        val allowsUnloaded get() = this != ObservedTurn
    }

    private class Request(val target: ComposerPredictionTarget, val origin: Origin) {
        var showStatus = origin == Origin.Manual
        var job: Job? = null
    }

    private var activeObserver: Observer? = null

    fun clear() {
        activeObserver?.let(::clearObserver)
        activeObserver = null
    }

    suspend fun observe(owner: HistoryThreadOwner) = coroutineScope {
        if (owner.threadId == null || state.value.historyThreadOwner() != owner) return@coroutineScope
        activeObserver?.let(::clearObserver)
        val observer = Observer(owner, this, selectionGeneration())
        activeObserver = observer
        try {
            state.collect { current ->
                if (activeObserver !== observer) return@collect
                val currentSelection = selectionGeneration()
                if (observer.selection != currentSelection) {
                    clearObserver(observer)
                    observer.reset(currentSelection)
                }
                if (!isVisible() || !canChangeServer() || current.historyThreadOwner() != owner) {
                    clearObserver(observer)
                    return@collect
                }
                val panel = current.composerPredictionPanel
                val request = observer.request
                if (panel != null && !canShow(observer, panel.target, manual = true) ||
                    request != null && !canShow(observer, request.target, request.origin.allowsUnloaded)) {
                    clearObserver(observer)
                }
                current.currentComposerPredictionActivity()?.let {
                    observer.observe(ComposerPredictionActivity(it.turnId, it.phase))
                }
                if (offerCompletionPush(observer, current)) return@collect
                val target = current.composerPredictionTarget() ?: return@collect
                if (observer.automaticTurnId == target.turnId && observer.handledTurnId != target.turnId) {
                    start(observer, target, Origin.ObservedTurn)
                }
            }
        } finally {
            if (activeObserver === observer) {
                clearObserver(observer)
                if (state.value.historyThreadOwner() == owner) updateState { it.copy(pendingPushPrediction = null) }
                activeObserver = null
            }
        }
    }

    fun request(target: ComposerPredictionTarget) {
        val observer = activeObserver ?: return
        start(observer, target, Origin.Manual)
    }

    fun dismiss(target: ComposerPredictionTarget) {
        val observer = activeObserver ?: return
        if (!canShow(observer, target, manual = true)) return
        observer.handledTurnId = target.turnId
        updateState { it.copy(pendingPushPrediction = null) }
        clearObserver(observer)
    }

    fun dismiss(prediction: ComposerPredictionOffer) {
        val panel = state.value.composerPredictionPanel as? ComposerPredictionPanelState.Offered
        if (panel?.prediction === prediction) dismiss(prediction.target)
    }

    fun accept(prediction: ComposerPredictionOffer, text: String): Boolean {
        val observer = activeObserver ?: return false
        val panel = state.value.composerPredictionPanel as? ComposerPredictionPanelState.Offered
        if (panel?.prediction !== prediction || !canShow(observer, prediction.target, manual = true)) return false
        clearObserver(observer)
        onAcceptDraft(text)
        return true
    }

    fun send(prediction: ComposerPredictionOffer): Boolean {
        val observer = activeObserver ?: return false
        if (!state.value.canSendComposerPrediction(prediction) ||
            !canShow(observer, prediction.target, manual = true) ||
            !onSubmitPrediction(prediction)) return false
        clearObserver(observer)
        return true
    }

    private fun offerCompletionPush(observer: Observer, current: ScreenState): Boolean {
        val pending = current.pendingPushPrediction ?: return false
        if (now() >= pending.expiresAt || current.draft.isNotEmpty()) {
            updateState { it.copy(pendingPushPrediction = null) }
            return false
        }
        val target = current.composerPredictionTarget(manual = true) ?: return false
        val threadId = target.owner.threadId ?: return false
        if (!isCompletionPushEvent(pending.eventId, threadId, target.turnId)) return false
        updateState { it.copy(pendingPushPrediction = null) }
        if (observer.handledTurnId != target.turnId) start(observer, target, Origin.CompletionPush)
        return true
    }

    private fun canShow(observer: Observer, target: ComposerPredictionTarget, manual: Boolean): Boolean {
        val threadId = target.owner.threadId ?: return false
        return activeObserver === observer && observer.owner == target.owner && observer.selection == selectionGeneration() &&
            isVisible() && canChangeServer() && !isCommandPending(threadId) && state.value.composerPredictionTarget(manual) == target
    }

    private fun clearObserver(observer: Observer) {
        val request = observer.request
        observer.request = null
        request?.job?.cancel()
        if (state.value.composerPredictionPanel != null) {
            updateState { it.copy(composerPredictionPanel = null) }
        }
    }

    private fun start(observer: Observer, target: ComposerPredictionTarget, origin: Origin) {
        val threadId = target.owner.threadId ?: return
        if (!canShow(observer, target, origin.allowsUnloaded)) return
        observer.handledTurnId = target.turnId
        val showStatus = origin == Origin.Manual

        val pending = observer.request
        if (pending?.target == target) {
            if (showStatus && !pending.showStatus) {
                pending.showStatus = true
                updateState { it.copy(composerPredictionPanel = ComposerPredictionPanelState.Loading(target)) }
            }
            return
        }
        val visibleOffer = state.value.composerPredictionPanel as? ComposerPredictionPanelState.Offered
        if (visibleOffer?.target == target) return
        clearObserver(observer)

        val request = Request(target, origin)
        val account = accountGeneration()
        observer.request = request
        if (showStatus) updateState { it.copy(composerPredictionPanel = ComposerPredictionPanelState.Loading(target)) }
        fun ownsRequest() = observer.request === request && canShow(observer, target, origin.allowsUnloaded)
        val job = observer.scope.launch(start = CoroutineStart.LAZY) {
            try {
                val result = try {
                    sessions.authorized { token ->
                        if (!ownsRequest()) throw CancellationException("Composer prediction target changed.")
                        composerPrediction(token, threadId, target.turnId, manual = origin.allowsUnloaded)
                    }
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (error: Exception) {
                    if (error is ApiFailure && error.status == 401) scope.launch {
                        onUnauthorized(account, error.message)
                    }
                    null
                }
                currentCoroutineContext().ensureActive()
                if (!ownsRequest()) return@launch
                val text = result?.takeIf { it.turnId == target.turnId }?.text
                    ?.takeIf { it.isNotBlank() && it.length <= 480 && it.none(Char::isISOControl) }
                val panel = when {
                    text != null -> ComposerPredictionPanelState.Offered(
                        ComposerPredictionOffer(target, text, result?.settings?.takeIf { it.isValid() }),
                    )
                    request.showStatus -> ComposerPredictionPanelState.Unavailable(target)
                    else -> null
                }
                updateState { it.copy(composerPredictionPanel = panel) }
            } finally {
                if (observer.request === request) {
                    observer.request = null
                    if (state.value.composerPredictionPanel == ComposerPredictionPanelState.Loading(target)) {
                        updateState { it.copy(composerPredictionPanel = null) }
                    }
                }
            }
        }
        request.job = job
        job.start()
    }
}
