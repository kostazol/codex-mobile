package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class OutgoingMessageTest {
    private val session = Session(1, "server", "source", Capabilities(), "device", "access", "refresh", 1000, 1000)
    private val previous = Message("old-message", "user", "Repeat this message")
    private val oldTurn = Turn("old-turn", "completed", messages = listOf(previous))
    private val reading = ScreenState(session = session, serverUrl = "https://example.invalid", selectedId = "chat",
        history = HistoryPage(1, "chat", listOf(oldTurn), revision = "before", observedAt = 1))
    private val owner = requireNotNull(reading.outgoingOwner())
    private val request = MessageRequest("operation", previous.text)
    private val pending = PendingCommand(request.operationId, "send", request)

    private fun row(turn: Turn, message: Message) = ConversationRow("event:${message.id}", turn,
        TimelineEvent(message.id, "message", message = message))

    @Test fun acceptanceRetainsTheMessageUntilItsNewHistoryRowIsVisible() {
        val projection = OutgoingMessages()
        projection.observe(owner, reading, CommandObservation(running = true, pendingSend = true, pending = pending))
        assertEquals(OutgoingStatus.Sending, projection.state.value[owner]?.single()?.status)
        projection.accept(owner, request, "send")
        projection.observe(owner, reading, CommandObservation())
        val accepted = projection.state.value.getValue(owner)
        assertEquals(OutgoingStatus.Accepted, accepted.single().status)
        assertTrue(outgoingMatches(accepted, listOf(row(oldTurn, previous)), null).isEmpty())
        val actual = previous.copy(id = "new-message")
        val turn = Turn("new-turn", "inProgress", messages = listOf(actual))
        val summary = row(turn, Message("assistant", "assistant", "Working"))
        assertTrue(outgoingMatches(accepted, listOf(summary), null).isEmpty())
        val matches = outgoingMatches(accepted, listOf(row(turn, actual)), null)
        assertEquals(mapOf(request.operationId to actual.id), matches)
        projection.retire(owner, matches)
        assertNull(projection.state.value[owner])
    }

    @Test fun refusalRestoresTheDraftAndUnconfirmedDeliveryKeepsTheExactPreview() {
        val projection = OutgoingMessages()
        projection.observe(owner, reading, CommandObservation(running = true, pending = pending))
        projection.observe(owner, reading, CommandObservation(pending = pending.copy(uncertain = true)))
        assertEquals(OutgoingStatus.Unconfirmed, projection.state.value[owner]?.single()?.status)
        assertEquals(request.text, projection.state.value[owner]?.single()?.text)
        projection.observe(owner, reading, CommandObservation())
        assertNull(projection.state.value[owner])
    }

    @Test fun queuedAcceptanceUsesTheExactOperationAndIdenticalMessagesUseDistinctHistoryRows() {
        val one = OutgoingMessage("one", "Same text", emptyList(), OutgoingStatus.Queued)
        val two = one.copy(operationId = "two", status = OutgoingStatus.Accepted)
        val item = QueueItem("row", MessageRequest("one", "Same text"), emptyList(), "queued", createdAt = 1)
        val queue = QueuePage(1, "chat", listOf(item), "queue", 1)
        assertEquals(mapOf("one" to null), outgoingMatches(listOf(one, two), emptyList(), queue))
        val message = Message("actual", "user", "Same text")
        val turn = Turn("turn", "inProgress", messages = listOf(message))
        assertEquals(mapOf("one" to "actual"), outgoingMatches(listOf(one, two), listOf(row(turn, message)), null))
    }
}
