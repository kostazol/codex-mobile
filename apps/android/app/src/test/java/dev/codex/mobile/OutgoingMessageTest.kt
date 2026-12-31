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

    private fun phase(value: String) = reading.copy(activityCurrent = true,
        activity = ActivityPage(1, "chat", phase = value, items = emptyList(), revision = value, observedAt = 1))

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

    @Test fun acceptedImagePreviewRetiresWhenHistoryShowsItsUploadBasename() {
        val uploadId = "a0b1c2d3-1234-4567-89ab-0123456789ab"
        val otherUploadId = "b0b1c2d3-1234-4567-89ab-0123456789ab"
        val filename = "snapshot.jpg"
        val image = MessageAttachment("history-image", "new-message", "$uploadId-$filename", "image")
        val actual = previous.copy(id = image.itemId, attachments = listOf(image))
        val oldMessage = previous.copy(attachments = listOf(image.copy(itemId = previous.id)))
        val earlierTurn = oldTurn.copy(messages = listOf(oldMessage))
        val submitted = request.copy(attachmentIds = listOf(uploadId))
        val screen = reading.copy(history = reading.history?.copy(turns = listOf(earlierTurn)),
            attachments = listOf(DraftAttachment(uploadId, filename, "image/jpeg")))
        val projection = OutgoingMessages()
        projection.observe(owner, screen, CommandObservation(running = true, pendingSend = true,
            pending = pending.copy(message = submitted)))
        projection.accept(owner, submitted, "send")
        projection.observe(owner, reading, CommandObservation())
        val accepted = projection.state.value.getValue(owner)
        assertEquals(OutgoingStatus.Accepted, accepted.single().status)
        assertEquals(listOf(filename), accepted.single().files)

        val wrongMessage = actual.copy(id = "other-message", attachments = listOf(
            image.copy(id = "other-image", itemId = "other-message", name = "$otherUploadId-$filename")))
        val wrongTurn = Turn("other-turn", "completed", messages = listOf(wrongMessage))
        val otherRows = listOf(row(earlierTurn, oldMessage), row(wrongTurn, wrongMessage))
        assertTrue(outgoingMatches(accepted, otherRows, null).isEmpty())

        val newTurn = Turn("new-turn", "inProgress", messages = listOf(actual))
        val matches = outgoingMatches(accepted, otherRows + row(newTurn, actual), null)
        assertEquals(mapOf(submitted.operationId to actual.id), matches)
        projection.retire(owner, matches)
        assertNull(projection.state.value[owner])
    }

    @Test fun acceptedFirstMessageMatchesAllNamedAttachmentsInEitherOrder() {
        val imageId = "a0b1c2d3-1234-4567-89ab-0123456789ab"
        val documentId = "b0b1c2d3-1234-4567-89ab-0123456789ab"
        val imageName = "Photo é${"x".repeat(120)}.jpg"
        val documentName = "Notes for review.txt"
        val localDocument = NewChatLocalFile("local-document", documentName, "text/plain", 10)
        val localImage = NewChatLocalFile("local-image", imageName, "image/jpeg", 20)
        val uploads = mapOf(localDocument.id to Attachment(documentId, documentName, localDocument.mimeType, localDocument.size, 1000),
            localImage.id to Attachment(imageId, imageName, localImage.mimeType, localImage.size, 1000))
        val submitted = MessageRequest("first-send", "Read both attachments", attachmentIds = listOf(documentId, imageId))
        val destination = NewChatDestination(reading.serverUrl, session.serverId, session.accountEpoch, session.deviceId)
        val draft = NewChatDraft("draft", destination, updatedAt = 1, text = submitted.text,
            files = listOf(localDocument, localImage), message = submitted, uploads = uploads)
        val thread = Chat("new-chat", "New chat", 1, "running")
        val newOwner = requireNotNull(reading.outgoingOwner(thread.id))
        val projection = OutgoingMessages()
        projection.acceptFirst(draft, thread)
        val accepted = projection.state.value.getValue(newOwner)

        // History clips the complete storage basename to 160 characters.
        val image = MessageAttachment("history-image", "first-message", "$imageId-Photo__${"x".repeat(116)}", "image")
        val document = MessageAttachment("history-document", "first-message", documentName, "file")
        val actual = Message("first-message", "user", submitted.text, attachments = listOf(image, document))
        val turn = Turn("first-turn", "inProgress", messages = listOf(actual))
        assertTrue(outgoingMatches(accepted, listOf(row(turn, actual.copy(attachments = listOf(image)))), null).isEmpty())
        assertTrue(outgoingMatches(accepted, listOf(row(turn, actual.copy(attachmentsTruncated = true))), null).isEmpty())
        val differentDocument = actual.copy(attachments = listOf(image, document.copy(name = "Other notes.txt")))
        assertTrue(outgoingMatches(accepted, listOf(row(turn, differentDocument)), null).isEmpty())
        val matches = outgoingMatches(accepted, listOf(row(turn, actual)), null)
        assertEquals(mapOf(submitted.operationId to actual.id), matches)
        projection.retire(newOwner, matches)
        assertNull(projection.state.value[newOwner])
    }

    @Test fun allocatedImageNamesMatchOnlyTheExactSubmittedUploads() {
        val first = "4fc2c29e-2840-4b9b-a233-bf650d36eb4f"
        val second = "c4b8e3cb-0ee7-4ee9-9291-85d5e970e8e1"
        val uploadRequest = request.copy(attachmentIds = listOf(first, second))
        val projection = OutgoingMessages()
        projection.observe(owner, reading.copy(attachments = listOf(DraftAttachment(first, "First photo.jpg", "image/jpeg"),
            DraftAttachment(second, "Second.jpg", "image/jpeg"))), CommandObservation(running = true, pending = pending.copy(message = uploadRequest)))
        projection.accept(owner, uploadRequest, "send")
        projection.observe(owner, reading, CommandObservation())
        val accepted = projection.state.value.getValue(owner)
        val actual = previous.copy(id = "new-message", attachments = listOf(
            MessageAttachment("image-a", "new-message", "$first-First_photo.jpg", "image", "image/jpeg"),
            MessageAttachment("image-b", "new-message", "$second-Second.jpg", "image", "image/jpeg")))
        val turn = Turn("new-turn", "inProgress", messages = listOf(actual))
        fun matches(message: Message) = outgoingMatches(accepted, listOf(row(turn, message)), null)
        assertEquals(mapOf(uploadRequest.operationId to actual.id), matches(actual))
        assertTrue(matches(actual.copy(attachments = listOf(actual.attachments[0].copy(name = "$first-other.jpg"), actual.attachments[1]))).isEmpty())
        assertTrue(matches(actual.copy(attachments = listOf(actual.attachments[0].copy(name = "$second-First_photo.jpg"), actual.attachments[1]))).isEmpty())
        assertEquals(mapOf(uploadRequest.operationId to actual.id), matches(actual.copy(attachments = actual.attachments.reversed())))
        assertTrue(matches(actual.copy(attachmentsTruncated = true)).isEmpty())
        assertTrue(outgoingMatches(accepted, listOf(row(oldTurn, actual)), null).isEmpty())
        val question = previous.copy(id = "answer", questionReplies = listOf(QuestionReply("q", "Confirm?", previous.text)))
        assertTrue(outgoingMatches(listOf(accepted.single().copy(files = emptyList())), listOf(row(turn, question)), null).isEmpty())
    }

    @Test fun earlyCanonicalRootSuppressesTheDuplicateUntilMetadataCanRetireIt() {
        val projection = OutgoingMessages()
        projection.observe(owner, reading, CommandObservation(running = true, pending = pending))
        projection.accept(owner, request, "send")
        projection.observe(owner, reading, CommandObservation())
        val accepted = projection.state.value.getValue(owner)
        val actual = previous.copy(id = "new-message")
        val turn = Turn("live-turn", "inProgress", messages = listOf(actual))
        val rows = listOf(row(turn, actual))
        val matches = outgoingMatches(accepted, rows, null)
        assertEquals(mapOf(request.operationId to actual.id), matches)
        projection.retire(owner, outgoingRetirementMatches(matches, rows, reading.history))
        assertEquals(accepted, projection.state.value[owner])
        val metadata = reading.history!!.copy(turns = listOf(oldTurn, turn))
        projection.retire(owner, outgoingRetirementMatches(matches, emptyList(), metadata))
        assertEquals(accepted, projection.state.value[owner])
        projection.retire(owner, outgoingRetirementMatches(matches, rows, metadata))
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

    @Test fun ordinarySubmissionChoosesTheObservedWaitingRouteButExplicitNowDoesNot() {
        val ordinary = request.copy(delivery = "queue")
        assertTrue(phase("running").expectsQueue(ordinary))
        assertTrue(phase("waiting").expectsQueue(ordinary))
        assertFalse(phase("idle").expectsQueue(ordinary))
        assertFalse(phase("running").expectsQueue(ordinary.copy(delivery = "now")))
        assertFalse(phase("waiting").expectsQueue(ordinary.copy(delivery = "prediction")))
        assertTrue(phase("idle").copy(composer = ComposerOptions(queueOnly = true)).expectsQueue(ordinary))
        assertTrue(reading.copy(composer = ComposerOptions(canStop = true)).expectsQueue(ordinary))
        assertFalse(phase("idle").copy(composer = ComposerOptions(canStop = true)).expectsQueue(ordinary))
        val existing = QueueItem("row", MessageRequest("previous", "Already waiting"), emptyList(), "queued", createdAt = 1)
        val queue = QueuePage(1, "chat", listOf(existing), "queue", 1)
        assertTrue(phase("idle").copy(queue = queue, queueCurrent = true).expectsQueue(ordinary))
        assertFalse(phase("idle").copy(queue = queue, queueCurrent = false).expectsQueue(ordinary))
    }

    @Test fun pendingQueuePreviewStaysInTheQueueUntilTheExactAcknowledgementAndReadback() {
        val projection = OutgoingMessages()
        val queuedRequest = request.copy(delivery = "queue")
        val reservation = pending.copy(message = queuedRequest)
        projection.observe(owner, phase("running"), CommandObservation(running = true, pending = reservation))
        val local = projection.state.value.getValue(owner).single()
        assertTrue(local.inQueue)
        assertEquals(OutgoingStatus.Sending, local.status)
        // A change in the observed phase must not move an in-flight message into history.
        projection.observe(owner, phase("idle"), CommandObservation(pending = reservation.copy(uncertain = true)))
        assertTrue(projection.state.value.getValue(owner).single().inQueue)
        val wrongRow = QueueItem("other", queuedRequest.copy(operationId = "other"), emptyList(), "queued", createdAt = 1)
        val returned = QueueItem("server-row", queuedRequest, emptyList(), "queued", createdAt = 2)
        val newMessage = previous.copy(id = "other-message")
        val newTurn = Turn("new-turn", "inProgress", messages = listOf(newMessage))
        assertTrue(outgoingMatches(projection.state.value.getValue(owner), listOf(row(newTurn, newMessage)),
            QueuePage(1, "chat", listOf(wrongRow), "queue", 1)).isEmpty())
        projection.accept(owner, queuedRequest, "queue")
        projection.observe(owner, phase("idle"), CommandObservation())
        val accepted = projection.state.value.getValue(owner)
        assertTrue(accepted.single().inQueue)
        assertEquals(OutgoingStatus.Queued, accepted.single().status)
        assertTrue(outgoingMatches(accepted, emptyList(), null).isEmpty())
        projection.retire(owner, outgoingMatches(accepted, emptyList(), QueuePage(1, "chat", listOf(returned), "queue", 2)))
        assertNull(projection.state.value[owner])
    }

    @Test fun actualAcceptanceCorrectsAChangedTurnWithoutResubmitting() {
        val projection = OutgoingMessages()
        val queuedRequest = request.copy(delivery = "queue")
        val reservation = pending.copy(message = queuedRequest)
        projection.observe(owner, phase("running"), CommandObservation(running = true, pending = reservation))
        assertTrue(projection.state.value.getValue(owner).single().inQueue)
        projection.accept(owner, queuedRequest, "send")
        assertFalse(projection.state.value.getValue(owner).single().inQueue)
        val idleProjection = OutgoingMessages()
        idleProjection.observe(owner, phase("idle"), CommandObservation(running = true, pending = reservation))
        assertFalse(idleProjection.state.value.getValue(owner).single().inQueue)
        idleProjection.accept(owner, queuedRequest, "queue")
        assertTrue(idleProjection.state.value.getValue(owner).single().inQueue)
    }

    @Test fun restoredReservationsRetainTheirOriginalPreviewPlacement() {
        val queuedRequest = request.copy(delivery = "queue")
        val originallyQueued = pending.copy(message = queuedRequest, expectedQueuePreview = true)
        val queuedProjection = OutgoingMessages()
        queuedProjection.observe(owner, phase("idle"), CommandObservation(pending = originallyQueued))
        assertTrue(queuedProjection.state.value.getValue(owner).single().inQueue)
        val directProjection = OutgoingMessages()
        directProjection.observe(owner, phase("running"), CommandObservation(pending = originallyQueued.copy(expectedQueuePreview = false)))
        assertFalse(directProjection.state.value.getValue(owner).single().inQueue)
    }
}
