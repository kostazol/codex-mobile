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
    (if (savedUngrouped) turn.messages else listOfNotNull(event?.message)).filter { it.role == "user" }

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
        val labels = draft.files.map { draft.uploads[it.id]?.name ?: it.name }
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

private val uploadIdPattern = Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")
private fun storedAttachmentName(id: String, label: String): String = buildString {
    append(id)
    append('-')
    for (char in label) {
        if (length == 160) break
        append(if (char in 'a'..'z' || char in 'A'..'Z' || char in '0'..'9' || char in "._-") char else '_')
    }
}

private fun OutgoingMessage.matchesAttachments(message: Message): Boolean {
    if (message.attachmentsTruncated || message.attachments.size != files.size) return false
    val remaining = message.attachments.map { it.name }.toMutableList()
    // Bridge may project the managed upload's basename instead of its original label.
    // Claim those exact upload names before matching labels, regardless of history order.
    val labels = files.mapIndexedNotNull { index, name ->
        val uploadId = attachmentIds.getOrNull(index)?.takeIf(uploadIdPattern::matches)
        val storedName = uploadId?.let { storedAttachmentName(it, name) }
        val storedIndex = remaining.indexOfFirst { it.equals(storedName, ignoreCase = true) }
        if (storedIndex >= 0) {
            remaining.removeAt(storedIndex)
            null
        } else name.takeIf { it.isNotEmpty() }
    }
    return labels.all { remaining.remove(it) }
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
