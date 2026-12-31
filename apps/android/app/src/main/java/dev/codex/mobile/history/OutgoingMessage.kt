package dev.codex.mobile

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow

internal enum class OutgoingStatus { Sending, Unconfirmed, Accepted, Queued }

internal data class OutgoingOwner(val connection: UiConnection, val deviceId: String, val threadId: String)

internal fun ScreenState.outgoingOwner(threadId: String? = selectedId): OutgoingOwner? =
    session?.let { session -> threadId?.let { OutgoingOwner(uiConnection(), session.deviceId, it) } }

internal data class OutgoingMessage(val operationId: String, val text: String, val files: List<String>,
    val status: OutgoingStatus, val previousMessages: Set<String> = emptySet(), val previousTurns: Set<String> = emptySet(),
    val activeTurn: String? = null, val hasBoundary: Boolean = true, val expectsQueue: Boolean = false,
    val attachmentIds: List<String> = emptyList()) {
    val inQueue get() = status == OutgoingStatus.Queued || expectsQueue && status in setOf(OutgoingStatus.Sending, OutgoingStatus.Unconfirmed)
}

private fun ConversationRow.userMessages(): List<Message> =
    (if (savedUngrouped) turn.messages else listOfNotNull(event?.message)).filter { it.isStandalonePrompt() }

private val uploadIdPattern = Regex("[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}")

/** Local-image history can display the managed upload's allocated basename. */
private fun managedUploadName(id: String?, original: String): String? {
    if (id == null || !uploadIdPattern.matches(id) || original.isBlank()) return null
    val safeName = original.filterNot { it.code < 32 || it.code == 127 }.take(MAX_ATTACHMENT_NAME_LENGTH)
        .ifEmpty { "attachment" }.map { if (it in 'a'..'z' || it in 'A'..'Z' || it in '0'..'9' || it in "._-") it else '_' }.joinToString("")
    return "$id-$safeName".take(MAX_ATTACHMENT_NAME_LENGTH)
}

private fun OutgoingMessage.matchesAttachments(message: Message): Boolean {
    if (message.attachmentsTruncated || message.attachments.size != files.size || files.any(String::isBlank)) return false
    val remaining = message.attachments.map { it.name }.toMutableList()
    // Match exact managed uploads before comparing original labels. History can reorder images and files.
    val labels = files.filterIndexed { index, name ->
        val managedName = managedUploadName(attachmentIds.getOrNull(index), name)
        val managedIndex = remaining.indexOfFirst { it.equals(managedName, ignoreCase = true) }
        if (managedIndex < 0) true else {
            remaining.removeAt(managedIndex)
            false
        }
    }
    return labels.all { remaining.remove(it) }
}

/** Local presentation only. The command journal remains the delivery authority. */
internal class OutgoingMessages {
    private val mutable = MutableStateFlow<Map<OutgoingOwner, List<OutgoingMessage>>>(emptyMap())
    val state = mutable.asStateFlow()

    fun observe(owner: OutgoingOwner, reading: ScreenState, command: CommandObservation) {
        val request = command.pending?.message
        val current = mutable.value[owner].orEmpty()
        val accepted = current.filter { it.status in setOf(OutgoingStatus.Accepted, OutgoingStatus.Queued) && it.operationId != request?.operationId }
        if (request == null) { replace(owner, accepted); return }
        val existing = current.find { it.operationId == request.operationId }
        val status = if (command.running && !command.uncertain) OutgoingStatus.Sending else OutgoingStatus.Unconfirmed
        val history = reading.history?.takeIf { command.running && it.threadId == owner.threadId }
        val activeTurn = reading.activity?.takeIf { it.threadId == owner.threadId && it.phase in setOf("running", "waiting") }?.turnId
            ?: history?.turns?.lastOrNull()?.takeIf { it.status == "inProgress" }?.id
        val previousTurns = history?.turns.orEmpty().map { it.id }.toSet() + listOfNotNull(activeTurn)
        val previousMessages = history?.turns.orEmpty().flatMap { it.messages }.map { it.id }.toSet() +
            previousTurns.flatMap { turnId -> turnEvents(reading, turnId).mapNotNull { it.message?.id } }
        val message = existing?.copy(status = status) ?: OutgoingMessage(request.operationId, request.text,
            request.attachmentIds.map { id -> reading.attachments.find { it.id == id }?.name.orEmpty() }, status,
            previousMessages = previousMessages, previousTurns = previousTurns, activeTurn = activeTurn,
            hasBoundary = command.running && history != null,
            expectsQueue = command.pending?.expectedQueuePreview ?: reading.expectsQueue(request),
            attachmentIds = request.attachmentIds)
        replace(owner, accepted + message)
    }

    fun accept(owner: OutgoingOwner, request: MessageRequest, action: String) {
        val current = mutable.value[owner].orEmpty()
        val message = current.find { it.operationId == request.operationId } ?: return
        replace(owner, current.map { if (it == message) it.copy(status = if (action == "queue") OutgoingStatus.Queued else OutgoingStatus.Accepted) else it })
    }

    fun acceptFirst(draft: NewChatDraft, thread: Chat) {
        val request = draft.message ?: return
        val target = draft.destination
        val owner = OutgoingOwner(UiConnection(target.origin, target.serverId, target.accountEpoch), target.deviceId, thread.id)
        val labels = request.attachmentIds.map { id -> draft.uploads.values.find { it.id == id }?.name.orEmpty() }
        replace(owner, listOf(OutgoingMessage(request.operationId, request.text, labels, OutgoingStatus.Accepted,
            attachmentIds = request.attachmentIds)))
    }

    fun retire(owner: OutgoingOwner, matches: Map<String, String?>) {
        val current = mutable.value[owner].orEmpty()
        val resolved = current.filter { it.operationId in matches && it.status in setOf(OutgoingStatus.Accepted, OutgoingStatus.Queued) }
        if (resolved.isEmpty()) return
        val ids = resolved.mapNotNull { matches[it.operationId] }.toSet()
        replace(owner, (current - resolved.toSet()).map { it.copy(previousMessages = it.previousMessages + ids) })
    }

    fun clearOrigin(origin: String) { mutable.value = mutable.value.filterKeys { it.connection.origin != origin } }

    private fun replace(owner: OutgoingOwner, messages: List<OutgoingMessage>) {
        mutable.value = if (messages.isEmpty()) mutable.value - owner else mutable.value + (owner to messages.takeLast(20))
    }
}

/** Only match a user message that is actually represented in the visible timeline. */
internal fun outgoingMatches(messages: List<OutgoingMessage>, rows: List<ConversationRow>, queue: QueuePage?): Map<String, String?> = buildMap {
    val consumed = mutableSetOf<String>()
    for (outgoing in messages) {
        if (queue?.items?.any { it.message.operationId == outgoing.operationId } == true) {
            put(outgoing.operationId, null)
            continue
        }
        if ((outgoing.inQueue || !outgoing.hasBoundary) && outgoing.status in setOf(OutgoingStatus.Sending, OutgoingStatus.Unconfirmed)) continue
        val matching = rows.asSequence().filter { it.turn.id !in outgoing.previousTurns || it.turn.id == outgoing.activeTurn }
            .flatMap { it.userMessages().asSequence() }.firstOrNull { message ->
                message.id !in outgoing.previousMessages && message.id !in consumed && !message.truncated &&
                    message.text == outgoing.text && outgoing.matchesAttachments(message)
            }
        if (matching != null) {
            put(outgoing.operationId, matching.id)
            consumed.add(matching.id)
        }
    }
}

/** A new live root can be displayed before its turn is in the metadata window.
 * Hide the duplicate immediately, but retain the accepted fallback until both
 * the turn metadata and its visible canonical message have arrived. */
internal fun outgoingRetirementMatches(matches: Map<String, String?>, rows: List<ConversationRow>, history: HistoryPage?): Map<String, String?> {
    val listed = history?.turns.orEmpty().map { it.id }.toSet()
    val userIds = rows.filter { it.turn.id in listed }.flatMap { it.userMessages() }.map { it.id }.toSet()
    return matches.filterValues { it == null || it in userIds }
}
