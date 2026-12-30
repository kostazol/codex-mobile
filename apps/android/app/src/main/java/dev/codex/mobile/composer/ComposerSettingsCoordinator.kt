package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import java.util.UUID

private const val SUBAGENT_READ_ONLY = "This agent conversation is read-only. Continue or direct its work from the parent conversation on your PC."
private const val DESKTOP_COMPOSER_RECHECK_MS = 10_000L

// Observations are for display. Only a deliberate pending choice goes on the wire.
internal fun ScreenState.chatModel(options: ComposerOptions, choice: ComposerSelection? = null): SavedDesktopComposerSettings {
    if (choice?.model != null) return SavedDesktopComposerSettings(choice.model, choice.effort)
    if (options.queueOnly || isSubagent) return SavedDesktopComposerSettings()
    val modelId = options.selectedModel?.takeIf { it.isNotBlank() }
    val ownerEffort = options.selectedEffort?.takeIf { it.isNotBlank() }
    val latest = if (historyNewerAvailable || modelId != null && ownerEffort != null) null else sessionStatusReply()
    val model = modelId ?: latest?.model ?: return SavedDesktopComposerSettings()
    val effort = ownerEffort?.takeIf { modelId != null } ?: latest?.takeIf { it.model == model }?.effort
    return SavedDesktopComposerSettings(model, effort)
}

/** Serializes observation and explicit connection of this conversation's composer.
 * Speed commands own their job through acknowledgement even when selection moves. */
internal class ComposerSettingsCoordinator(
    private val sessions: AuthorizedSession,
    private val persistence: PrivateStateRepository,
    private val state: MutableStateFlow<ScreenState>,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val selected: () -> Int,
    private val account: () -> Int,
    private val isVisible: () -> Boolean,
    private val isCommandPending: (String?) -> Boolean,
    private val visibleAttachments: (String?) -> List<DraftAttachment>,
    private val invalidateOwnerReads: () -> Unit,
    private val refreshQueueOwner: () -> Unit,
    private val persist: suspend () -> Unit,
    private val scheduleSave: () -> Unit,
    private val clearPrivate: suspend (String?) -> Unit,
) {
    private var saved by persistence::value
    private val selectionGeneration get() = selected()
    private val accountGeneration get() = account()
    private val visible get() = isVisible()
    private var composerJob: Job? = null
    private var composerConnectJob: Job? = null
    private var composerLoadError: String? = null
    private var desktopHandoffError: String? = null
    private var nextDesktopComposerReadAt = 0L
    private val composerRetry = ReadRetryBackoff()
    private val composerReadMutex = Mutex()
    private val settingsJobs = mutableMapOf<String, Job>()

    val currentRead get() = composerJob
    fun stopRead() { composerJob?.cancel() }

    fun clear(except: Job?) {
        listOfNotNull(composerJob, composerConnectJob).filter { it != except }.forEach { it.cancel() }
        settingsJobs.values.toList().filter { it != except }.forEach { it.cancel() }
        settingsJobs.clear()
        resetErrors()
        composerRetry.reset()
    }

    private fun resetErrors() {
        composerLoadError = null
        desktopHandoffError = null
        nextDesktopComposerReadAt = 0
    }

    fun showDraft(id: String?, recoveryMessage: String?) {
        resetErrors()
        val selection = saved.composerSelections[id] ?: ComposerSelection()
        val choice = saved.draftModelChoice(id)
        // Classify old pairs before the user can start typing while the first read is in flight.
        if (id != null) retireLegacyChoice(id)
        state.value = state.value.copy(composer = null, composerBusy = false, composerErrorIsLoad = false, composerHandoffWaiting = false,
            speedChanges = saved.snapshots[id]?.speedChanges.orEmpty(), speedObservationFailed = false,
            composerError = recoveryMessage, composerCompatibilityIssue = null,
            selectedModel = choice?.model, selectedEffort = choice?.effort, selectedMode = selection.mode, selectedPluginIds = selection.pluginIds, selectedPermission = selection.permission,
            attachments = visibleAttachments(id), settingsBusy = settingsJobs[id]?.isActive == true, dictating = false, dictationPreview = "")
    }

    private fun retireLegacyChoice(id: String) {
        val next = saved.retireEmptyLegacyChoice(id)
        if (next !== saved) { saved = next; scheduleSave() }
    }

    fun followChat() {
        val current = state.value
        val id = current.selectedId ?: return
        retireLegacyChoice(id)
        val options = current.composer ?: return
        val pair = current.chatModel(options, saved.draftModelChoice(id))
        if (pair.model != current.selectedModel || pair.effort != current.selectedEffort)
            state.value = current.copy(selectedModel = pair.model, selectedEffort = pair.effort)
    }

    fun load() = loadComposer()
    fun observeIfDue() { if (now() >= nextDesktopComposerReadAt) observeChatSettings() }

    suspend fun refreshSecondaryReads(): Long? {
        // Initial, manual and periodic reads share the same composer job.
        composerJob?.takeIf { !it.isCompleted }?.join()
        if (!visible) return null
        val checkedAt = now()
        val reading = state.value
        val phase = reading.activity?.takeIf { reading.activityCurrent && it.threadId == reading.selectedId }?.phase
            ?: reading.selectedChat?.phase
        val idleDesktop = reading.composer?.queueOnly == true && phase == "idle"
        val awaitingComposer = reading.composer == null && reading.selectedId != null && !reading.isSubagent &&
            saved.session?.capabilities?.composer == true
        if (checkedAt >= nextDesktopComposerReadAt && composerRetry.canRead(checkedAt) && composerJob?.isCompleted != false) {
            if (composerLoadError != null || idleDesktop || awaitingComposer) loadComposer(resetRetry = false)
            else observeChatSettings()
            composerJob?.takeIf { !it.isCompleted }?.join()
        }
        val remaining = nextDesktopComposerReadAt - now()
        return if (remaining > 0) remaining.coerceAtMost(DESKTOP_COMPOSER_RECHECK_MS) else DESKTOP_COMPOSER_RECHECK_MS
    }

    fun composerError(message: String?) {
        desktopHandoffError = null
        state.value = state.value.copy(composerError = message, composerErrorIsLoad = false, composerHandoffWaiting = false)
    }

    fun refreshComposer() = loadComposer(background = false)

    /** Explicit editing/settings interaction, separate from background observation. */
    fun connectComposer() = loadComposer(ComposerConnect.Settings)
    internal fun connectDesktopHandoff() {
        val current = state.value
        if (current.session?.capabilities?.sessionConnect != true || !current.composer.offersDesktopHandoff || current.isSubagent || current.queueEdit != null ||
            current.goalEditor != null || current.recordedDictation != null || current.sending ||
            current.pendingSend || current.pendingStop || current.commandUncertain || current.queueMutating || current.pendingQueueMutation) return
        loadComposer(ComposerConnect.DesktopHandoff)
    }

    private fun invalidateOnComposerModeChange(options: ComposerOptions) {
        val previous = state.value.composer ?: return
        if (previous.queueOnly != options.queueOnly) invalidateOwnerReads()
    }

    private enum class ComposerConnect { Settings, DesktopHandoff }

    /** Read options for the current foreground owner without connecting or writing settings. */
    fun observeChatSettings() {
        val current = state.value
        if (!visible || current.composer?.queueOnly != false || current.isSubagent || current.composerBusy ||
            current.settingsBusy || current.sending || current.pendingSend || current.pendingStop || current.commandUncertain ||
            composerJob?.isCompleted == false || composerLoadError != null || !composerRetry.canRead(now())) return
        loadComposer(resetRetry = false, observation = true)
    }

    private fun rememberSpeedChange(id: String, options: ComposerOptions) {
        val current = state.value
        val change = current.speedTransition(id, options) ?: return
        val changes = (current.speedChanges + change).takeLast(32)
        state.value = current.copy(speedChanges = changes)
        val snapshot = saved.snapshots[id] ?: return
        saved = saved.copy(snapshots = saved.snapshots + (id to snapshot.copy(speedChanges = changes)))
        scheduleSave()
    }

    private fun loadComposer(connection: ComposerConnect? = null, resetRetry: Boolean = true,
                             background: Boolean = connection == null, observation: Boolean = false) {
        val id = state.value.selectedId ?: return
        if (settingsJobs[id]?.isActive == true || composerConnectJob?.isActive == true) return
        if (resetRetry) { composerRetry.reset(); nextDesktopComposerReadAt = 0 }
        composerJob?.cancel()
        if (state.value.isSubagent) { state.value = state.value.copy(composer = ComposerOptions(unavailableReason = SUBAGENT_READ_ONLY), composerBusy = false); return }
        if (saved.session?.capabilities?.composer != true) { state.value = state.value.copy(composer = null, composerBusy = false); return }
        val generation = selectionGeneration; val epoch = accountGeneration
        val reconnect = connection != null && saved.session?.capabilities?.sessionConnect == true
        val requestedHandoff = reconnect && connection == ComposerConnect.DesktopHandoff
        val job = scope.launch(start = CoroutineStart.LAZY) {
            // A cancelled read can still finish transport cleanup. Serialize the
            // next owner before dispatching its composer request.
            composerReadMutex.lock()
            var acquiringWriter = requestedHandoff
            try {
                currentCoroutineContext().ensureActive()
                if (generation != selectionGeneration || epoch != accountGeneration || state.value.selectedId != id) return@launch
                if (!observation) state.value = state.value.copy(composerBusy = true)
                if (acquiringWriter) sessions.authorized { connectDesktopHandoff(it, id) }
                else if (reconnect) sessions.authorized { connectSession(it, id) }
                acquiringWriter = false
                currentCoroutineContext().ensureActive()
                if (generation != selectionGeneration || epoch != accountGeneration || state.value.selectedId != id) return@launch
                if (reconnect) invalidateOwnerReads()
                val options = sessions.authorized { this.composer(it, id) }
                currentCoroutineContext().ensureActive()
                if (generation != selectionGeneration || epoch != accountGeneration || state.value.selectedId != id) return@launch
                val previous = state.value.composer
                nextDesktopComposerReadAt = now() + DESKTOP_COMPOSER_RECHECK_MS
                val choice = saved.draftModelChoice(id)
                if (observation && previous == options) {
                    followChat()
                    composerRetry.reset()
                    if (state.value.speedObservationFailed) state.value = state.value.copy(speedObservationFailed = false)
                    return@launch
                }
                val modeChanged = previous != null && previous.queueOnly != options.queueOnly
                if (!reconnect && !modeChanged) rememberSpeedChange(id, options)
                if (!reconnect) invalidateOnComposerModeChange(options)
                val old = saved.composerSelections[id]
                val mode = old?.mode?.takeIf { value -> options.modes.any { it.id == value } } ?: options.selectedMode
                val plugins = old?.pluginIds.orEmpty().filter { value -> !options.pluginsAvailable || options.plugins.any { it.id == value } }.distinct().take(MAX_COMPOSER_PLUGINS)
                // An owner observation can change on the next read. Only deliberate choices belong in storage.
                val stored = old ?: ComposerSelection()
                val local = if (state.value.queueEdit != null) stored else
                    stored.copy(mode = if (options.queueOnly) stored.mode else mode, pluginIds = plugins)
                val pair = state.value.chatModel(options, choice)
                val selected = local.copy(model = pair.model, effort = pair.effort)
                if (stored != local)
                    saved = saved.copy(composerSelections = saved.composerSelections + (id to local))
                val error = if (requestedHandoff && options.queueOnly) {
                    (options.unavailableReason ?: "Desktop still owns this chat. Refresh its settings before trying again.")
                        .also { desktopHandoffError = it }
                } else state.value.composerError.takeUnless { it == composerLoadError || !options.queueOnly && it == desktopHandoffError }
                if (!options.queueOnly) desktopHandoffError = null
                val handoffErrorVisible = error != null && error == desktopHandoffError
                val handoffWaiting = handoffErrorVisible && (state.value.composerHandoffWaiting || requestedHandoff && options.queueOnly)
                state.value = state.value.copy(composer = options, composerBusy = false, speedObservationFailed = false,
                    composerErrorIsLoad = handoffErrorVisible, composerHandoffWaiting = handoffWaiting,
                    composerError = error, composerCompatibilityIssue = null, selectedModel = selected.model, selectedEffort = selected.effort, selectedMode = selected.mode,
                    backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.Composer, null),
                    selectedPluginIds = selected.pluginIds, selectedPermission = selected.permission, attachments = visibleAttachments(id))
                if (modeChanged || reconnect && !options.queueOnly) refreshQueueOwner()
                composerLoadError = null
                composerRetry.reset()
                if (local != stored) persist()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                currentCoroutineContext().ensureActive()
                if (epoch != accountGeneration || generation != selectionGeneration) return@launch
                if (error is ApiFailure && error.status == 401) clearPrivate(error.message)
                else if (observation && error.isTransientReadFailure() && desktopCompatibilityIssue(error) == null) {
                    // A passive status refresh cannot block typing or replace a command error.
                    deferComposerRetry(error)
                    state.value = state.value.copy(speedObservationFailed = true)
                }
                else {
                    val message = error.message ?: "Composer options could not be loaded."
                    if (acquiringWriter) {
                        desktopHandoffError = message
                        composerLoadError = null
                        nextDesktopComposerReadAt = now() + DESKTOP_COMPOSER_RECHECK_MS
                    } else {
                        deferComposerRetry(error)
                        composerLoadError = message
                    }
                    val current = state.value
                    val options = if (requestedHandoff) current.composer?.copy(canAttemptDesktopHandoff = false) else current.composer
                    val commandPending = isCommandPending(id)
                    val handoffWaiting = if (commandPending) current.composerHandoffWaiting else acquiringWriter && (error as? ApiFailure)?.code == "desktop_handoff_waiting"
                    state.value = current.copy(composer = options, composerBusy = false, composerErrorIsLoad = !commandPending,
                        composerError = if (commandPending) current.composerError else message, composerHandoffWaiting = handoffWaiting,
                        backgroundReadErrors = current.backgroundReadErrorsWith(ConversationReadArea.Composer,
                            message.takeIf { background && !commandPending && error.isTransientReadFailure() }),
                        composerCompatibilityIssue = desktopCompatibilityIssue(error) ?: current.composerCompatibilityIssue)
                }
            } finally { composerReadMutex.unlock() }
        }
        composerJob = job
        composerConnectJob = job.takeIf { reconnect }
        job.start()
    }
    private fun deferComposerRetry(error: Exception) {
        val failedAt = now()
        nextDesktopComposerReadAt = composerRetry.failed(error, failedAt)?.let { failedAt + it } ?: Long.MAX_VALUE
    }

    private fun selection(value: ComposerSelection, chooseModel: Boolean = false) {
        val id = state.value.selectedId ?: return; if (state.value.settingsBusy || state.value.isSubagent || state.value.queueEdit != null || isCommandPending(id)) return
        val old = saved.composerSelections[id]
        val local = if (chooseModel) value.copy(pendingModelChoice = true)
            else value.copy(model = old?.model, effort = old?.effort, pendingModelChoice = old?.pendingModelChoice)
        saved = saved.copy(composerSelections = saved.composerSelections + (id to local))
        state.value = state.value.copy(selectedModel = value.model, selectedEffort = value.effort, selectedMode = value.mode, selectedPluginIds = value.pluginIds, selectedPermission = value.permission, composerError = null, composerErrorIsLoad = false)
        scheduleSave()
    }
    private fun currentSelection() = ComposerSelection(state.value.selectedModel, state.value.selectedEffort, state.value.selectedMode, state.value.selectedPluginIds, state.value.selectedPermission)
    fun permission(value: String?) {
        if (state.value.recordedDictation != null || state.value.composer?.queueOnly == true) return
        val observed = state.value.composer?.permissions
        if (value != null && (observed?.known != true || !observed.canSelect || value !in PERMISSION_PRESETS || value !in observed.available)) return
        selection(currentSelection().copy(permission = value?.takeUnless { it == observed?.current }))
    }
    fun model(id: String) {
        val current = state.value
        if (id == current.selectedModel) return
        val model = current.composer?.takeUnless { it.queueOnly }?.models?.find { it.id == id } ?: return
        selection(currentSelection().copy(model = id, effort = model.effortForModelChange(current.selectedEffort)), chooseModel = true)
    }
    fun effort(value: String) {
        val current = state.value
        val model = current.composer?.takeUnless { it.queueOnly }?.models?.find { it.id == current.selectedModel } ?: return
        if (value != current.selectedEffort && value in model.efforts) selection(currentSelection().copy(effort = value), chooseModel = true)
    }

    fun choosePredictionModel(prediction: ComposerPredictionOffer, id: String, accept: () -> Boolean): Boolean {
        val current = state.value
        val displayed = prediction.displaySettings(current.selectedModel, current.selectedEffort)
        val model = current.composer?.takeUnless { it.queueOnly }?.models?.find { it.id == id } ?: return false
        return choosePredictionPair(prediction, model, model.effortForModelChange(displayed.effort), accept)
    }

    fun choosePredictionEffort(prediction: ComposerPredictionOffer, value: String, accept: () -> Boolean): Boolean {
        val current = state.value
        val displayed = prediction.displaySettings(current.selectedModel, current.selectedEffort)
        val model = current.composer?.takeUnless { it.queueOnly }?.models?.find { it.id == displayed.model } ?: return false
        if (value !in model.efforts) return false
        return choosePredictionPair(prediction, model, value, accept)
    }

    private fun choosePredictionPair(prediction: ComposerPredictionOffer, model: ComposerModel, effort: String?, accept: () -> Boolean): Boolean {
        val current = state.value
        val id = current.selectedId ?: return false
        if (current.settingsBusy || current.isSubagent || current.queueEdit != null || isCommandPending(id)) return false
        if (effort == null && model.efforts.isNotEmpty() || effort != null && effort !in model.efforts) return false
        val prior = prediction.settings
        if (prior != null && prior.model == model.id && prior.effort == effort) return false
        // A different pair is explicit draft intent. Retire the exact offer and keep its text before saving the choice.
        if (!accept()) return false
        selection(currentSelection().copy(model = model.id, effort = effort), chooseModel = true)
        return true
    }

    fun changeSpeed(tier: String?) {
        val current = state.value
        val id = current.selectedId ?: return
        val options = current.composer?.takeUnless { it.queueOnly } ?: return
        val model = options.models.find { it.id == current.selectedModel } ?: return
        val expected = options.speedExpectation(model, current.selectedEffort) ?: return
        if (current.isSubagent || current.queueEdit != null || current.recordedDictation != null || current.sending || current.pendingSend || current.pendingStop || current.commandUncertain || current.settingsBusy || settingsJobs[id]?.isActive == true) return
        if (tier != null && model.serviceTiers.orEmpty().none { it.id == tier }) return
        val normalizedTier = expected.tier.takeUnless { it == "default" }
        if (expected.known && tier == normalizedTier && model.id == expected.model && current.selectedEffort == expected.effort) return
        val request = ComposerSpeedChange(UUID.randomUUID().toString(), model.id, current.selectedEffort, tier, expected)
        val generation = selectionGeneration; val epoch = accountGeneration
        composerJob?.cancel()
        state.value = current.copy(settingsBusy = true, composerBusy = false, composerError = null, composerErrorIsLoad = false,
            backgroundReadErrors = current.backgroundReadErrorsWith(ConversationReadArea.Composer, null))
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val receipt = sessions.authorized { this.changeSpeed(it, id, request) }
                if (epoch != accountGeneration || generation != selectionGeneration || state.value.selectedId != id) return@launch
                require(receipt.operationId == request.operationId && receipt.action == "settings" && receipt.status == "accepted") { "The setting change could not be confirmed." }
                val refreshed = sessions.authorized { this.composer(it, id) }
                if (epoch != accountGeneration || generation != selectionGeneration || state.value.selectedId != id) return@launch
                // The new owner can be verified even when it cannot confirm the old speed change.
                invalidateOnComposerModeChange(refreshed)
                if (refreshed.queueOnly) state.value = state.value.copy(composer = refreshed)
                require(refreshed.speed?.known == true && refreshed.speed.selectedTier.takeUnless { it == "default" } == tier && refreshed.selectedModel == request.model && refreshed.selectedEffort == request.effort) { "The source setting changed again. Refresh before choosing a speed." }
                saved.composerSelections[id]?.takeIf { it.model == request.model && it.effort == request.effort }?.let {
                    saved = saved.copy(composerSelections = saved.composerSelections + (id to it.copy(pendingModelChoice = false)))
                    scheduleSave()
                }
                rememberSpeedChange(id, refreshed)
                state.value = state.value.copy(composer = refreshed, composerError = null, composerErrorIsLoad = false, speedObservationFailed = false)
                composerLoadError = null
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (epoch != accountGeneration || generation != selectionGeneration || state.value.selectedId != id) return@launch
                if (error is ApiFailure && error.status == 401) { clearPrivate(error.message); return@launch }
                // Never replay a setting write after an ambiguous acknowledgement.
                // A new read is required before another explicit choice is allowed.
                composerLoadError = error.message ?: "The setting change could not be confirmed. Refresh settings."
                state.value = state.value.copy(composer = state.value.composer?.copy(speed = ComposerSpeed()), composerError = composerLoadError, composerErrorIsLoad = true)
            } finally {
                if (epoch == accountGeneration) {
                    settingsJobs.remove(id)
                    if (state.value.selectedId == id) {
                        state.value = state.value.copy(settingsBusy = false)
                        if (generation != selectionGeneration) loadComposer()
                    }
                }
            }
        }
        settingsJobs[id] = job
        job.start()
    }

    fun mode(id: String) { if (state.value.composer?.takeUnless { it.queueOnly }?.modes?.any { it.id == id } == true) selection(currentSelection().copy(mode = id)) }
    fun togglePlugin(id: String) {
        val current = currentSelection()
        if (id !in current.pluginIds && (state.value.composer?.pluginsAvailable != true || state.value.composer?.plugins?.none { it.id == id } != false)) return
        if (id !in current.pluginIds && current.pluginIds.size >= MAX_COMPOSER_PLUGINS) { composerError("Select up to eight plugins per message. Remove one before adding another."); return }
        selection(current.copy(pluginIds = if (id in current.pluginIds) current.pluginIds - id else current.pluginIds + id))
    }
}
