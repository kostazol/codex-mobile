package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class CompatibilityPeer : MobileApi {
    val capabilities = Capabilities(commands = true, composer = true, activity = true, messageQueue = true)
    val session = Session(1, "synthetic-server", "synthetic-account", capabilities, "synthetic-device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
    var activityFailure: ApiFailure? = null
    var sendFailure: ApiFailure? = null
    var uncertain = false
    val sends = mutableListOf<MessageRequest>()
    override suspend fun pair(secret: String, operationId: String) = session
    override suspend fun refresh(token: String, operationId: String) = session
    override suspend fun logout(token: String) {}
    override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("chat", "Synthetic", 1, "idle"), Chat("other", "Other", 1, "idle")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
    override suspend fun composer(token: String, id: String) = ComposerOptions(models = listOf(ComposerModel("model", "Synthetic", efforts = listOf("low"), defaultEffort = "low")), selectedModel = "model", selectedEffort = "low", pluginsAvailable = true, canSend = true)
    override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
        activityFailure?.let { throw it }
        return Reply(ActivityPage(1, id, phase = "idle", items = emptyList(), revision = "activity", observedAt = 1000))
    }
    override suspend fun queue(token: String, id: String, revision: String?) = Reply(QueuePage(1, id, emptyList(), "queue", 1000))
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
        sends += body; sendFailure?.let { throw it }
        return CommandResult(body.operationId, if (uncertain) "uncertain" else "accepted", "queue")
    }
}

private class DesktopHandoffPeer : WriteBoundaryApi(writeSession("idle-desktop").let { session ->
    session.copy(capabilities = session.capabilities.copy(sessionConnect = true))
}) {
    var phase = "idle"
    var offersHandoff = false
    var reportsManaged = false
    var handoffRefusal: ApiFailure? = null
    var handoffGate: CompletableDeferred<Unit>? = null
    var composerReads = 0
    var settingsConnects = 0
    val handoffs = mutableListOf<String>()
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(),
        listOf(Chat("shared-chat", "Synthetic Desktop chat", 1, phase)), revision = "catalog-$phase", observedAt = 1, activityCoverage = "complete"))
    override suspend fun composer(token: String, id: String): ComposerOptions {
        composerReads++
        return if (reportsManaged) super.composer(token, id) else ComposerOptions(queueOnly = true, canSend = true,
            canAttemptDesktopHandoff = offersHandoff)
    }
    override suspend fun queue(token: String, id: String, revision: String?): Reply<QueuePage> = Reply(if (reportsManaged)
        page.copy(revision = "managed") else page.copy(items = page.items.map { it.copy(canSendNow = false) }))
    override suspend fun connectSession(token: String, id: String) { settingsConnects++ }
    override suspend fun connectDesktopHandoff(token: String, id: String) {
        handoffs += id
        handoffGate?.await()
        handoffRefusal?.let { throw it }
        reportsManaged = true
    }
    fun store() = WriteBoundaryStore(SavedState(serverUrl = "https://synthetic.example.invalid", session = session,
        selectedId = "shared-chat", drafts = mapOf("shared-chat" to "Keep the Desktop draft")))
}
private class CompatibilityStore(var value: SavedState) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}
private fun compatibilityStore(peer: CompatibilityPeer) = CompatibilityStore(SavedState(serverUrl = "https://synthetic.example.invalid", session = peer.session,
    selectedId = "chat", drafts = mapOf("chat" to "Keep this synthetic draft"),
    attachments = mapOf("chat" to listOf(Attachment("file", "synthetic.txt", "text/plain", 4, Long.MAX_VALUE))),
    composerSelections = mapOf("chat" to ComposerSelection("model", "low"))))

@OptIn(ExperimentalCoroutinesApi::class)
class DesktopCompatibilityStateTest {
    @Test fun idleDesktopComposerRefreshesWithoutANewActivityPhaseOrAnImplicitConnect() = runTest {
        val api = DesktopHandoffPeer()
        val store = api.store()
        val c = MobileController({ api }, store, backgroundScope) { testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent()
            assertEquals("idle", c.state.value.selectedChat?.phase)
            assertTrue(c.state.value.composer!!.queueOnly)
            assertFalse(c.state.value.queue!!.items.single().canSendNow)
            val initialReads = api.composerReads
            api.reportsManaged = true
            advanceTimeBy(9_999); runCurrent()
            assertEquals(initialReads, api.composerReads)
            advanceTimeBy(1); runCurrent()
            assertEquals("idle", c.state.value.selectedChat?.phase)
            assertEquals(initialReads + 1, api.composerReads)
            assertFalse(c.state.value.composer!!.queueOnly)
            assertEquals("model-a", c.state.value.selectedModel)
            assertEquals("low", c.state.value.selectedEffort)
            assertEquals("managed", c.state.value.queue?.revision)
            assertTrue(c.state.value.queue!!.items.single().canSendNow)
            assertEquals("Keep the Desktop draft", c.state.value.draft)
            assertTrue(api.handoffs.isEmpty()); assertEquals(0, api.settingsConnects)
            c.background(); advanceTimeBy(20_000); runCurrent()
            assertEquals(initialReads + 1, api.composerReads)
        } finally { c.background(); runCurrent() }
    }

    @Test fun advertisedHandoffRefusalKeepsTheDraftAndConfirmedConnectRestoresSameChatControls() = runTest {
        val api = DesktopHandoffPeer().apply { phase = "running" }
        val store = api.store()
        val c = MobileController({ api }, store, backgroundScope) { testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent()
            c.connectDesktopHandoff(); runCurrent()
            assertTrue(api.handoffs.isEmpty())
            assertFalse(c.state.value.composer.offersDesktopHandoff)
            api.phase = "idle"
            api.offersHandoff = true
            c.refreshComposer(); runCurrent()
            assertTrue(c.state.value.composer.offersDesktopHandoff)
            api.handoffRefusal = ApiFailure(422, "Desktop retains this chat's writer.", code = "desktop_handoff_waiting")
            c.connectDesktopHandoff(); runCurrent()
            val waiting = c.state.value
            assertTrue(waiting.composer!!.queueOnly)
            assertFalse(waiting.composer.offersDesktopHandoff)
            assertEquals("Desktop retains this chat's writer.", waiting.composerError)
            assertTrue(waiting.composerErrorIsLoad)
            assertEquals("Keep the Desktop draft", waiting.draft)
            advanceTimeBy(10_000); runCurrent()
            assertEquals(listOf("shared-chat"), api.handoffs)
            assertTrue(c.state.value.composer.offersDesktopHandoff)
            assertEquals(waiting.composerError, c.state.value.composerError)

            api.handoffRefusal = null
            val gate = CompletableDeferred<Unit>().also { api.handoffGate = it }
            c.connectDesktopHandoff(); runCurrent()
            c.refreshComposer(); c.connectDesktopHandoff(); runCurrent()
            assertEquals(listOf("shared-chat", "shared-chat"), api.handoffs)
            assertTrue(c.state.value.composerBusy)
            assertTrue(c.state.value.composer!!.queueOnly)
            gate.complete(Unit); runCurrent()
            val managed = c.state.value
            assertEquals("shared-chat", managed.selectedId)
            assertFalse(managed.composer!!.queueOnly)
            assertNull(managed.composerError)
            assertEquals("model-a", managed.selectedModel)
            assertEquals("low", managed.selectedEffort)
            assertTrue(managed.queueCurrent)
            assertEquals("managed", managed.queue?.revision)
            assertTrue(managed.queue!!.items.single().canSendNow)
            assertEquals("Keep the Desktop draft", managed.draft)
            assertTrue(api.sends.isEmpty()); assertEquals(0, api.settingsConnects)
        } finally { c.background(); runCurrent() }
    }
    @Test fun queueOnlyRejectsFreshImmediateActionsAndUsesInheritedSettingsForNewEntries() = runTest {
        val api = object : WriteBoundaryApi(writeSession("queue-only")) {
            var stops = 0
            var speedChanges = 0
            val savedRow = page.items.single().copy(id = "saved-row")
            override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(
                queueOnly = true,
                models = listOf(
                    ComposerModel("model-a", "Model A", efforts = listOf("low", "high"), serviceTiers = listOf(ComposerServiceTier("priority", "Fast"))),
                    ComposerModel("model-b", "Model B"),
                ),
                modes = listOf(ComposerMode("default", "Default"), ComposerMode("plan", "Plan")),
                permissions = ComposerPermissions(true, "default", PERMISSION_PRESETS.toList(), true), speed = ComposerSpeed(true, null),
                plugins = listOf(ComposerPlugin("test-plugin", "Test plugin")),
            )
            override suspend fun queue(token: String, id: String, revision: String?) = Reply(page.copy(
                items = page.items.map { it.copy(canSendNow = false) }, legacyItems = listOf(savedRow),
            ))
            override suspend fun stop(token: String, id: String, operationId: String): CommandResult {
                stops++
                return CommandResult(operationId, "accepted", "stop")
            }
            override suspend fun changeSpeed(token: String, id: String, body: ComposerSpeedChange): CommandResult {
                speedChanges++
                return CommandResult(body.operationId, "accepted", "settings")
            }
        }
        val draft = "Keep this synthetic draft"
        val file = Attachment("file", "synthetic.txt", "text/plain", 4, Long.MAX_VALUE)
        val selection = ComposerSelection("model-a", "low", "plan", listOf("test-plugin"), "read-only")
        val store = WriteBoundaryStore(SavedState(serverUrl = "https://synthetic.example.invalid", session = api.session,
            selectedId = "shared-chat", drafts = mapOf("shared-chat" to draft),
            composerSelections = mapOf("shared-chat" to selection), attachments = mapOf("shared-chat" to listOf(file))))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertTrue(c.state.value.composer!!.queueOnly)
        assertTrue(c.state.value.queueCurrent)
        c.sendNow(); c.stop(); c.sendQueuedNow("queued-row"); c.sendSavedQueuedNow("saved-row"); c.migrateQueued("saved-row")
        c.beginGoalComposer(); c.changeSpeed("priority"); c.model("model-b"); c.effort("high"); c.mode("default"); c.permission("full-access")
        runCurrent()
        assertTrue(api.sends.isEmpty())
        assertTrue(api.changes.isEmpty())
        assertEquals(0, api.stops)
        assertEquals(0, api.speedChanges)
        assertNull(c.state.value.goalEditor)
        assertEquals(draft, c.state.value.draft)
        assertEquals(selection, store.value.composerSelections["shared-chat"])
        assertTrue(store.value.pendingCommands.isEmpty())
        assertTrue(store.value.pendingQueueMutations.isEmpty())

        c.send(); runCurrent()
        val body = api.sends.single()
        assertEquals(MessageRequest(body.operationId, draft, pluginIds = listOf("test-plugin"), attachmentIds = listOf(file.id), delivery = "queue"), body)
        assertEquals("", c.state.value.draft)
        c.removeQueued("queued-row"); runCurrent()
        assertEquals("remove", api.changes.single().action)
        c.background()
    }

    @Test fun queueOnlyKeepsSavedImmediateRequestsExactAndFencesUncertainOperations() = runTest {
        for (uncertain in listOf(false, true)) {
            val api = object : WriteBoundaryApi(writeSession("queue-only")) {
                override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(queueOnly = true)
            }
            val request = MessageRequest("original-send", "Original message", "model-a", "low", delivery = "now", permission = "read-only")
            val queueChange = QueueMutation("original-queue-change", api.page.revision, "send_now", "queued-row")
            val pending = PendingCommand(request.operationId, "send", request, uncertain)
            val pendingQueue = PendingQueueMutation(queueChange, uncertain)
            val draft = "Independent draft"
            val store = WriteBoundaryStore(SavedState(serverUrl = "https://synthetic.example.invalid", session = api.session,
                selectedId = "shared-chat", drafts = mapOf("shared-chat" to draft),
                pendingCommands = mapOf("shared-chat" to pending), pendingQueueMutations = mapOf("shared-chat" to pendingQueue)))
            val c = MobileController({ api }, store, backgroundScope) { 1000 }
            runCurrent(); c.foreground(); runCurrent()
            assertTrue(c.state.value.pendingSend)
            assertTrue(c.state.value.pendingQueueMutation)
            c.sendNow(); c.sendQueuedNow("queued-row"); runCurrent()
            assertTrue(api.sends.isEmpty())
            assertTrue(api.changes.isEmpty())
            c.send(); c.retryQueueMutation(); runCurrent()
            assertEquals(if (uncertain) emptyList() else listOf(request), api.sends)
            assertEquals(if (uncertain) emptyList() else listOf(queueChange), api.changes)
            assertEquals(uncertain, c.state.value.commandUncertain)
            assertEquals(uncertain, c.state.value.queueMutationUncertain)
            assertEquals(pending.takeIf { uncertain }, store.value.pendingCommands["shared-chat"])
            assertEquals(pendingQueue.takeIf { uncertain }, store.value.pendingQueueMutations["shared-chat"])
            assertEquals(draft, c.state.value.draft)
            c.background()
        }
    }

    @Test fun speedReadbackRetainsTheNewQueueOnlyCapabilityWhenThePreviousSettingCannotBeConfirmed() = runTest {
        val api = object : WriteBoundaryApi(writeSession("queue-only")) {
            var speedChanged = false
            override suspend fun composer(token: String, id: String): ComposerOptions = if (speedChanged)
                ComposerOptions(canSend = true, queueOnly = true)
            else super.composer(token, id).copy(speed = ComposerSpeed(true, null),
                models = listOf(ComposerModel("model-a", "Model A", efforts = listOf("low"),
                    serviceTiers = listOf(ComposerServiceTier("priority", "Fast")))))
            override suspend fun changeSpeed(token: String, id: String, body: ComposerSpeedChange): CommandResult {
                speedChanged = true
                return CommandResult(body.operationId, "accepted", "settings")
            }
        }
        val store = WriteBoundaryStore(SavedState(serverUrl = "https://synthetic.example.invalid", session = api.session,
            selectedId = "shared-chat", drafts = mapOf("shared-chat" to "Keep this draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertFalse(c.state.value.composer!!.queueOnly)
        c.changeSpeed("priority"); runCurrent()
        assertTrue(api.speedChanged)
        assertTrue(c.state.value.composer!!.queueOnly)
        assertTrue(c.state.value.composerErrorIsLoad)
        assertFalse(c.state.value.settingsBusy)
        c.sendNow(); runCurrent()
        assertTrue(api.sends.isEmpty())
        assertEquals("Keep this draft", c.state.value.draft)
        c.background()
    }

    @Test fun automaticActivityFailureShowsTypedWarningAndOnlyItsReadRecoveryClearsIt() = runTest {
        val api = CompatibilityPeer().apply { activityFailure = ApiFailure(503, "Opaque owner compatibility detail", code = "desktop_incompatible") }
        val store = compatibilityStore(api); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertTrue(c.state.value.conversationProblemsUi().requiresPcServerChanges)
        assertEquals("Keep this synthetic draft", c.state.value.draft); assertTrue(api.sends.isEmpty())
        c.refreshComposer(); runCurrent()
        assertTrue("An unrelated composer success cannot clear the activity failure", c.state.value.conversationProblemsUi().requiresPcServerChanges)
        api.activityFailure = null; c.retryConversationProblems(); runCurrent()
        assertFalse(c.state.value.conversationProblemsUi().requiresPcServerChanges)
        assertEquals(peerDevice(api), store.value.session?.deviceId); c.background()
    }

    @Test fun confirmedQueueRefusalKeepsDraftAndCompatibilityUntilAnAcceptedQueueCommand() = runTest {
        val api = CompatibilityPeer().apply { sendFailure = ApiFailure(422, "Opaque queue refusal", code = "command_rejected", requiredAction = "adapt_pc_server") }
        val store = compatibilityStore(api); val originalFiles = store.value.attachments["chat"]
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.send(); runCurrent()
        assertTrue(c.state.value.conversationProblemsUi().requiresPcServerChanges)
        assertFalse(c.state.value.pendingSend); assertFalse(c.state.value.commandUncertain)
        assertEquals("Keep this synthetic draft", c.state.value.draft); assertEquals(originalFiles, store.value.attachments["chat"])
        assertEquals(ComposerSelection("model", "low"), store.value.composerSelections["chat"])
        c.refreshComposer(); runCurrent()
        assertTrue("Read success cannot confirm queue protocol support", c.state.value.conversationProblemsUi().requiresPcServerChanges)
        assertEquals(1, api.sends.size)
        api.sendFailure = null; c.send(); runCurrent()
        assertFalse(c.state.value.conversationProblemsUi().requiresPcServerChanges)
        assertEquals(2, api.sends.size); assertNotEquals(api.sends[0].operationId, api.sends[1].operationId)
        assertEquals("", c.state.value.draft); c.background()
    }

    @Test fun changingConversationDropsThePreviousCompatibilityWarning() = runTest {
        val api = CompatibilityPeer().apply { activityFailure = ApiFailure(503, "Opaque", code = "desktop_incompatible") }
        val c = MobileController({ api }, compatibilityStore(api), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); assertTrue(c.state.value.conversationProblemsUi().requiresPcServerChanges)
        api.activityFailure = null; c.select("other"); runCurrent()
        assertFalse(c.state.value.conversationProblemsUi().requiresPcServerChanges); c.background()
    }

    @Test fun ordinaryErrorTextNeverInventsCompatibilityAndUnknownDeliveryStaysFenced() = runTest {
        val api = CompatibilityPeer().apply { activityFailure = ApiFailure(503, "PC server changes are required", true, "temporary_failure"); uncertain = true }
        val store = compatibilityStore(api); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertFalse(c.state.value.conversationProblemsUi().requiresPcServerChanges)
        c.send(); runCurrent(); c.send(); runCurrent()
        assertTrue(c.state.value.commandUncertain); assertTrue(c.state.value.pendingSend); assertEquals(1, api.sends.size)
        assertEquals("Keep this synthetic draft", c.state.value.draft); c.background()
    }

    @Test fun httpErrorsPreserveOnlyTheKnownRequiredActionWithoutChangingTheFailureCode() = runBlocking {
        for ((wire, expected) in listOf("\"adapt_pc_server\"" to "adapt_pc_server", "\"future_action\"" to null, "true" to null, "{}" to null)) {
            val server = ServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
            val peerError = AtomicReference<Throwable?>()
            val peer = Thread {
                try { server.accept().use { socket ->
                    socket.soTimeout = 5000; val input = socket.getInputStream(); val head = ByteArrayOutputStream()
                    while (!head.toString("US-ASCII").endsWith("\r\n\r\n")) { val next = input.read(); require(next >= 0 && head.size() < 8192); head.write(next) }
                    val length = Regex("(?im)^Content-Length: (\\d+)\\r?$").find(head.toString("US-ASCII"))!!.groupValues[1].toInt()
                    repeat(length) { require(input.read() >= 0) }
                    val body = """{"error":"command_rejected","message":"Opaque refusal","retryable":false,"requiredAction":$wire}""".toByteArray()
                    socket.getOutputStream().apply { write("HTTP/1.1 422 Unprocessable Content\r\nContent-Type: application/json\r\nContent-Length: ${body.size}\r\nConnection: close\r\n\r\n".toByteArray()); write(body); flush() }
                } } catch (error: Throwable) { peerError.set(error) }
            }.apply { isDaemon = true; start() }
            try {
                val failure = try { HttpApi("http://127.0.0.1:${server.localPort}").send("synthetic", "chat", MessageRequest("operation", "Synthetic")); error("Expected HTTP refusal") } catch (error: ApiFailure) { error }
                assertEquals("command_rejected", failure.code); assertEquals(expected, failure.requiredAction)
                assertEquals(expected != null, failure.needsDesktopAdaptation)
            } finally { server.close(); peer.join(5000) }
            assertNull(peerError.get())
        }
    }
    private fun peerDevice(peer: CompatibilityPeer) = peer.session.deviceId
}
