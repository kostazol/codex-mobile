package dev.codex.mobile

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.jsonObject
import org.junit.Assert.*
import org.junit.Test

private val sharedQueueCaps = Capabilities(messageQueue = true)
private fun queueSession() = Session(1, "test-server", "test-account", sharedQueueCaps, "test-device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
internal class SharedQueueStore(var value: SavedState = SavedState(serverUrl = "https://example.com", session = queueSession(), selectedId = "parent", drafts = mapOf("parent" to "Unrelated draft"))) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}
internal class SharedQueueApi : MobileApi {
    private fun item(id: String, text: String, sendNow: Boolean = true) = QueueItem(id, MessageRequest(id, text, null, null), emptyList(), "queued", createdAt = 1, canSendNow = sendNow)
    var page = QueuePage(1, "parent", listOf(item("desktop-item", "Desktop input"), item("mobile-item", "Mobile input")), "revision-one", 1, source = "codex", legacyItems = listOf(item("saved-item", "Paused old draft", false)))
    val mutations = mutableListOf<QueueMutation>()
    var beforeMutation: ((QueueMutation) -> Unit)? = null
    var sends = 0
    override suspend fun pair(secret: String, operationId: String) = queueSession()
    override suspend fun refresh(token: String, operationId: String) = queueSession()
    override suspend fun identity(token: String) = Identity(1, "test-server", "test-account", sharedQueueCaps)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("parent", "Shared queue", 1, "running")), revision = "list", observedAt = 1, activityCoverage = "observed"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1))
    override suspend fun queue(token: String, id: String, revision: String?) = Reply(page)
    override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
        mutations += mutation
        beforeMutation?.invoke(mutation)
        page = when (mutation.action) {
            "send_now", "remove" -> page.copy(items = page.items.filterNot { it.id == mutation.itemId })
            "migrate" -> page.copy(items = page.items + page.legacyItems.single().copy(canSendNow = true), legacyItems = emptyList())
            "send_saved_now" -> page.copy(legacyItems = emptyList())
            "remove_saved" -> page.copy(legacyItems = emptyList())
            else -> page
        }.copy(revision = "revision-${mutations.size}")
        return page
    }
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sends++; error("Queued item must not be copied into composer send") }
    override suspend fun logout(token: String) {}
}

@OptIn(ExperimentalCoroutinesApi::class)
class SharedQueueStateTest {
    private fun anotherChat(api: SharedQueueApi): MobileApi = object : MobileApi by api {
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(),
            listOf(Chat("parent", "Shared queue", 1, "running"), Chat("other", "Other queue", 1, "idle")),
            revision = "list-two", observedAt = 1, activityCoverage = "observed"))
        override suspend fun queue(token: String, id: String, revision: String?) = if (id == "parent") api.queue(token, id, revision)
            else Reply(QueuePage(1, id, emptyList(), "other-revision", 1))
    }

    @Test fun oversizedTextStaysEditableButCannotReplaceTheSavedDraftOrReachThePc() = runTest {
        val api = SharedQueueApi()
        val caps = sharedQueueCaps.copy(composer = true, commands = true)
        val sent = mutableListOf<MessageRequest>()
        val peer = object : MobileApi by api {
            override suspend fun identity(token: String) = Identity(1, "test-server", "test-account", caps)
            override suspend fun composer(token: String, id: String) = ComposerOptions(canSend = true)
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sent += body
                return CommandResult(body.operationId, "accepted", "send")
            }
        }
        val store = SharedQueueStore().apply { value = value.copy(session = queueSession().copy(capabilities = caps)) }
        val c = MobileController({ peer }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.refreshComposer(); runCurrent()
        val exact = "a".repeat(15_998) + "\uD83C\uDF0D"
        val pasted = "X$exact"
        c.draft("Before paste")
        for (invalid in listOf(pasted, "a".repeat(15_999) + '\uD83C', "\uDF0D")) {
            c.draft(invalid)
            assertEquals(invalid, c.state.value.draft)
            c.send(); c.sendNow(); runCurrent()
            assertTrue(sent.isEmpty())
            assertFalse(c.state.value.pendingSend)
        }
        c.background(); advanceTimeBy(200); runCurrent()
        val restored = MobileController({ peer }, store, backgroundScope) { 1000 }
        runCurrent(); restored.foreground(); runCurrent()
        assertEquals("Before paste", restored.state.value.draft)
        restored.draft(exact)
        restored.send(); runCurrent()
        assertEquals(exact, sent.single().text)
        restored.background()
    }

    @Test fun oversizedQueueEditDoesNotChangeTheItemOrTheIndependentDraft() = runTest {
        val api = SharedQueueApi()
        val c = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.beginQueueEdit("desktop-item")
        val pasted = "a".repeat(15_999) + "\uD83C\uDF0D"
        c.queueEditText(pasted)
        assertEquals(pasted, c.state.value.queueEdit?.text)
        assertFalse(c.state.value.queueEditCanSave)
        c.saveQueueEdit(); runCurrent()
        assertTrue(api.mutations.isEmpty())
        c.queueEditText(pasted.drop(1))
        assertTrue(c.state.value.queueEditCanSave)
        c.saveQueueEdit(); runCurrent()
        assertEquals(pasted.drop(1), api.mutations.single().text)
        assertEquals("Unrelated draft", c.state.value.draft)
        c.background()
    }

    @Test fun queuedActionReturnsWhenCurrentNativeRowAcquiresSendAuthority() = runTest {
        val api = SharedQueueApi()
        val capabilities = sharedQueueCaps.copy(composer = true)
        val peer = object : MobileApi by api {
            override suspend fun identity(token: String) = Identity(1, "test-server", "test-account", capabilities)
            override suspend fun composer(token: String, id: String) = ComposerOptions(queueOnly = true, canSend = true)
        }
        val store = SharedQueueStore().apply { value = value.copy(session = queueSession().copy(capabilities = capabilities)) }
        val pending = api.page.items.first().copy(id = "local-pending", canMutate = false, canSendNow = false)
        api.page = api.page.copy(items = listOf(pending), revision = "desktop-pending")
        val controller = MobileController({ peer }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        controller.refreshComposer(); runCurrent()
        assertTrue(controller.state.value.composer?.queueOnly == true)
        controller.sendQueuedNow(pending.id); runCurrent()
        assertTrue(api.mutations.isEmpty())

        val native = pending.copy(id = "native-row", canMutate = true, canSendNow = true)
        api.page = api.page.copy(items = listOf(native), revision = "native-current")
        controller.refreshQueue(); runCurrent()
        controller.sendQueuedNow(pending.id); runCurrent()
        assertTrue(api.mutations.isEmpty())
        controller.sendQueuedNow(native.id); runCurrent()

        val request = api.mutations.single()
        assertEquals("send_now", request.action)
        assertEquals(native.id, request.itemId)
        assertEquals("native-current", request.expectedRevision)
        assertTrue(controller.state.value.queue?.items.orEmpty().isEmpty())
        assertEquals("Unrelated draft", controller.state.value.draft)
        assertEquals(0, api.sends)
        controller.background()
    }

    @Test fun desktopManagedRowsKeepTheirPositionAndFenceStaleEditorAndRecoveryActions() = runTest {
        val store = SharedQueueStore()
        val api = SharedQueueApi()
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.beginQueueEdit("desktop-item"); c.queueEditText("Keep this edited text")
        api.page = api.page.copy(revision = "read-only", items = api.page.items.map {
            if (it.id == "desktop-item") it.copy(canMutate = false) else it
        }, legacyItems = api.page.legacyItems.map { it.copy(canMutate = false, canSendNow = true) })
        c.refreshQueue(); runCurrent()
        assertFalse(c.state.value.queueEditCanSave)
        c.saveQueueEdit(); runCurrent()
        assertEquals("Keep this edited text", c.state.value.queueEdit?.text)
        c.cancelQueueEdit()
        c.beginQueueEdit("desktop-item")
        c.editQueued("desktop-item", "Stale edit")
        c.moveQueued("desktop-item", 1)
        c.moveQueued("mobile-item", 0)
        c.removeQueued("desktop-item")
        c.removeQueuedAfterReview("desktop-item")
        c.sendQueuedNow("desktop-item")
        c.migrateQueued("saved-item")
        c.sendSavedQueuedNow("saved-item")
        c.removeSavedQueued("saved-item")
        c.removeSavedQueued("saved-item", reviewed = true)
        runCurrent()
        assertNull(c.state.value.queueEdit)
        assertTrue(api.mutations.isEmpty())
        assertTrue(store.value.pendingQueueMutations.isEmpty())
        assertEquals("Unrelated draft", c.state.value.draft)
        c.removeQueued("mobile-item"); runCurrent()
        assertEquals("mobile-item", api.mutations.single().itemId)
        c.background()
    }

    @Test fun queueMoveUsesWireOrderCompletenessWithLegacyTruncationFallback() = runTest {
        data class Case(val orderComplete: Boolean?, val truncated: Boolean, val canMove: Boolean)
        val cases = listOf(
            Case(orderComplete = true, truncated = true, canMove = true),
            Case(orderComplete = false, truncated = false, canMove = false),
            Case(orderComplete = null, truncated = true, canMove = false),
            Case(orderComplete = null, truncated = false, canMove = true),
        )
        val results = cases.map { case ->
            val api = SharedQueueApi()
            val original = api.page.copy(truncated = case.truncated)
            val encoded = WireJson.encodeToJsonElement(QueuePage.serializer(), original).jsonObject
            val wire = if (case.orderComplete == null) encoded else JsonObject(encoded + ("orderComplete" to JsonPrimitive(case.orderComplete)))
            api.page = WireJson.decodeFromJsonElement(QueuePage.serializer(), wire)
            val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
            try {
                runCurrent(); controller.foreground(); runCurrent()
                assertTrue(controller.state.value.queueCurrent)
                controller.moveQueued("mobile-item", 0); runCurrent()
                if (api.mutations.isNotEmpty()) {
                    val move = api.mutations.single()
                    assertEquals("move", move.action)
                    assertEquals("mobile-item", move.itemId)
                    assertEquals(0, move.index)
                    assertEquals(original.revision, move.expectedRevision)
                }
                assertEquals("Unrelated draft", controller.state.value.draft)
                api.mutations.isNotEmpty()
            } finally { controller.background(); runCurrent() }
        }
        assertEquals(cases.map { it.canMove }, results)
    }

    @Test fun readOnlyVerificationRefusalDoesNotRequireReviewAndFreshRecoverySendsOnlyOnce() = runTest {
        val store = SharedQueueStore()
        val api = SharedQueueApi().apply { page = page.copy(legacyItems = page.legacyItems.map { it.copy(canSendNow = true) }) }
        api.beforeMutation = {
            if (api.mutations.size == 1) {
                api.page = api.page.copy(revision = "checking", legacyItems = api.page.legacyItems.map { it.copy(state = "uncertain", canSendNow = false) })
                throw ApiFailure(409, "Delivery verification is still in progress. Nothing was sent.", code = "queue_conflict")
            }
        }
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        controller.sendSavedQueuedNow("saved-item"); runCurrent()
        assertFalse(controller.state.value.pendingQueueMutation); assertFalse(controller.state.value.queueMutationUncertain)
        assertTrue(store.value.pendingQueueMutations.isEmpty()); assertEquals(1, api.mutations.size)
        controller.sendSavedQueuedNow("saved-item"); runCurrent(); assertEquals(1, api.mutations.size)
        api.page = api.page.copy(revision = "verified-absent", legacyItems = api.page.legacyItems.map { it.copy(state = "queued", canSendNow = true) })
        controller.refreshQueue(); runCurrent(); controller.sendSavedQueuedNow("saved-item"); runCurrent()
        assertEquals(2, api.mutations.size); assertNotEquals(api.mutations[0].operationId, api.mutations[1].operationId)
        assertTrue(controller.state.value.queue!!.legacyItems.isEmpty()); assertFalse(controller.state.value.pendingQueueMutation)
        controller.sendSavedQueuedNow("saved-item"); runCurrent(); assertEquals(2, api.mutations.size)
        assertEquals("Unrelated draft", controller.state.value.draft); assertEquals(0, api.sends)
        controller.background(); runCurrent()
    }
    @Test fun verifiedDeliveryReceiptClearsOnlyMatchingUncertainOperationWithoutReplayAndSurvivesRelaunch() = runTest {
        for (outcome in listOf("accepted", "queued", "delivered", "recoverable")) {
            val operation = QueueMutation("uncertain-operation", "old-revision", "send_now", "desktop-item")
            val store = SharedQueueStore(SavedState(serverUrl = "https://example.com", session = queueSession(), selectedId = "parent", drafts = mapOf("parent" to "Unrelated draft"), pendingQueueMutations = mapOf("parent" to PendingQueueMutation(operation, uncertain = true))))
            val api = SharedQueueApi()
            val controller = MobileController({ api }, store, backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent()
            assertTrue(controller.state.value.pendingQueueMutation)
            api.page = api.page.copy(revision = "unrelated-receipt", reconciledOperations = listOf(QueueResolution("different-operation", outcome)))
            controller.refreshQueue(); runCurrent(); assertTrue(controller.state.value.pendingQueueMutation)
            api.page = api.page.copy(revision = "verified", reconciledOperations = listOf(QueueResolution(operation.operationId, outcome)))
            controller.refreshQueue(); runCurrent()
            assertFalse(controller.state.value.pendingQueueMutation); assertFalse(controller.state.value.queueMutationUncertain)
            assertNull(controller.state.value.queueMutationError); assertEquals("Unrelated draft", controller.state.value.draft)
            controller.background(); runCurrent()
            assertTrue(store.value.pendingQueueMutations.isEmpty()); assertTrue(api.mutations.isEmpty()); assertEquals(0, api.sends)
            val restored = MobileController({ api }, store, backgroundScope) { 1000 }
            runCurrent(); restored.foreground(); runCurrent(); assertFalse(restored.state.value.pendingQueueMutation); restored.background()
        }
    }
    @Test fun recoverableEditReceiptInDirectReplyRetainsEditorAndIndependentDraft() = runTest {
        val store = SharedQueueStore()
        val api = SharedQueueApi()
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        api.beforeMutation = { request ->
            val original = api.page.items.single { it.id == request.itemId }
            api.page = api.page.copy(items = api.page.items - original,
                legacyItems = api.page.legacyItems + original.copy(id = "claimed-edit", canSendNow = false),
                reconciledOperations = listOf(QueueResolution(request.operationId, "recoverable")))
        }
        controller.beginQueueEdit("desktop-item"); controller.queueEditText("Keep my new text")
        controller.saveQueueEdit(); runCurrent()
        assertEquals("Keep my new text", controller.state.value.queueEdit?.text)
        assertEquals(QUEUE_EDIT_RECOVERABLE, controller.state.value.queueMutationError)
        assertFalse(controller.state.value.queueEditCanSave)
        assertEquals("Unrelated draft", controller.state.value.draft)
        assertFalse(controller.state.value.pendingQueueMutation)
        assertTrue(store.value.pendingQueueMutations.isEmpty())
        assertEquals(1, api.mutations.size); assertEquals(0, api.sends)
        controller.background()
    }

    @Test fun submittedQueueCorrectionSurvivesNavigationAndRestartUntilRecoveredAndDiscarded() = runTest {
        val store = SharedQueueStore()
        val api = SharedQueueApi()
        val peer = anotherChat(api)
        val controller = MobileController({ peer }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        api.beforeMutation = { throw java.io.IOException("Response lost") }
        controller.beginQueueEdit("desktop-item"); controller.queueEditText("Correction I submitted")
        controller.saveQueueEdit(); runCurrent()
        val operation = api.mutations.single()
        assertEquals(operation.operationId, store.value.submittedQueueEdits.getValue("parent").operationId)
        assertTrue(controller.state.value.queueMutationUncertain)
        controller.select("other"); runCurrent(); assertNull(controller.state.value.queueEdit)
        controller.select("parent"); runCurrent()
        assertEquals("Correction I submitted", controller.state.value.queueEdit?.text)
        assertFalse(controller.state.value.queueEditCanSave)
        controller.background(); advanceTimeBy(150); runCurrent()

        val restoredStore = SharedQueueStore(WireJson.decodeFromString<SavedState>(WireJson.encodeToString(privateStateForWrite(store.value, 1000))))
        val original = api.page.items.first()
        api.page = api.page.copy(items = api.page.items - original,
            legacyItems = api.page.legacyItems + original.copy(id = "claimed-edit", canSendNow = false),
            revision = "recovered", reconciledOperations = listOf(QueueResolution(operation.operationId, "recoverable")))
        val restored = MobileController({ peer }, restoredStore, backgroundScope) { 1000 }
        runCurrent(); restored.foreground(); runCurrent()
        assertFalse(restored.state.value.pendingQueueMutation)
        assertEquals("Correction I submitted", restored.state.value.queueEdit?.text)
        assertEquals(QUEUE_EDIT_RECOVERABLE, restored.state.value.queueEditError)
        assertTrue(restoredStore.value.submittedQueueEdits.getValue("parent").editor.recoveryRequired)
        assertEquals("Unrelated draft", restored.state.value.draft)
        restored.queueEditText("Cannot replace a recovered correction")
        assertEquals("Correction I submitted", restored.state.value.queueEdit?.text)
        restored.saveQueueEdit(); runCurrent()
        assertEquals(listOf(operation), api.mutations)
        restored.background(); advanceTimeBy(150); runCurrent()

        val recovered = MobileController({ peer }, restoredStore, backgroundScope) { 1000 }
        runCurrent(); recovered.foreground(); runCurrent()
        assertEquals("Correction I submitted", recovered.state.value.queueEdit?.text)
        assertFalse(recovered.state.value.queueEditCanSave)
        recovered.cancelQueueEdit(); runCurrent()
        assertNull(recovered.state.value.queueEdit); assertTrue(restoredStore.value.submittedQueueEdits.isEmpty())
        assertEquals("Unrelated draft", recovered.state.value.draft)
        recovered.background(); advanceTimeBy(150); runCurrent()
        val discarded = MobileController({ peer }, restoredStore, backgroundScope) { 1000 }
        runCurrent(); discarded.foreground(); runCurrent(); assertNull(discarded.state.value.queueEdit)
        assertEquals(listOf(operation), api.mutations); assertEquals(0, api.sends); discarded.background()
    }

    @Test fun explicitQueueEditorCancellationKeepsPendingOperationButNeverRestoresItsCorrection() = runTest {
        val store = SharedQueueStore()
        val api = SharedQueueApi()
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        api.beforeMutation = { throw java.io.IOException("Response lost") }
        controller.beginQueueEdit("desktop-item"); controller.queueEditText("Submitted then explicitly dismissed")
        controller.saveQueueEdit(); runCurrent()
        val operation = api.mutations.single()
        controller.cancelQueueEdit(); runCurrent()
        assertNull(controller.state.value.queueEdit)
        assertTrue(controller.state.value.pendingQueueMutation)
        assertEquals(operation, store.value.pendingQueueMutations.getValue("parent").request)
        assertTrue(store.value.submittedQueueEdits.isEmpty())
        controller.background(); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); restored.foreground(); runCurrent()
        assertNull(restored.state.value.queueEdit); assertTrue(restored.state.value.pendingQueueMutation)
        api.page = api.page.copy(revision = "recoverable-after-dismissal", reconciledOperations = listOf(QueueResolution(operation.operationId, "recoverable")))
        restored.refreshQueue(); runCurrent()
        assertNull(restored.state.value.queueEdit); assertFalse(restored.state.value.pendingQueueMutation)
        assertTrue(store.value.submittedQueueEdits.isEmpty())
        assertEquals("Unrelated draft", restored.state.value.draft)
        assertEquals(listOf(operation), api.mutations); assertEquals(0, api.sends); restored.background()
    }

    @Test fun recoverableDirectQueueEditReplyWhileAnotherChatIsSelectedKeepsSubmittedCorrection() = runTest {
        val store = SharedQueueStore()
        val api = SharedQueueApi()
        val allowResponse = CompletableDeferred<Unit>()
        val entered = CompletableDeferred<Unit>()
        val selection = anotherChat(api)
        val peer = object : MobileApi by selection {
            override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
                entered.complete(Unit); allowResponse.await()
                return api.changeQueue(token, id, mutation)
            }
        }
        api.beforeMutation = { operation ->
            val original = api.page.items.first()
            api.page = api.page.copy(items = api.page.items - original,
                legacyItems = api.page.legacyItems + original.copy(id = "claimed-edit", canSendNow = false),
                reconciledOperations = listOf(QueueResolution(operation.operationId, "recoverable")))
        }
        val controller = MobileController({ peer }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        try {
            controller.beginQueueEdit("desktop-item"); controller.queueEditText("In flight correction")
            controller.saveQueueEdit(); runCurrent(); assertTrue(entered.isCompleted)
            controller.select("other"); runCurrent(); assertNull(controller.state.value.queueEdit)
            allowResponse.complete(Unit); runCurrent()
            assertNull(controller.state.value.queueEdit); assertTrue(store.value.pendingQueueMutations.isEmpty())
            assertTrue(store.value.submittedQueueEdits.getValue("parent").editor.recoveryRequired)
            controller.select("parent"); runCurrent()
            assertEquals("In flight correction", controller.state.value.queueEdit?.text)
            assertEquals(QUEUE_EDIT_RECOVERABLE, controller.state.value.queueEditError)
            assertFalse(controller.state.value.queueEditCanSave)
            assertEquals("Unrelated draft", controller.state.value.draft)
            assertEquals(1, api.mutations.size); assertEquals(0, api.sends)
        } finally { allowResponse.complete(Unit); controller.background() }
    }

    @Test fun aLostEditResponseSettlesOnlyTheExactEditorAfterDesktopReplacesTheItemId() = runTest {
        for (outcome in listOf("accepted", "queued", "delivered", "recoverable")) {
            val store = SharedQueueStore()
            val api = SharedQueueApi()
            val controller = MobileController({ api }, store, backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent()
            api.beforeMutation = { throw java.io.IOException("Response lost") }
            controller.beginQueueEdit("desktop-item"); controller.queueEditText("Updated text")
            controller.saveQueueEdit(); runCurrent()
            val operation = api.mutations.single()
            assertTrue(controller.state.value.queueMutationUncertain)
            api.page = api.page.copy(items = api.page.items.map {
                if (it.id == operation.itemId) it.copy(id = operation.operationId,
                    message = it.message.copy(operationId = operation.operationId, text = "Updated text")) else it
            }, revision = "replaced", reconciledOperations = listOf(QueueResolution("other", "accepted")))
            controller.refreshQueue(); runCurrent()
            assertEquals("Updated text", controller.state.value.queueEdit?.text)
            assertTrue(controller.state.value.pendingQueueMutation)
            api.page = api.page.copy(revision = "verified", reconciledOperations = listOf(QueueResolution(operation.operationId, outcome)))
            controller.refreshQueue(); runCurrent()
            assertFalse(controller.state.value.pendingQueueMutation)
            assertFalse(controller.state.value.queueMutationUncertain)
            if (outcome == "recoverable") {
                assertEquals("Updated text", controller.state.value.queueEdit?.text)
                assertEquals(QUEUE_EDIT_RECOVERABLE, controller.state.value.queueMutationError)
                assertFalse(controller.state.value.queueEditCanSave)
            } else {
                assertNull(controller.state.value.queueEdit)
                assertNull(controller.state.value.queueMutationError)
            }
            assertEquals("Unrelated draft", controller.state.value.draft)
            assertTrue(store.value.pendingQueueMutations.isEmpty())
            assertEquals(listOf(operation), api.mutations); assertEquals(0, api.sends)
            controller.background(); runCurrent()
        }
    }

    @Test fun unknownSendNowOutcomeRequiresReviewBeforeRemovalWithoutSendingAgain() = runTest {
        val store = SharedQueueStore()
        val api = SharedQueueApi().apply { page = page.copy(legacyItems = emptyList()) }
        api.beforeMutation = { mutation ->
            if (mutation.action == "send_now") {
                api.page = api.page.copy(items = api.page.items.map { if (it.id == mutation.itemId) it.copy(state = "uncertain", canSendNow = false) else it }, revision = "uncertain-outcome")
                throw ApiFailure(504, "The command outcome is unknown. Check the conversation before removing it.", code = "command_outcome_unknown")
            }
        }
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.sendQueuedNow("desktop-item"); runCurrent()
        assertTrue("An explicit unknown outcome must expose delivery review instead of endless retry", c.state.value.queueMutationUncertain)
        assertTrue(c.state.value.pendingQueueMutation)
        assertTrue(store.value.pendingQueueMutations["parent"]!!.uncertain)
        c.retryQueueMutation(); runCurrent()
        assertEquals("An uncertain receipt cannot trigger another Send now", listOf("send_now"), api.mutations.map { it.action })

        c.refreshQueue(); runCurrent()
        assertTrue(c.state.value.queueCurrent)
        assertEquals("uncertain", c.state.value.queue!!.items.first().state)
        c.removeQueued("desktop-item"); runCurrent()
        assertEquals(1, api.mutations.size)
        c.confirmQueueMutationReviewed(); runCurrent()
        assertFalse(c.state.value.pendingQueueMutation); assertFalse(c.state.value.queueMutationUncertain)
        c.removeQueued("desktop-item"); runCurrent()
        assertEquals("The uncertain row still needs explicit reviewed removal", 1, api.mutations.size)
        c.removeQueuedAfterReview("desktop-item"); runCurrent()
        assertEquals(listOf("send_now", "remove"), api.mutations.map { it.action })
        assertEquals(listOf("mobile-item"), c.state.value.queue!!.items.map { it.id })
        assertTrue(store.value.pendingQueueMutations.isEmpty())
        assertEquals("Unrelated draft", c.state.value.draft); assertEquals(0, api.sends)
        c.background()
    }
    @Test fun sharedQueueSendNowUsesOriginalQueuedOrFailedItemWithoutChangingOtherRows() = runTest {
        for (itemState in listOf("queued", "failed")) {
            val api = SharedQueueApi().apply { page = page.copy(
                items = page.items.mapIndexed { index, item -> if (index == 0) item.copy(state = itemState, canSendNow = true) else item }, legacyItems = emptyList()) }
            val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent()
            controller.sendQueuedNow("desktop-item"); runCurrent()
            assertEquals("Mobile queue Send now must claim the existing item", listOf("send_now"), api.mutations.map { it.action })
            assertEquals("desktop-item", api.mutations.single().itemId)
            assertEquals(listOf("mobile-item"), controller.state.value.queue!!.items.map { it.id })
            assertEquals("Unrelated draft", controller.state.value.draft); assertEquals(0, api.sends)
            controller.background()
        }
        for ((itemState, allowed) in listOf("queued" to false, "failed" to false, "uncertain" to true, "dispatching" to true)) {
            val api = SharedQueueApi().apply { page = page.copy(items = page.items.map { it.copy(state = itemState, canSendNow = allowed) }, legacyItems = emptyList()) }
            val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent(); controller.sendQueuedNow("desktop-item"); runCurrent()
            assertTrue("$itemState without settled Send now capability must not dispatch", api.mutations.isEmpty())
            assertEquals(0, api.sends); controller.background()
        }
    }
    @Test fun failedSavedMessagesPermitOnlyExplicitAdvertisedRecovery() = runTest {
        for (action in listOf("migrate", "send_saved_now")) {
            val api = SharedQueueApi().apply { page = page.copy(legacyItems = page.legacyItems.map { it.copy(state = "failed", canSendNow = true) }) }
            val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent()
            assertTrue(api.mutations.isEmpty())
            if (action == "migrate") controller.migrateQueued("saved-item") else controller.sendSavedQueuedNow("saved-item")
            runCurrent()
            assertEquals("Failed saved message must use its explicit recovery operation", listOf(action), api.mutations.map { it.action })
            assertEquals("saved-item", api.mutations.single().itemId)
            assertTrue(controller.state.value.queue!!.legacyItems.isEmpty())
            assertEquals("Unrelated draft", controller.state.value.draft); assertEquals(0, api.sends)
            controller.background()
        }
        for ((state, allowed) in listOf("failed" to false, "uncertain" to true, "dispatching" to true)) {
            val api = SharedQueueApi().apply { page = page.copy(legacyItems = page.legacyItems.map { it.copy(state = state, canSendNow = allowed) }) }
            val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent()
            controller.migrateQueued("saved-item"); controller.sendSavedQueuedNow("saved-item"); runCurrent()
            assertTrue("$state must not be recovered without an allowed settled outcome", api.mutations.isEmpty())
            assertEquals(0, api.sends); controller.background()
        }
    }

    @Test fun queueOnlyRetriesOnlyTheStillAuthorizedSavedMigration() = runTest {
        data class Case(val action: String, val flagged: Boolean, val revision: String, val retries: Boolean = false)
        for (case in listOf(
            Case("migrate", true, "revision-one", retries = true),
            Case("migrate", false, "revision-one"),
            Case("migrate", true, "stale-revision"),
            Case("send_saved_now", true, "revision-one"),
        )) {
            val capabilities = sharedQueueCaps.copy(composer = true)
            val api = SharedQueueApi().apply {
                page = page.copy(legacyItems = page.legacyItems.map {
                    it.copy(canSendNow = true, canRestoreToSharedQueue = case.flagged)
                })
            }
            val peer = object : MobileApi by api {
                override suspend fun identity(token: String) = Identity(1, "test-server", "test-account", capabilities)
                override suspend fun composer(token: String, id: String) = ComposerOptions(queueOnly = true, canSend = true)
            }
            val request = QueueMutation("saved-operation", case.revision, case.action, "saved-item")
            val store = SharedQueueStore().apply {
                value = value.copy(session = queueSession().copy(capabilities = capabilities),
                    pendingQueueMutations = mapOf("parent" to PendingQueueMutation(request)))
            }
            val controller = MobileController({ peer }, store, backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent()
            controller.refreshComposer(); runCurrent()
            assertTrue(controller.state.value.composer?.queueOnly == true)
            assertTrue(controller.state.value.queueCurrent)

            controller.retryQueueMutation(); runCurrent()

            assertEquals(if (case.retries) listOf(request) else emptyList(), api.mutations)
            assertEquals(!case.retries, controller.state.value.pendingQueueMutation)
            assertEquals(!case.retries, controller.state.value.queueMutationUncertain)
            assertEquals("Unrelated draft", controller.state.value.draft)
            assertEquals(0, api.sends)
            controller.background()
        }
    }

    @Test fun vanishedQueueContextIsAKnownRefusalOnlyForMigrationConflict() = runTest {
        for ((action, status) in listOf("migrate" to 409, "migrate" to 503, "send_saved_now" to 409)) {
            val api = SharedQueueApi().apply {
                page = page.copy(legacyItems = page.legacyItems.map { it.copy(canSendNow = true) })
                beforeMutation = { throw ApiFailure(status, "Queue context unavailable", code = "queue_context_unavailable") }
            }
            val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent()
            if (action == "migrate") controller.migrateQueued("saved-item") else controller.sendSavedQueuedNow("saved-item")
            runCurrent()

            val knownRefusal = action == "migrate" && status == 409
            val state = controller.state.value
            assertEquals(action, api.mutations.single().action)
            assertEquals(!knownRefusal, state.pendingQueueMutation)
            assertEquals(!knownRefusal && status == 409, state.queueMutationUncertain)
            assertEquals(knownRefusal, state.queueCurrent)
            assertEquals("Unrelated draft", state.draft)
            assertEquals(0, api.sends)
            controller.background()
        }
    }

    @Test fun consumedRowRefusalRefreshesAndAllowsChangingTheRemainingQueue() = runTest {
        val api = SharedQueueApi().apply {
            val second = page.items.last()
            val third = second.copy(id = "third-item", message = second.message.copy(operationId = "third-item", text = "Third input"))
            page = page.copy(items = page.items + third)
            beforeMutation = { request ->
                assertEquals("desktop-item", request.itemId)
                page = page.copy(items = page.items.filterNot { it.id == request.itemId }, revision = "after-consumption")
                throw ApiFailure(409, "The message was already consumed.", code = "queue_item_unavailable")
            }
        }
        val store = SharedQueueStore()
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()

        controller.removeQueued("desktop-item"); runCurrent()

        val refreshed = controller.state.value
        assertFalse(refreshed.pendingQueueMutation)
        assertFalse(refreshed.queueMutationUncertain)
        assertTrue(refreshed.queueCurrent)
        assertEquals(listOf("mobile-item", "third-item"), refreshed.queue?.items?.map { it.id })
        assertTrue(store.value.pendingQueueMutations.isEmpty())
        assertEquals("Unrelated draft", refreshed.draft)

        api.beforeMutation = null
        controller.moveQueued("third-item", 0); runCurrent()

        assertEquals(listOf("remove", "move"), api.mutations.map { it.action })
        assertEquals("after-consumption", api.mutations.last().expectedRevision)
        assertEquals("third-item", api.mutations.last().itemId)
        assertEquals(0, api.sends)
        controller.background()
    }

    @Test fun refusedEditRetainsEditorTextAndRefreshesTheSavedOriginal() = runTest {
        val api = SharedQueueApi().apply {
            beforeMutation = { request ->
                assertEquals("edit", request.action)
                val original = page.items.single { it.id == request.itemId }
                page = page.copy(
                    items = page.items.filterNot { it.id == original.id },
                    legacyItems = page.legacyItems + original.copy(id = "claimed-edit", canSendNow = false),
                    revision = "saved-original"
                )
                throw ApiFailure(409, "This message has context that cannot be edited here.", code = "queue_edit_unavailable")
            }
        }
        val store = SharedQueueStore()
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()

        controller.beginQueueEdit("desktop-item")
        controller.queueEditText("Retain this edit")
        controller.saveQueueEdit(); runCurrent()

        val refreshed = controller.state.value
        assertEquals("edit", api.mutations.single().action)
        assertFalse(refreshed.pendingQueueMutation)
        assertFalse(refreshed.queueMutationUncertain)
        assertTrue(refreshed.queueCurrent)
        assertEquals("saved-original", refreshed.queue?.revision)
        assertEquals("Desktop input", refreshed.queue?.legacyItems?.single { it.id == "claimed-edit" }?.message?.text)
        assertEquals("Retain this edit", refreshed.queueEdit?.text)
        assertFalse(refreshed.queueEditCanSave)
        assertEquals("Unrelated draft", refreshed.draft)
        assertTrue(store.value.pendingQueueMutations.isEmpty())
        assertEquals(0, api.sends)
        controller.background()
    }

    @Test fun observesDesktopRowsAndSendsExistingItemByIdentityWithoutTouchingDraft() = runTest {
        val api = SharedQueueApi(); val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        assertTrue(controller.state.value.queueCurrent)
        assertEquals("codex", controller.state.value.queue?.source)
        controller.sendQueuedNow("desktop-item"); runCurrent()
        assertEquals("send_now", api.mutations.single().action); assertEquals("desktop-item", api.mutations.single().itemId)
        assertEquals("revision-one", api.mutations.single().expectedRevision)
        assertEquals(listOf("mobile-item"), controller.state.value.queue?.items?.map { it.id })
        assertEquals("Unrelated draft", controller.state.value.draft); assertEquals(0, api.sends); controller.background()
    }
    @Test fun oldPausedMessagesStaySeparateUntilExplicitMigration() = runTest {
        val api = SharedQueueApi(); val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        assertEquals(1, controller.state.value.queue?.legacyItems?.size); assertTrue(api.mutations.isEmpty())
        controller.migrateQueued("saved-item"); runCurrent()
        assertEquals("migrate", api.mutations.single().action); assertTrue(controller.state.value.queue!!.legacyItems.isEmpty())
        assertEquals(3, controller.state.value.queue!!.items.size); assertEquals(0, api.sends); controller.background()
    }
    @Test fun sendNowRefusesRowsWithoutCapabilityAndSavedUncertainRows() = runTest {
        val api = SharedQueueApi(); api.page = api.page.copy(items = api.page.items.map { it.copy(canSendNow = false) }, legacyItems = api.page.legacyItems.map { it.copy(state = "uncertain") })
        val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent(); assertTrue(controller.state.value.queueCurrent)
        controller.sendQueuedNow("desktop-item"); controller.sendQueuedNow("saved-item"); controller.migrateQueued("saved-item"); runCurrent()
        assertTrue(api.mutations.isEmpty()); assertEquals(0, api.sends); controller.background()
    }
}
