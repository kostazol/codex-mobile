package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.serialization.json.*
import org.junit.Assert.*
import org.junit.Test

internal fun producedRichQueuePage(): QueuePage {
    val text = requireNotNull(DispatchCoordinatorTest::class.java.classLoader!!.getResourceAsStream("queue-compatibility.json")).bufferedReader().use { it.readText() }
    val cases = WireJson.parseToJsonElement(text).jsonObject.getValue("cases").jsonArray
    require(cases.size == 18)
    val mixed = cases.single { it.jsonObject.getValue("id").jsonPrimitive.content == "server-native-mixed" }
    return WireJson.decodeFromJsonElement<QueuePage>(mixed.jsonObject.getValue("page")).copy(threadId = "shared-chat").also {
        require(it.items.single().previewAttachments.size == 2)
    }
}
private class DispatchHarness(api: MobileApi, scope: CoroutineScope, disk: PrivateStore? = null) {
    var api = api
    var selected = "shared-chat"
    var model = "model-a"
    var saves = 0
    var storageErrors = 0
    var onRevoke: suspend () -> Unit = {}
    var completedTurns = emptyList<String>()
    val acceptedNotifications = mutableListOf<Pair<String, List<String>>>()
    private val initial = SavedState(serverUrl = "https://synthetic.example.invalid", session = writeSession("test"), selectedId = selected,
        drafts = mapOf(selected to "Original request"), attachments = mapOf(selected to listOf(Attachment("submitted", "first.txt", "text/plain", 10, Long.MAX_VALUE))))
    val storage = PrivateStateRepository(disk ?: WriteBoundaryStore(initial), { 1000 }).also { it.value = initial }
    private val access = object : AuthorizedSession {
        override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T { val peer = this@DispatchHarness.api; return block(peer, "synthetic") }
    }
    private val options = ComposerOptions(models = listOf(ComposerModel("model-a", "A"), ComposerModel("model-b", "B")), canSend = true, canStop = true)
    val commands = CommandCoordinator(access, storage, scope, { 1000 }, {
        CommandContext(selected, true, false, storage.value.session?.capabilities, options, false, false, storage.value.drafts[selected].orEmpty(), ComposerSelection(model),
            storage.value.attachments[selected].orEmpty().map { DraftAttachment(it.id, it.name, it.mimeType, it.size, expiresAt = it.expiresAt) }, completedTurns)
    }, { storage.persist() }, { saves++ }, {}, {}, { onRevoke() }, { storageErrors++ }, {}, {},
        acceptedSend = { id, turns -> acceptedNotifications += id to turns })
    val queue = QueueCoordinator(access, storage, scope, { 1000 }, {
        QueueContext(selected, true, false, storage.value.session?.capabilities, commands.isPending(selected), commands.isRunning(selected), commands.state.value.pendingSend, commands.state.value.pendingStop, null)
    }, { storage.persist() }, { saves++ }, {}, {}, { onRevoke() }, { storageErrors++ }, {})
    fun clear() { commands.clear(); queue.clear() }
}

@OptIn(ExperimentalCoroutinesApi::class)
class DispatchCoordinatorTest {
    @Test fun questionNotificationsFollowSourceSnapshotsAndAcceptedAnswersNotOpeningTheQuestion() = runTest {
        val source = writeSession("question-notices").let { it.copy(capabilities = it.capabilities.copy(push = true, questions = true)) }
        val question = Question("question-one", "waiting-turn", "Choose", listOf("Yes", "No"))
        var page = QuestionPage(1, "shared-chat", listOf(question), revision = "pending", observedAt = 1000, canAnswer = true)
        var unchanged = false
        val api = object : WriteBoundaryApi(source) {
            override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> =
                if (unchanged) Reply(notModified = true) else Reply(page)
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
                unchanged = true
                return CommandResult(body.operationId, "accepted", "answer")
            }
        }
        val storage = WriteBoundaryStore(SavedState(serverUrl = "https://notices.invalid", session = source, selectedId = page.threadId))
        val dispatcher = StandardTestDispatcher(testScheduler)
        val owner = MobileSessionOwner({ api }, storage, { 1000 }, dispatcher)
        val observed = mutableListOf<QuestionPage>()
        val answered = mutableListOf<Triple<String, String, String>>()
        val c = MobileController(backgroundScope, dispatcher, { error("No audio requested") }, { 1000 }, owner,
            conversationNotifications = ConversationNotificationActions(
                questionsObserved = { _, _, value -> observed += value },
                questionAnswered = { _, _, id, q, turn -> answered += Triple(id, q, turn) }))
        try {
            runCurrent(); c.foreground(); runCurrent()
            assertEquals(page, observed.last())
            c.openHistoryQuestion(question.id, question.turnId); runCurrent()
            assertTrue(answered.isEmpty())
            val beforeAnswer = observed.size
            c.answerQuestion(question.id, "Yes")
            runCurrent()
            assertEquals(listOf(Triple(page.threadId, question.id, question.turnId)), answered)
            assertEquals("A 304 must not report the locally overlaid answer as a new source page.", beforeAnswer, observed.size)
            page = page.copy(questions = emptyList(), revision = "resolved", observedAt = 1100)
            unchanged = false
            c.refreshQuestions(); runCurrent()
            assertEquals(page, observed.last())
        } finally { c.background(); runCurrent() }
    }

    @Test fun lostLocalCommitAfterAcceptanceRetainsChoiceUntilExactReceiptWithoutReplay() = runTest {
        var fail = true
        val disk = object : PrivateStore {
            override suspend fun load() = SavedState()
            override suspend fun save(value: SavedState) {
                if (fail && value.pendingCommands.isEmpty()) throw java.io.IOException("No storage")
            }
        }
        val api = object : WriteBoundaryApi(writeSession("test")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sends += body
                return CommandResult(body.operationId, "accepted", "queue")
            }
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult {
                assertEquals(sends.single(), body)
                return CommandResult(body.operationId, "accepted", "queue")
            }
        }
        val h = DispatchHarness(api, backgroundScope, disk)
        val choice = ComposerSelection("model-a", pendingModelChoice = true)
        h.storage.value = h.storage.value.copy(composerSelections = mapOf(h.selected to choice))
        h.commands.submit("send", "queue"); runCurrent()
        assertTrue(h.acceptedNotifications.isEmpty())
        assertEquals(choice, h.storage.value.composerSelections[h.selected])
        assertEquals(api.sends.single(), h.storage.pendingCommand(h.selected)?.message)
        assertTrue(h.commands.state.value.uncertain)
        fail = false; h.commands.reconcileMessageReceipt(h.selected); runCurrent()
        assertEquals(false, h.storage.value.composerSelections[h.selected]?.pendingModelChoice)
        assertNull(h.storage.pendingCommand(h.selected))
        assertEquals(1, h.acceptedNotifications.size); assertEquals(1, api.sends.size)
    }

    @Test fun acceptanceUsesOnlyTheCompletedTurnsCapturedBeforeSendingEvenForARecoveredReceipt() = runTest {
        val api = object : WriteBoundaryApi(writeSession("test")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sends += body
                return CommandResult(body.operationId, "uncertain", "send")
            }
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult =
                CommandResult(body.operationId, "accepted", "queue")
        }
        val h = DispatchHarness(api, backgroundScope)
        try {
            h.completedTurns = listOf("earlier-completion")
            h.commands.submit("send", "queue")
            runCurrent()
            val saved = requireNotNull(h.storage.pendingCommand(h.selected))
            assertEquals(listOf("earlier-completion"), saved.completedBeforeSend)
            assertTrue(h.acceptedNotifications.isEmpty())
            val restored = WireJson.decodeFromString<PendingCommand>(WireJson.encodeToString(saved))
            assertEquals(saved.completedBeforeSend, restored.completedBeforeSend)
            h.storage.value = h.storage.value.copy(pendingCommands = mapOf(h.selected to restored))
            h.completedTurns = listOf("earlier-completion", "new-completion")
            h.commands.reconcileMessageReceipt(h.selected)
            runCurrent()
            assertEquals(listOf(h.selected to listOf("earlier-completion")), h.acceptedNotifications)
            assertNull(h.storage.pendingCommand(h.selected))
            assertEquals(1, api.sends.size)
        } finally { h.clear(); runCurrent() }
    }

    @Test fun reservationFailureNeverDispatchesAndRetryRetainsPayloadWhileConsumingOnlyItsFiles() = runTest {
        var refusing = true; var committed = SavedState()
        val disk = object : PrivateStore {
            override suspend fun load() = committed
            override suspend fun save(value: SavedState) { if (refusing) throw java.io.IOException("Synthetic reservation refusal"); committed = value }
        }
        val api = object : WriteBoundaryApi(writeSession("test")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                assertEquals(body, committed.pendingCommands[id]?.message)
                return super.send(token, id, body)
            }
        }
        val h = DispatchHarness(api, backgroundScope, disk)
        h.commands.submit("send", "queue"); runCurrent()
        assertTrue(api.sends.isEmpty()); assertTrue(h.commands.state.value.pendingSend); assertNotNull(h.commands.state.value.error)
        val original = h.storage.pendingCommand("shared-chat")!!.message!!
        h.model = "model-b"
        val extra = Attachment("extra", "later.txt", "text/plain", 11, Long.MAX_VALUE)
        h.storage.value = h.storage.value.copy(drafts = mapOf("shared-chat" to "Independent replacement"), attachments = h.storage.value.attachments + ("shared-chat" to h.storage.value.attachments["shared-chat"].orEmpty() + extra))
        refusing = false; h.commands.submit("send", "now"); runCurrent()
        assertEquals(listOf(original), api.sends); assertEquals("Independent replacement", h.storage.value.drafts["shared-chat"])
        assertEquals(listOf(extra), h.storage.value.attachments["shared-chat"]); assertNull(h.storage.pendingCommand("shared-chat")); h.clear()
    }

    @Test fun knownRefusalAllowsFreshIntentButUnknownResultRequiresExplicitReview() = runTest {
        for (unknown in listOf(false, true)) {
            var first = true
            val api = object : WriteBoundaryApi(writeSession("test")) {
                override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                    sends += body
                    if (first) { first = false; if (!unknown) throw ApiFailure(503, "Synthetic known refusal", true, "operation_storage_full"); return CommandResult(body.operationId, "uncertain", "send") }
                    return CommandResult(body.operationId, "accepted", "send")
                }
            }
            val h = DispatchHarness(api, backgroundScope)
            h.commands.submit("send", "queue"); runCurrent(); assertEquals(1, api.sends.size)
            assertEquals(unknown, h.commands.state.value.uncertain)
            if (unknown) {
                h.commands.submit("send", "queue"); runCurrent(); assertEquals(1, api.sends.size)
                h.commands.confirmReviewed(); assertEquals(1, h.saves)
            }
            h.commands.submit("send", "queue"); runCurrent()
            assertEquals(2, api.sends.size); assertNotEquals(api.sends[0].operationId, api.sends[1].operationId); assertNull(h.storage.pendingCommand("shared-chat")); h.clear()
        }
    }

    @Test fun retiredCommandCannotRemoveTheNextOwnersInFlightSlot() = runTest {
        val oldGate = CompletableDeferred<Unit>(); val newGate = CompletableDeferred<Unit>()
        val old = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sends += body; withContext(NonCancellable) { oldGate.await() }; return CommandResult(body.operationId, "accepted", "send") }
        }
        val fresh = object : WriteBoundaryApi(writeSession("new")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sends += body; newGate.await(); return CommandResult(body.operationId, "accepted", "send") }
        }
        val h = DispatchHarness(old, backgroundScope)
        try {
            h.commands.submit("send", "queue"); runCurrent(); h.commands.clear()
            h.storage.value = h.storage.value.copy(session = fresh.session, pendingCommands = emptyMap()); h.api = fresh
            h.commands.submit("send", "queue"); runCurrent(); oldGate.complete(Unit); runCurrent(); h.commands.submit("send", "queue"); runCurrent()
            assertEquals(1, fresh.sends.size); assertTrue(h.commands.state.value.running)
            newGate.complete(Unit); runCurrent(); assertFalse(h.commands.state.value.running)
        } finally { oldGate.complete(Unit); newGate.complete(Unit); h.clear(); runCurrent() }
    }

    @Test fun queueAdmissionWaitsForTheDurableReceiptAndPreservesAnInterveningDraft() = runTest {
        val allowWrite = CompletableDeferred<Unit>()
        var onDisk = SavedState()
        val disk = object : PrivateStore {
            override suspend fun load() = onDisk
            override suspend fun save(value: SavedState) {
                if (value.pendingQueueMutations.isNotEmpty()) allowWrite.await()
                onDisk = value
            }
        }
        val api = object : WriteBoundaryApi(writeSession("test")) {
            override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
                assertEquals(mutation, onDisk.pendingQueueMutations[id]?.request)
                return super.changeQueue(token, id, mutation)
            }
        }
        val h = DispatchHarness(api, backgroundScope, disk)
        try {
            h.queue.refresh(); runCurrent()
            h.queue.mutate("edit", "queued-row", "Original queue edit"); runCurrent()
            assertTrue(h.queue.state.value.mutating)
            assertTrue(api.changes.isEmpty())
            val receipt = h.storage.pendingQueueMutation(h.selected)?.request
            assertEquals("Original queue edit", receipt?.text)
            h.storage.value = h.storage.value.copy(drafts = mapOf(h.selected to "Independent new draft"))
            h.queue.mutate("edit", "queued-row", "Duplicate tap"); runCurrent()
            allowWrite.complete(Unit); runCurrent()
            assertEquals(listOf(receipt), api.changes)
            assertEquals("Independent new draft", onDisk.drafts[h.selected])
            assertNull(onDisk.pendingQueueMutations[h.selected])
        } finally { allowWrite.complete(Unit); h.clear(); runCurrent() }
    }

    @Test fun queueAdmissionIoFailureRetriesTheSameOperation() = runTest {
        var refusing = true
        var onDisk = SavedState()
        val disk = object : PrivateStore {
            override suspend fun load() = onDisk
            override suspend fun save(value: SavedState) {
                if (refusing) throw java.io.IOException("Synthetic disk failure")
                onDisk = value
            }
        }
        val api = WriteBoundaryApi(writeSession("test"))
        val h = DispatchHarness(api, backgroundScope, disk)
        h.queue.refresh(); runCurrent()
        h.queue.mutate("edit", "queued-row", "Original queue edit"); runCurrent()
        assertTrue(api.changes.isEmpty())
        assertTrue(h.queue.state.value.pending)
        assertEquals(1, h.storageErrors)
        val original = requireNotNull(h.storage.pendingQueueMutation(h.selected)).request
        refusing = false
        h.queue.retryMutation(); runCurrent()
        assertEquals(listOf(original), api.changes)
        assertNull(onDisk.pendingQueueMutations[h.selected])
        h.clear()
    }

    @Test fun queueAdmissionCapacityRefusalLeavesTheEditorAndNeverDispatches() = runTest {
        val api = WriteBoundaryApi(writeSession("test"))
        val disk = object : PrivateStore {
            override suspend fun load() = SavedState()
            override suspend fun save(value: SavedState) {
                if (value.pendingQueueMutations.isNotEmpty()) throw PrivateStateCapacityException()
            }
        }
        val h = DispatchHarness(api, backgroundScope, disk)
        h.queue.refresh(); runCurrent()
        h.queue.beginEdit("queued-row")
        h.queue.editText("Original queue edit")
        h.queue.saveEdit(); runCurrent()
        assertEquals("Original queue edit", h.queue.state.value.edit?.text)
        assertEquals("Original request", h.storage.value.drafts[h.selected])
        assertTrue(api.changes.isEmpty())
        assertNull(h.storage.pendingQueueMutation(h.selected))
        assertFalse(h.queue.state.value.mutating)
        assertFalse(h.queue.state.value.pending)
        assertTrue(h.queue.state.value.mutationError.orEmpty().contains("Local state is full"))
        h.clear()
    }

    @Test fun lateQueueReadCannotUndoAnAcceptedRichEditOrReleaseItsReplacement() = runTest {
        val staleGate = CompletableDeferred<Unit>(); val freshGate = CompletableDeferred<Unit>(); var reads = 0
        val original = producedRichQueuePage(); var currentPage = original
        val api = object : WriteBoundaryApi(writeSession("test")) {
            override suspend fun queue(token: String, id: String, revision: String?): Reply<QueuePage> {
                val number = ++reads
                if (number == 2) { withContext(NonCancellable) { staleGate.await() }; return Reply(original.copy(revision = "stale")) }
                if (number == 3) freshGate.await()
                return Reply(currentPage)
            }
            override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
                changes += mutation
                currentPage = currentPage.copy(items = currentPage.items.map { it.copy(message = it.message.copy(text = mutation.text!!)) }, revision = "accepted-edit")
                return currentPage
            }
        }
        val h = DispatchHarness(api, backgroundScope)
        try {
            h.queue.select(); h.queue.refresh(); runCurrent(); h.queue.beginEdit(original.items.single().id); h.queue.editText("Edited rich text")
            h.queue.refresh(); runCurrent(); h.queue.saveEdit(); runCurrent()
            assertEquals("accepted-edit", h.queue.state.value.page?.revision); assertNull(h.queue.state.value.edit)
            assertEquals(original.items.single().previewAttachments, h.queue.state.value.page?.items?.single()?.previewAttachments)
            assertEquals("Original request", h.storage.value.drafts["shared-chat"])
            h.queue.refresh(); runCurrent(); staleGate.complete(Unit); runCurrent()
            assertTrue(h.queue.state.value.busy); assertEquals("accepted-edit", h.queue.state.value.page?.revision)
            freshGate.complete(Unit); runCurrent(); assertTrue(h.queue.state.value.current); assertFalse(h.queue.state.value.busy); assertEquals(1, api.changes.size)
        } finally { staleGate.complete(Unit); freshGate.complete(Unit); h.clear(); runCurrent() }
    }

    @Test fun onlyTheMatchingReadReceiptSettlesUnknownQueueIntentWithoutDispatch() = runTest {
        var proofPage = producedRichQueuePage()
        val api = object : WriteBoundaryApi(writeSession("test")) { override suspend fun queue(token: String, id: String, revision: String?) = Reply(proofPage) }
        val h = DispatchHarness(api, backgroundScope)
        val pending = PendingQueueMutation(QueueMutation("original-operation", "old", "send_now", proofPage.items.single().id), uncertain = true)
        assertTrue(h.storage.reserveQueueMutation("shared-chat", pending)); h.queue.select()
        proofPage = proofPage.copy(reconciledOperations = listOf(QueueResolution("other-operation", "accepted")))
        h.queue.refresh(); runCurrent(); assertTrue(h.queue.state.value.uncertain)
        proofPage = proofPage.copy(revision = "matching-receipt", reconciledOperations = listOf(QueueResolution(pending.request.operationId, "delivered")))
        h.queue.refresh(); runCurrent()
        assertFalse(h.queue.state.value.pending); assertNull(h.storage.pendingQueueMutation("shared-chat")); assertTrue(api.changes.isEmpty()); h.clear()
    }

    @Test fun queueReceiptSaveFailureKeepsExactRecoveryForTheNextRefresh() = runTest {
        val thread = "shared-chat"
        val original = producedRichQueuePage()
        val pending = PendingQueueMutation(QueueMutation("original-operation", original.revision, "send_now", original.items.single().id), uncertain = true)
        val other = PendingQueueMutation(QueueMutation("other-operation", "other-revision", "remove", "other-item"))
        var proofPage = original
        var onDisk = SavedState()
        var refusing = true
        val allowSettlement = CompletableDeferred<Unit>()
        val settlementEntered = CompletableDeferred<Unit>()
        val disk = object : PrivateStore {
            override suspend fun load() = onDisk
            override suspend fun save(value: SavedState) {
                if (onDisk.pendingQueueMutations[thread] == pending && thread !in value.pendingQueueMutations) {
                    if (refusing) throw java.io.IOException("Synthetic queue receipt save failure")
                    settlementEntered.complete(Unit)
                    allowSettlement.await()
                }
                onDisk = value
            }
        }
        val api = object : WriteBoundaryApi(writeSession("test")) {
            override suspend fun queue(token: String, id: String, revision: String?) = Reply(proofPage)
        }
        val h = DispatchHarness(api, backgroundScope, disk)
        try {
            assertTrue(h.storage.reserveQueueMutation(thread, pending))
            assertTrue(h.storage.reserveQueueMutation("other-chat", other))
            h.queue.select(); h.queue.refresh(); runCurrent()
            assertEquals(original, h.queue.state.value.page)

            proofPage = original.copy(items = emptyList(), revision = "matching-receipt",
                reconciledOperations = listOf(QueueResolution(pending.request.operationId, "delivered")))
            h.queue.refresh(); runCurrent()
            assertEquals(pending, onDisk.pendingQueueMutations[thread])
            assertEquals("A failed receipt save must retain the exact in-memory reservation", pending, h.storage.pendingQueueMutation(thread))
            assertTrue(h.queue.state.value.pending)
            assertTrue(h.queue.state.value.uncertain)
            assertEquals(original, h.queue.state.value.page)
            assertNotNull(h.queue.state.value.error)

            refusing = false
            h.queue.refresh(); runCurrent()
            assertTrue(settlementEntered.isCompleted)
            assertTrue(h.queue.state.value.pending)
            assertTrue(h.queue.state.value.uncertain)
            assertEquals(pending, onDisk.pendingQueueMutations[thread])
            val newAttachments = h.storage.attachments(thread) + Attachment("extra", "later.txt", "text/plain", 12, Long.MAX_VALUE)
            h.storage.value = h.storage.value.copy(drafts = h.storage.value.drafts + (thread to "Independent draft"),
                attachments = h.storage.value.attachments + (thread to newAttachments))
            allowSettlement.complete(Unit); runCurrent()

            assertEquals(mapOf("other-chat" to other), onDisk.pendingQueueMutations)
            assertNull(h.storage.pendingQueueMutation(thread))
            assertFalse(h.queue.state.value.pending)
            assertFalse(h.queue.state.value.uncertain)
            assertTrue(h.queue.state.value.current)
            assertNull(h.queue.state.value.error)
            assertEquals(proofPage, h.queue.state.value.page)
            assertEquals("Independent draft", onDisk.drafts[thread])
            assertEquals(newAttachments, onDisk.attachments[thread])
            assertEquals(thread, onDisk.selectedId)
            assertTrue(api.changes.isEmpty())
            assertTrue(api.sends.isEmpty())
        } finally { allowSettlement.complete(Unit); h.clear(); runCurrent() }
    }

    @Test fun retiredQueueMutationCannotRemoveTheNextOwnersInFlightSlot() = runTest {
        val oldGate = CompletableDeferred<Unit>(); val newGate = CompletableDeferred<Unit>()
        val old = object : WriteBoundaryApi(writeSession("old")) { override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage { changes += mutation; withContext(NonCancellable) { oldGate.await() }; return page } }
        val fresh = object : WriteBoundaryApi(writeSession("new")) { override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage { changes += mutation; newGate.await(); return page } }
        val h = DispatchHarness(old, backgroundScope)
        try {
            h.queue.refresh(); runCurrent(); h.queue.mutate("edit", "queued-row", "Old edit"); runCurrent(); h.queue.clear()
            h.storage.value = h.storage.value.copy(session = fresh.session, pendingQueueMutations = emptyMap()); h.api = fresh
            h.queue.refresh(); runCurrent(); h.queue.mutate("edit", "queued-row", "New edit"); runCurrent()
            oldGate.complete(Unit); runCurrent(); h.queue.retryMutation(); runCurrent()
            assertEquals(1, fresh.changes.size); assertTrue(h.queue.state.value.mutating)
            newGate.complete(Unit); runCurrent(); assertFalse(h.queue.state.value.mutating)
        } finally { oldGate.complete(Unit); newGate.complete(Unit); h.clear(); runCurrent() }
    }

    @Test fun currentWriteRevocationRetiresBothFeaturesWithoutCancellingDurableCleanup() = runTest {
        for (command in listOf(true, false)) {
            val api = object : WriteBoundaryApi(writeSession("test")) {
                override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult = throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked")
                override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage = throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked")
            }
            val h = DispatchHarness(api, backgroundScope); var completed = false
            h.onRevoke = {
                val origin = currentCoroutineContext()[Job]; h.commands.clear(origin); h.queue.clear(origin)
                h.storage.value = SavedState(); delay(1); h.storage.persist(); completed = true
            }
            if (command) h.commands.submit("send", "queue") else { h.queue.refresh(); runCurrent(); h.queue.mutate("edit", "queued-row", "Edited") }
            runCurrent(); advanceTimeBy(2); runCurrent()
            assertTrue(completed); assertNull(h.storage.value.session); assertFalse(h.commands.state.value.running); assertFalse(h.queue.state.value.mutating); h.clear()
        }
    }
}
