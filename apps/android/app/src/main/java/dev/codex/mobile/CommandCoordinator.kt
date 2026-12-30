package dev.codex.mobile

import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

private const val QUEUE_UNAVAILABLE = "The Mobile queue is unavailable. Your draft has been kept. Send now is a separate action."
private const val MESSAGE_RECEIPT_TIMEOUT_MS = 15_000L
private const val MESSAGE_RECEIPT_INTERVAL_MS = 15_000L
private val MESSAGE_OPERATION_ID = Regex("(?i)(?:urn:uuid:)?[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")
internal fun CommandResult.isAcceptedSend(request: MessageRequest) =
    operationId == request.operationId && status == "accepted" && action in setOf("send", "steer", "queue")

internal fun ApiFailure.isMessagePreDispatchRefusal() =
    code in setOf("desktop_owner_unavailable", "no_active_turn", "subagent_read_only", "not_supported",
        "operation_storage_full", "attachment_admission_failed", "queue_full", "plugin_catalog_unavailable",
        "composer_settings_conflict", "permission_unavailable", "permission_requires_idle") ||
        status in 400..499 && status !in setOf(409, 429)
internal fun uncertainCommandMessage(command: PendingCommand?): String = if (command?.message?.delivery == "queue")
    "Queue submission is uncertain. Check the Mobile queue and the conversation on your PC before adding it again."
    else "Delivery is uncertain. Check this conversation on the PC before sending again."

// Older installations persisted a retryable send without its HTTP error.
// Manual review must remain possible even when that error cannot be recovered.
internal val PendingCommand.canReviewDelivery get() = uncertain || action == "send"

internal interface CommandStorage {
    fun pendingCommand(threadId: String?): PendingCommand?
    val pendingCommandCount: Int
    fun reserveCommand(threadId: String, pending: PendingCommand)
    fun markCommandUncertain(threadId: String, pending: PendingCommand)
    fun acceptCommand(threadId: String, pending: PendingCommand)
    suspend fun commitAcceptedCommand(threadId: String, pending: PendingCommand, verify: () -> Unit)
    fun removeCommand(threadId: String, operationId: String)
}
internal data class CommandContext(val threadId: String?, val visible: Boolean, val isSubagent: Boolean,
    val capabilities: Capabilities?, val composer: ComposerOptions?, val settingsBusy: Boolean,
    val editingQueue: Boolean, val draft: String, val selection: ComposerSelection, val attachments: List<DraftAttachment>,
    val completedTurns: List<String> = emptyList(), val expectsOrdinaryQueue: Boolean = false)
internal data class CommandObservation(val running: Boolean = false, val pendingSend: Boolean = false,
    val pendingStop: Boolean = false, val uncertain: Boolean = false, val error: String? = null,
    val compatibilityIssue: DesktopCompatibilityIssue? = null, val pending: PendingCommand? = null)

/** Explicit send/stop owns its original payload, session lifetime and per-chat job. */
internal class CommandCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: CommandStorage,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val context: () -> CommandContext,
    private val persistLatest: suspend () -> Unit,
    private val scheduleSave: () -> Unit,
    private val refreshDraft: (String) -> Unit,
    private val refresh: () -> Unit,
    private val revoked: suspend (String?) -> Unit,
    private val storageFailed: () -> Unit,
    private val reportError: (String?) -> Unit,
    private val changed: (CommandObservation) -> Unit,
    private val acceptedSend: (String, List<String>) -> Unit = { _, _ -> },
    private val sentAttachments: (String, List<String>) -> Unit = { _, _ -> },
    private val acceptedMessage: (String, MessageRequest, String) -> Unit = { _, _, _ -> },
) {
    private class Owner {
        val jobs = mutableMapOf<String, Job>()
        val receiptReads = mutableMapOf<String, Long>()
    }
    private var owner = Owner()
    private var receiptJob: Job? = null
    private var settlingReceiptThreadId: String? = null
    private var selectedThreadId: String? = null
    private var compatibilityCommand: Pair<String, String?>? = null
    private val mutable = MutableStateFlow(CommandObservation())
    val state = mutable.asStateFlow()
    private var view: CommandObservation
        get() = mutable.value
        set(value) { mutable.value = value; changed(value) }
    fun isRunning(threadId: String?) = owner.jobs[threadId]?.isActive == true
    fun isPending(threadId: String?) = storage.pendingCommand(threadId) != null
    fun pending(threadId: String?) = storage.pendingCommand(threadId)
    fun recoveryMessage(threadId: String?): String? = storage.pendingCommand(threadId)?.let {
        if (it.canReviewDelivery) uncertainCommandMessage(it) else "The last command needs confirmation. Retry checks the same operation without sending it twice."
    }
    fun select() {
        val id = context().threadId
        if (selectedThreadId != id) {
            stopReceiptRead()
            selectedThreadId = id; compatibilityCommand = null; view = view.copy(compatibilityIssue = null)
        }
        synchronize(restoring = true)
    }
    private fun synchronize(restoring: Boolean) {
        val id = context().threadId; val pending = storage.pendingCommand(id)
        view = view.copy(running = isRunning(id), pendingSend = pending?.action == "send", pendingStop = pending?.action == "stop",
            uncertain = pending?.uncertain == true, pending = pending, error = if (restoring) recoveryMessage(id) else view.error)
    }
    fun clear(except: Job? = null) {
        val prior = owner; owner = Owner()
        prior.jobs.values.toList().filter { it != except }.forEach { it.cancel() }
        if (receiptJob != except) stopReceiptRead()
        compatibilityCommand = null; view = CommandObservation()
    }
    private fun error(message: String?) { view = view.copy(error = message); reportError(message) }

    fun stopReceiptRead() {
        // A UI transition can cancel the read. A confirmed receipt already
        // entering the store finishes under the original account's save guard.
        if (settlingReceiptThreadId == null) receiptJob?.cancel()
    }

    fun reconcileMessageReceipt(id: String) {
        val pending = storage.pendingCommand(id)?.takeIf { it.action == "send" } ?: return
        val reading = context()
        if (!reading.visible || reading.threadId != id || isRunning(id) || receiptJob?.isCompleted == false) return
        val message = pending.message ?: return
        if (message.operationId != pending.operationId || !MESSAGE_OPERATION_ID.matches(pending.operationId)) return
        val requestOwner = owner
        val startedAt = now()
        requestOwner.receiptReads.entries.removeAll { startedAt - it.value !in 0L until MESSAGE_RECEIPT_INTERVAL_MS }
        if (pending.operationId in requestOwner.receiptReads) return
        fun ownsReservation() = requestOwner === owner && storage.pendingCommand(id) === pending
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                if (!ownsReservation() || isRunning(id)) return@launch
                // Keep the authenticated connection bound through the later disk save.
                val verifySession = sessions.captureOwner()
                requestOwner.receiptReads[pending.operationId] = now()
                val result = try {
                    withTimeoutOrNull(MESSAGE_RECEIPT_TIMEOUT_MS) { sessions.authorized { messageReceipt(it, id, message) } }
                } catch (failure: Exception) {
                    if (failure is CancellationException) throw failure
                    currentCoroutineContext().ensureActive()
                    if (ownsReservation() && failure is ApiFailure && failure.status == 401) {
                        verifySession()
                        revoked(failure.message)
                    }
                    return@launch
                } ?: return@launch
                currentCoroutineContext().ensureActive()
                val latest = context()
                if (!ownsReservation() || !latest.visible || latest.threadId != id || isRunning(id)) return@launch
                if (!result.isAcceptedSend(message)) return@launch

                settlingReceiptThreadId = id
                try {
                    storage.commitAcceptedCommand(id, pending) {
                        verifySession()
                        if (!ownsReservation()) throw CancellationException("The receipt owner or command reservation changed.")
                    }
                } catch (failure: Exception) {
                    if (failure is CancellationException) throw failure
                    if (requestOwner === owner && context().threadId == id) storageFailed()
                    return@launch
                }
                if (requestOwner === owner) publishAcceptance(id, pending, result)
            } finally {
                if (receiptJob == currentCoroutineContext()[Job]) {
                    settlingReceiptThreadId = null
                    receiptJob = null
                }
            }
        }
        receiptJob = job
        job.start()
    }

    private fun publishAcceptance(id: String, pending: PendingCommand, result: CommandResult) {
        if (pending.action == "send") {
            pending.message?.let { acceptedMessage(id, it, result.action) }
            acceptedSend(id, pending.completedBeforeSend.takeIf { pending.message?.let { result.isAcceptedSend(it) } == true }.orEmpty())
            sentAttachments(id, pending.message?.attachmentIds.orEmpty())
        }
        if (context().threadId != id) return
        refreshDraft(id)
        val recovered = compatibilityCommand == (pending.action to pending.message?.delivery)
        if (recovered) compatibilityCommand = null
        view = view.copy(pendingSend = false, pendingStop = false, uncertain = false, pending = null,
            compatibilityIssue = view.compatibilityIssue.takeUnless { recovered })
        error(null)
    }

    private fun matchesReservation(id: String?, pending: PendingCommand?): Boolean =
        id != null && context().threadId == id && pending != null && storage.pendingCommand(id) === pending

    fun retry(id: String?, pending: PendingCommand?): Boolean {
        // A drawn Retry control can outlive the reservation when a receipt
        // arrives. Only an explicit new Send may submit the current draft.
        if (pending == null || !matchesReservation(id, pending)) return false
        return submit(pending.action, "queue".takeIf { pending.action == "send" }, explicitMessage = null)
    }

    fun submit(action: String, delivery: String? = null) {
        submit(action, delivery, explicitMessage = null)
    }

    fun submitPrediction(prediction: ComposerPredictionOffer): Boolean {
        val settings = prediction.settings ?: return false
        val message = MessageRequest(UUID.randomUUID().toString(), prediction.text, settings.model, settings.effort,
            delivery = "prediction", predictionTurnId = prediction.target.turnId)
        return submit("send", message.delivery, explicitMessage = message)
    }

    private fun submit(action: String, delivery: String?, explicitMessage: MessageRequest?): Boolean {
        val reading = context()
        if (reading.isSubagent || reading.settingsBusy || (action == "send" && reading.editingQueue)) return false
        val id = reading.threadId ?: return false; val options = reading.composer ?: return false
        if (isRunning(id) || settlingReceiptThreadId == id) return false
        val pending = storage.pendingCommand(id)
        if (explicitMessage != null && pending != null) return false
        if (options.queueOnly && (action == "send" && delivery != "queue" || pending == null && action == "stop")) return false
        if (pending?.uncertain == true) { error(uncertainCommandMessage(pending)); return false }
        if (action == "send" && pending == null && explicitMessage == null && reading.draft.draftProblem() != null) return false
        if (pending != null && pending.action != action) { error("Confirm the previous command before starting another one."); return false }
        if (action == "send" && (pending?.message?.delivery ?: delivery.takeIf { pending == null }) == "queue" && reading.capabilities?.messageQueue != true) { error(QUEUE_UNAVAILABLE); return false }
        if (pending == null && ((action == "send" && !options.canSend) || (action == "stop" && !options.canStop))) { error(options.unavailableReason ?: "This action is unavailable for this conversation."); return false }
        // A suggestion owns its text and model settings. Regular queue entries
        // inherit live settings. A retry uses its original journal request.
        val selection = when {
            explicitMessage != null -> ComposerSelection()
            options.queueOnly -> ComposerSelection(pluginIds = reading.selection.pluginIds)
            else -> reading.selection
        }
        if (action == "send" && pending == null && selection.model != null && options.models.none {
                it.id == selection.model && (selection.effort == null || selection.effort in it.efforts)
            }) {
            error("The saved model or reasoning effort is unavailable on this computer.")
            return false
        }
        if (action == "send" && pending == null && !options.pluginsAvailable && selection.pluginIds.isNotEmpty()) { error(options.pluginsUnavailableReason ?: "Plugins are unavailable. Refresh or remove selected plugins before sending."); return false }
        if (action == "send" && pending == null && selection.permission != null) {
            val permissions = options.permissions
            if (permissions?.known != true || !permissions.canSelect || selection.permission !in PERMISSION_PRESETS || selection.permission !in permissions.available) { error("The selected permissions are unavailable. Refresh or keep the current permissions."); return false }
            if (delivery == "now" && options.canStop && selection.permission != permissions.current) { error("Queue this message to apply its permissions after the current response."); return false }
        }
        if (pending == null && storage.pendingCommandCount >= 20) { error("Review pending commands in other conversations first."); return false }
        val attachments = if (explicitMessage == null) reading.attachments else emptyList()
        if (action == "send" && pending == null && attachments.any { it.expiresAt != null && it.expiresAt <= now() }) { refreshDraft(id); error("An attached file expired. Remove it and select it again before sending."); return false }
        val text = explicitMessage?.text ?: reading.draft
        if (action == "send" && pending == null && (attachments.any { it.uploading || it.error != null } || (text.isBlank() && attachments.isEmpty()))) return false
        val operation = pending?.operationId ?: explicitMessage?.operationId ?: UUID.randomUUID().toString()
        val next = pending ?: PendingCommand(operation, action, if (action == "send") explicitMessage ?: MessageRequest(operation, text,
            selection.model, selection.effort, pluginIds = selection.pluginIds, attachmentIds = attachments.map { it.id },
            delivery = delivery, permission = selection.permission) else null,
            completedBeforeSend = if (action == "send") reading.completedTurns.distinct().takeLast(64) else emptyList(),
            expectedQueuePreview = if (action == "send") delivery == "queue" && reading.expectsOrdinaryQueue else null)
        val requestOwner = owner
        storage.reserveCommand(id, next)
        view = view.copy(running = true, pendingSend = action == "send", pendingStop = action == "stop", pending = next)
        error(null)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            var sendStarted = false
            var checkReceiptFor: PendingCommand? = null
            try {
                persistLatest()
                if (requestOwner !== owner) return@launch
                val verifySession = sessions.captureOwner()
                val result = sessions.authorized { token ->
                    if (action == "send") {
                        sendStarted = true
                        send(token, id, next.message!!)
                    } else stop(token, id, operation)
                }
                if (requestOwner !== owner) return@launch
                require(result.operationId == operation && result.status in setOf("accepted", "uncertain")) { "The PC returned an unrecognized command acknowledgement." }
                if (result.status == "uncertain") {
                    storage.markCommandUncertain(id, next)
                    if (context().threadId == id) {
                        view = view.copy(uncertain = true, pending = storage.pendingCommand(id))
                        error(uncertainCommandMessage(next))
                    }
                    persistLatest()
                } else {
                    fun verifyReservation() {
                        verifySession()
                        if (requestOwner !== owner || storage.pendingCommand(id) !== next)
                            throw CancellationException("The command reservation changed.")
                    }
                    try {
                        storage.commitAcceptedCommand(id, next, ::verifyReservation)
                    } catch (failure: Exception) {
                        if (failure is CancellationException) throw failure
                        verifyReservation()
                        storage.markCommandUncertain(id, next)
                        scheduleSave()
                        if (context().threadId == id) storageFailed()
                        return@launch
                    }
                    if (requestOwner !== owner) return@launch
                    publishAcceptance(id, next, result)
                }
                if (context().threadId == id && context().visible) refresh()
            } catch (failure: Exception) {
                if (failure is CancellationException) throw failure
                if (requestOwner !== owner) return@launch
                if (failure is ApiFailure && failure.status == 401) { revoked(failure.message); return@launch }
                // An older Bridge can refuse the new request shape before it can
                // consult a receipt left by the newer Bridge.
                val unsupportedPredictionRetry = pending?.message?.delivery == "prediction" &&
                    failure is ApiFailure && failure.status == 400 && failure.code == "invalid_request"
                // Shutdown can reject a retry before reading a previous acceptance.
                // It can also be the journal's stored refusal. Never replay to find out.
                val interruptedSend = sendStarted && failure is ApiFailure &&
                    failure.status == 503 && failure.code == "server_closing"
                if (failure is ApiFailure) {
                    if (sendStarted && failure.status == 0) checkReceiptFor = next
                    if (interruptedSend) {
                        storage.markCommandUncertain(id, next)
                        checkReceiptFor = storage.pendingCommand(id)
                        // A read before this attempt cannot confirm its outcome.
                        requestOwner.receiptReads.remove(operation)
                    } else if (unsupportedPredictionRetry) storage.markCommandUncertain(id, next)
                    else if (failure.isMessagePreDispatchRefusal()) storage.removeCommand(id, operation)
                    else if (failure.status == 409) storage.markCommandUncertain(id, next)
                    try { persistLatest() } catch (saveFailure: Exception) {
                        if (saveFailure is CancellationException) throw saveFailure
                        if (requestOwner === owner) storageFailed()
                    }
                }
                if (requestOwner === owner && context().threadId == id) {
                    desktopCompatibilityIssue(failure)?.let {
                        compatibilityCommand = action to next.message?.delivery
                        view = view.copy(compatibilityIssue = it)
                    }
                    error(if (interruptedSend || unsupportedPredictionRetry) uncertainCommandMessage(next)
                        else failure.message ?: "The command could not be confirmed. Retry checks the same operation.")
                }
            } finally {
                if (requestOwner.jobs[id] == currentCoroutineContext()[Job]) requestOwner.jobs.remove(id)
                if (requestOwner === owner && context().threadId == id) {
                    synchronize(restoring = false)
                    if (checkReceiptFor != null && currentCoroutineContext().isActive && storage.pendingCommand(id) === checkReceiptFor)
                        reconcileMessageReceipt(id)
                }
            }
        }
        requestOwner.jobs[id] = job; job.start()
        return true
    }
    fun confirmReviewed(id: String? = context().threadId, pending: PendingCommand? = storage.pendingCommand(id)) {
        if (id == null || pending?.canReviewDelivery != true || !matchesReservation(id, pending) ||
            isRunning(id) || settlingReceiptThreadId == id) return
        storage.removeCommand(id, pending.operationId)
        view = view.copy(pendingSend = false, pendingStop = false, uncertain = false, pending = null)
        error(null); scheduleSave()
    }
}
