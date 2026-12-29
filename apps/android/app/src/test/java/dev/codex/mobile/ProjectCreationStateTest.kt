package dev.codex.mobile

import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.Callable
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.*
import org.junit.Test

private val creationCaps = Capabilities(projects = true, createThreads = true)
private val creationSession = Session(1, "server", "account", creationCaps, "device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private val firstSendChoice = NewChatModelChoice("creation-model", "high")
private val originalChat = Chat("old", "Existing task", 1, "idle", project = "Alpha", projectId = "alpha")
private class CreationStore(var value: SavedState = SavedState(serverUrl = "https://example.invalid", session = creationSession,
    selectedId = "old", selectedChatSummary = originalChat, drafts = mapOf("old" to "Keep my draft"),
    attachments = mapOf("old" to listOf(Attachment("file", "draft.txt", "text/plain", 8, Long.MAX_VALUE))))) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}
private open class CreationApi : MobileApi {
    val requests = mutableListOf<CreateThreadRequest>()
    val created = mutableMapOf<String, Chat>()
    val messages = mutableListOf<MessageRequest>()
    override suspend fun newComposer(token: String) = ComposerOptions(
        models = listOf(ComposerModel(firstSendChoice.model, "Creation test model", efforts = listOf("low", "high"), defaultEffort = "low")),
        selectedModel = firstSendChoice.model, selectedEffort = firstSendChoice.effort,
        canSend = true,
    )
    override suspend fun composer(token: String, id: String) = newComposer(token)
    override suspend fun projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String?, revision: String?) =
        Reply(ChatPage(1, emptyList(), emptyList(), revision = "empty-folder", observedAt = 1000, activityCoverage = "observed"))
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
        messages += body
        return CommandResult(body.operationId, "accepted", "send")
    }
    override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
        requests += request
        val chat = created.getOrPut(request.operationId) { Chat("new-${created.size}", "New chat", 2, "idle", project = request.projectId, projectId = request.projectId) }
        return CreateThreadResult(request.operationId, "accepted", "create", chat)
    }
    override suspend fun identity(token: String) = Identity(1, "server", "account", creationCaps)
    override suspend fun pair(secret: String, operationId: String) = creationSession
    override suspend fun refresh(token: String, operationId: String) = creationSession
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(originalChat) + created.values, revision = "list", observedAt = 1000, activityCoverage = "observed"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
    override suspend fun logout(token: String) {}
}

@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class ProjectCreationStateTest {
    @Test fun provisionalCatalogAndIts304CannotOverrideCurrentSelectionOrPins() = runTest {
        val moved = originalChat.copy(projectId = "beta", project = "Beta")
        val saved = CreationStore()
        val pins = listOf(Project("beta", "Beta"))
        saved.value = saved.value.copy(pinnedProjects = pins)
        var checking = true
        val api = object : CreationApi(), ChatLookupApi {
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                if (checking && revision == "pending") return Reply(notModified = true)
                return Reply(ChatPage(1, emptyList(), listOf(if (checking) originalChat else moved),
                    revision = if (checking) "pending" else "fresh", observedAt = 1, activityCoverage = "observed",
                    catalogState = if (checking) "refreshing" else "current"))
            }
            override suspend fun lookupChats(token: String, ids: List<String>) =
                ChatPage(1, emptyList(), listOf(moved.copy(phase = "unknown")), null, "exact", 2, "observed")
        }
        val controller = MobileController({ api }, saved, backgroundScope) { testScheduler.currentTime + 1_000 }
        runCurrent()
        controller.foreground()
        runCurrent()
        assertEquals(moved, controller.state.value.selectedChat)
        assertFalse(controller.state.value.catalogCurrent)
        advanceTimeBy(5_001)
        runCurrent()
        assertFalse(controller.state.value.catalogCurrent)
        assertEquals(moved, controller.state.value.selectedChat)
        assertEquals(pins, saved.value.pinnedProjects)
        checking = false
        advanceTimeBy(5_001)
        runCurrent()
        assertTrue(controller.state.value.catalogCurrent)
        assertEquals(moved, controller.state.value.selectedChat)
        controller.background()
    }

    @Test fun expiredRecentSnapshotReloadsWithoutTheOldCursorOrEtag() = runTest {
        val calls = mutableListOf<Pair<String?, String?>>()
        val api = object : CreationApi() {
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                calls.add(cursor to revision)
                if (cursor != null) throw ApiFailure(409, "Expired", code = "project_snapshot_expired")
                val old = calls.size == 1
                return Reply(ChatPage(1, emptyList(), listOf(originalChat), if (old) "expired" else "fresh",
                    "revision", 1, "observed", catalogState = if (old) "refreshing" else "current"))
            }
        }
        val controller = MobileController({ api }, CreationStore(), backgroundScope) { 1_000 }
        runCurrent()
        controller.foreground()
        runCurrent()
        controller.moreChats()
        runCurrent()
        assertEquals(listOf(null to null, "expired" to null, null to null), calls)
        assertEquals("fresh", controller.state.value.catalog?.nextCursor)
        assertTrue(controller.state.value.catalogCurrent)
        assertFalse(controller.state.value.listBusy)
        controller.background()
    }

    @Test fun anOlderSelectedChatTracksItsProjectEvenWhenTheFirstPageDoesNotChange() = runTest {
        var exact: Chat? = originalChat.copy(projectId = "beta", project = "Beta", phase = "unknown")
        val api = object : CreationApi(), ChatLookupApi {
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> =
                if (revision == "first") Reply(notModified = true)
                else Reply(ChatPage(1, emptyList(), emptyList(), "older", "first", 1, "observed"))
            override suspend fun lookupChats(token: String, ids: List<String>): ChatPage {
                assertEquals(listOf("old"), ids)
                return ChatPage(1, emptyList(), listOfNotNull(exact), null, "exact", 2, "observed")
            }
        }
        val controller = MobileController({ api }, CreationStore(), backgroundScope) { testScheduler.currentTime + 1_000 }
        runCurrent()
        controller.foreground()
        runCurrent()
        assertEquals("beta", controller.state.value.selectedChat?.projectId)
        assertEquals("idle", controller.state.value.selectedChat?.phase)
        exact = null
        advanceTimeBy(10_001)
        runCurrent()
        assertNull(controller.state.value.selectedChat?.projectId)
        assertFalse(requireNotNull(controller.state.value.selectedChat).projectMembershipKnown)
        assertEquals("Keep my draft", controller.state.value.draft)
        controller.createChatInCurrentProject()
        runCurrent()
        assertNull(controller.newChatDrafts.value.active?.destination?.projectFilter)
        controller.background()
    }

    private fun MobileController.sendFirst(text: String = "First mobile message") {
        newChatCoordinator.updateText(text)
        newChatCoordinator.submit()
    }
    @Test fun projectlessHttpCreationOmitsTheProjectIdAndPreservesTheProjectRequestWireShape() = runBlocking {
        val executor = Executors.newSingleThreadExecutor { work -> Thread(work, "creation-wire-fixture").apply { isDaemon = true } }
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1"))
        val received = executor.submit(Callable {
            val requests = mutableListOf<JsonObject>()
            repeat(2) { index -> server.accept().use { socket ->
                socket.soTimeout = 5000
                val input = socket.getInputStream(); val headers = StringBuilder()
                while (!headers.endsWith("\r\n\r\n")) {
                    val next = input.read(); require(next >= 0 && headers.length < 8192); headers.append(next.toChar())
                }
                assertTrue(headers.startsWith("POST /v1/threads HTTP/1.1\r\n"))
                val length = Regex("(?im)^Content-Length: (\\d+)\\r?$").find(headers)!!.groupValues[1].toInt()
                require(length in 1..8192)
                val bytes = ByteArray(length); var count = 0
                while (count < length) { val next = input.read(bytes, count, length - count); require(next > 0); count += next }
                val body = WireJson.parseToJsonElement(String(bytes, Charsets.UTF_8)).jsonObject; requests += body
                val operationId = body.getValue("operationId").jsonPrimitive.content
                val projectId = body["projectId"]?.jsonPrimitive?.content
                val result = CreateThreadResult(operationId, "accepted", "create", Chat("wire-created-$index", "New chat", 2, "idle", project = projectId, projectId = projectId))
                val response = WireJson.encodeToString(CreateThreadResult.serializer(), result).toByteArray(Charsets.UTF_8)
                socket.getOutputStream().apply {
                    write("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: ${response.size}\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII)); write(response); flush()
                }
            } }
            requests
        })
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            assertEquals("alpha", api.createThread("synthetic-token", CreateThreadRequest("project-wire", "alpha")).thread?.projectId)
            assertNull(api.createThread("synthetic-token", CreateThreadRequest("projectless-wire", fromThreadId = "free", projectless = true)).thread?.projectId)
            val bodies = received.get(5, TimeUnit.SECONDS)
            assertEquals(setOf("operationId", "projectId"), bodies[0].keys)
            assertEquals(setOf("operationId", "projectless", "fromThreadId"), bodies[1].keys)
            assertEquals("true", bodies[1].getValue("projectless").jsonPrimitive.content)
            assertEquals("free", bodies[1].getValue("fromThreadId").jsonPrimitive.content)
            assertFalse(WireJson.decodeFromString<CreateThreadRequest>("""{"operationId":"old","projectId":"alpha"}""").projectless)
        } finally { server.close(); executor.shutdownNow() }
    }
    @Test fun projectlessFolderCreatesAnEmptyChatWithoutMovingTheOldDraftOrAssigningAProject() = runTest {
        val gate = CompletableDeferred<Unit>()
        val api = object : CreationApi() {
            override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult { gate.await(); return super.createThread(token, request) }
        }
        val store = CreationStore(); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.selectProject(PROJECTLESS_FILTER); runCurrent()
        c.startNewChatDraft(projectFilter = PROJECTLESS_FILTER); c.startNewChatDraft(projectFilter = PROJECTLESS_FILTER); runCurrent()
        val local = requireNotNull(c.newChatDrafts.value.active)
        assertEquals(PROJECTLESS_FILTER, local.destination.projectFilter)
        assertEquals("old", c.state.value.selectedId)
        assertTrue(api.requests.isEmpty())
        assertNull(store.value.pendingCreation)
        c.sendFirst(); c.newChatCoordinator.submit(); runCurrent()
        assertNotNull("No project must retain a creation request before dispatch", store.value.newChatDrafts[local.id]?.creation)
        assertTrue(c.newChatDrafts.value.busy)
        gate.complete(Unit); runCurrent()
        assertEquals(1, api.requests.size); assertEquals(1, api.created.size)
        assertNull(api.requests.single().projectId); assertTrue(api.requests.single().projectless); assertNull(api.requests.single().fromThreadId)
        assertEquals("new-0", c.state.value.selectedId)
        assertNull(c.state.value.selectedChat?.projectId); assertNull(c.state.value.selectedChat?.project)
        assertEquals(PROJECTLESS_FILTER, store.value.lastMobileDestination(store.value.serverUrl)?.projectFilter)
        assertEquals("First mobile message", api.messages.single().text)
        assertEquals("", c.state.value.draft); assertTrue(c.state.value.attachments.isEmpty())
        assertEquals("Keep my draft", store.value.drafts["old"])
        assertEquals("file", store.value.attachments["old"]?.single()?.id)
        assertNull(store.value.pendingCreation)
    }

    @Test fun notificationForTheBoundNewChatChecksItsFirstMessageReceiptWithoutResending() = runTest {
        val receipts = mutableListOf<MessageRequest>()
        val api = object : CreationApi() {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                messages += body
                throw ApiFailure(0, "First message acknowledgement lost.")
            }
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult {
                assertEquals("new-0", id)
                receipts += body
                return CommandResult(body.operationId, "accepted", "send")
            }
        }
        val store = CreationStore()
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent()
        controller.startNewChatDraft(projectFilter = PROJECTLESS_FILTER); runCurrent()
        controller.sendFirst(); runCurrent()
        val local = requireNotNull(controller.newChatDrafts.value.active)
        val request = requireNotNull(local.message)
        assertTrue(controller.closeNewChatDraft()); runCurrent()
        assertEquals("old", controller.state.value.selectedId)
        // A catalog row bound to the pending first send must reopen the reservation.
        controller.openServerChat(store.value.serverUrl, requireNotNull(local.thread)); runCurrent()
        assertEquals(local.id, controller.newChatDrafts.value.activeId)
        assertEquals("old", controller.state.value.selectedId)
        assertTrue(controller.closeNewChatDraft()); runCurrent()
        val binding = requireNotNull(controller.state.value.pushUiBinding())
        assertTrue(controller.openPushTarget(binding.serverId, binding.deviceId, "new-0", binding.profileId))
        runCurrent()
        assertEquals(listOf(request), receipts)
        assertEquals(listOf(request), api.messages)
        assertEquals("new-0", controller.state.value.selectedId)
        assertNull(controller.newChatDrafts.value.activeId)
        assertTrue(store.value.newChatDrafts.isEmpty())
    }
    @Test fun projectlessMenuCreationRetainsSourceAndUncertainRequestAcrossRecreation() = runTest {
        val source = originalChat.copy(id = "free", project = null, projectId = null, projectMembershipKnown = true)
        var lose = true
        val api = object : CreationApi() {
            override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(source) + created.values, revision = "list", observedAt = 1000, activityCoverage = "observed"))
            override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
                val result = super.createThread(token, request)
                if (lose) throw ApiFailure(0, "Lost connection", true)
                return result
            }
        }
        val store = CreationStore().apply { value = value.copy(selectedId = source.id, selectedChatSummary = source,
            drafts = mapOf(source.id to "Keep the independent draft")) }
        val first = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); first.createChatInCurrentProject(); runCurrent()
        assertTrue(api.requests.isEmpty())
        val draftId = requireNotNull(first.newChatDrafts.value.activeId)
        first.sendFirst(); runCurrent()
        assertEquals(1, api.requests.size)
        val pending = requireNotNull(store.value.newChatDrafts[draftId]?.creation)
        assertNull(pending.projectId); assertTrue(pending.projectless); assertEquals(source.id, pending.fromThreadId)
        assertEquals(source.id, first.state.value.selectedId)
        val restoredStore = CreationStore(WireJson.decodeFromString<SavedState>(WireJson.encodeToString(SavedState.serializer(), store.value)))
        val restored = MobileController({ api }, restoredStore, backgroundScope) { 1000 }; runCurrent()
        restored.resumeNewChatDraft(draftId); runCurrent()
        assertEquals(1, api.requests.size); assertEquals(pending, restored.newChatDrafts.value.active?.creation)
        lose = false; restored.newChatCoordinator.submit(); runCurrent()
        assertEquals(listOf(pending, pending), api.requests); assertEquals(1, api.created.size)
        assertEquals("new-0", restored.state.value.selectedId)
        assertNull(restored.state.value.selectedChat?.projectId); assertNull(restored.state.value.selectedChat?.project)
        assertEquals(PROJECTLESS_FILTER, restoredStore.value.lastMobileDestination(restoredStore.value.serverUrl)?.projectFilter)
        val sent = api.messages.single()
        assertEquals(firstSendChoice.model, sent.model)
        assertEquals(firstSendChoice.effort, sent.effort)
        assertEquals("Keep the independent draft", restoredStore.value.drafts[source.id])
        assertNull(restoredStore.value.pendingCreation)
    }
    @Test fun anUnknownProjectLabelCannotBeTreatedAsAnExplicitProjectlessChat() = runTest {
        val source = originalChat.copy(projectId = null)
        val api = object : CreationApi() {
            override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(source), revision = "list", observedAt = 1000, activityCoverage = "observed"))
        }
        val store = CreationStore().apply { value = value.copy(selectedChatSummary = source) }
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        c.createChatInCurrentProject(); runCurrent()
        c.sendFirst(); runCurrent()
        assertTrue(api.requests.isEmpty()); assertNull(store.value.pendingCreation)
        assertEquals(firstSendChoice, c.newChatDrafts.value.active?.modelChoice)
        assertNull(c.newChatDrafts.value.active?.destination?.projectFilter)
        assertNull(c.newChatDrafts.value.active?.destination?.sourceThreadId)
        assertEquals("old", c.state.value.selectedId); assertEquals("Keep my draft", c.state.value.draft)
    }
    @Test fun refusedProjectChecksDoNotLeaveAReplayableCreationAfterDismissalOrRecreation() = runTest {
        val refusals = listOf(
            ApiFailure(409, "Unverified", code = "project_membership_unverified"),
            ApiFailure(409, "Moved", code = "project_changed"),
            ApiFailure(404, "Deleted", code = "project_unavailable"),
            ApiFailure(503, "Catalog unavailable", code = "projects_unavailable"),
            ApiFailure(503, "Missing folders", code = "project_roots_unavailable")
        )
        for (error in refusals) {
            val api = object : CreationApi() {
                override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
                    if (requests.isEmpty()) { requests += request; throw error }
                    return super.createThread(token, request)
                }
            }
            val store = CreationStore()
            val controller = MobileController({ api }, store, backgroundScope) { 1000 }
            runCurrent()
            controller.startNewChatDraft(projectFilter = if (error.code == "project_membership_unverified") PROJECTLESS_FILTER else "alpha")
            runCurrent(); controller.sendFirst(); runCurrent()
            val draftId = requireNotNull(controller.newChatDrafts.value.activeId)
            assertEquals(error.message, controller.newChatDrafts.value.error)
            assertFalse(controller.newChatDrafts.value.active!!.destinationLocked)
            assertNull(store.value.newChatDrafts[draftId]?.creation)
            assertNull(store.value.pendingCreation)
            val rejected = api.requests.single()
            controller.closeNewChatDraft()
            runCurrent()
            val restored = MobileController({ api }, store, backgroundScope) { 1000 }
            runCurrent()
            restored.resumeNewChatDraft(draftId); runCurrent()
            assertNull(restored.newChatDrafts.value.active?.creation)
            assertEquals("First mobile message", restored.newChatDrafts.value.active?.text)
            assertEquals(1, api.requests.size)
            restored.newChatCoordinator.selectProject(Project("alpha", "Alpha"))
            runCurrent()
            restored.newChatCoordinator.submit()
            runCurrent()
            assertEquals(2, api.requests.size)
            assertNotEquals(rejected.operationId, api.requests.last().operationId)
            assertEquals("alpha", api.requests.last().projectId)
            assertNull(api.requests.last().fromThreadId)
            assertEquals("new-0", restored.state.value.selectedId)
            assertEquals("Keep my draft", store.value.drafts["old"])
        }
    }
    @Test fun unverifiedDeliveryKeepsTheOriginalCreationWhenTheServerCannotConfirmIt() = runTest {
        for (error in listOf(ApiFailure(409, "Source changed", code = "source_changed"),
            ApiFailure(503, "Unavailable", code = "operation_storage_unavailable"),
            ApiFailure(504, "Unknown", code = "command_outcome_unknown"))) {
            val api = object : CreationApi() {
                override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
                    requests += request
                    throw error
                }
            }
            val store = CreationStore()
            val controller = MobileController({ api }, store, backgroundScope) { 1000 }
            runCurrent()
            controller.createChatInCurrentProject()
            runCurrent(); controller.sendFirst(); runCurrent()
            val pending = requireNotNull(controller.newChatDrafts.value.active?.creation)
            controller.newChatCoordinator.selectProject(Project("beta", "Beta"))
            controller.startNewChatDraft(projectFilter = "beta")
            runCurrent()
            assertEquals(listOf(pending), api.requests)
            assertEquals(pending, controller.newChatDrafts.value.active?.creation)
            assertEquals("alpha", controller.newChatDrafts.value.active?.destination?.projectFilter)
        }
    }
    @Test fun productionCSharpCreationCapabilityAndReceiptOpenTheNewChatWithoutMovingTheOldDraft() = runTest {
        val wire = lifecycleWireFixture(); assertTrue(wire.capabilities.createThreads)
        val api = object : CreationApi() {
            override suspend fun identity(token: String) = Identity(1, "server", "account", wire.capabilities)
            override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
                requests += request; created[request.operationId] = requireNotNull(wire.create.thread)
                return wire.create.copy(operationId = request.operationId)
            }
        }
        val store = CreationStore().apply { value = value.copy(session = creationSession.copy(capabilities = wire.capabilities)) }
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        c.startNewChatDraft(projectFilter = requireNotNull(wire.create.thread?.projectId)); runCurrent()
        assertTrue(api.requests.isEmpty())
        c.sendFirst(); runCurrent()
        assertEquals(wire.create.thread?.id, c.state.value.selectedId)
        assertEquals(wire.create.thread?.projectId, c.state.value.selectedChat?.projectId)
        assertEquals("Keep my draft", store.value.drafts["old"]); assertEquals("file", store.value.attachments["old"]!!.single().id)
        assertEquals("", c.state.value.draft); assertTrue(c.state.value.attachments.isEmpty()); assertNull(store.value.pendingCreation)
        assertEquals(1, api.requests.size); c.select("old"); runCurrent(); assertEquals("Keep my draft", c.state.value.draft)
    }
    @Test fun folderCreationOpensAnEmptyChatWithoutMovingTheOldDraftAndRapidTapsCreateOnce() = runTest {
        val gate = CompletableDeferred<Unit>()
        val api = object : CreationApi() {
            override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult { gate.await(); return super.createThread(token, request) }
        }
        val store = CreationStore(); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.startNewChatDraft(projectFilter = "beta"); c.startNewChatDraft(projectFilter = "beta"); runCurrent()
        val id = requireNotNull(c.newChatDrafts.value.activeId)
        assertTrue(api.requests.isEmpty())
        c.sendFirst(); c.newChatCoordinator.submit(); runCurrent()
        assertNotNull(store.value.newChatDrafts[id]?.creation); assertTrue(c.newChatDrafts.value.busy)
        gate.complete(Unit); runCurrent()
        assertEquals(1, api.created.size); assertEquals(1, api.requests.size)
        assertNull(api.requests.single().fromThreadId); assertEquals("beta", api.requests.single().projectId)
        assertEquals("new-0", c.state.value.selectedId); assertEquals("beta", c.state.value.selectedChat?.projectId)
        assertEquals("", c.state.value.draft); assertEquals("Keep my draft", store.value.drafts["old"])
        assertTrue(c.state.value.attachments.isEmpty()); assertEquals("file", store.value.attachments["old"]?.single()?.id)
        assertNull(store.value.pendingCreation); assertNull(c.newChatDrafts.value.activeId)
        assertEquals(1, api.messages.size)
        c.draft("New task"); c.select("old"); advanceTimeBy(1000); runCurrent()
        assertEquals("Keep my draft", c.state.value.draft); assertEquals("New task", store.value.drafts["new-0"])
    }
    @Test fun lostHttpAcknowledgementSurvivesRecreationAndChecksTheSameOperationWithoutADuplicate() = runTest {
        var lose = true
        val api = object : CreationApi() {
            override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
                val result = super.createThread(token, request)
                if (lose) throw ApiFailure(0, "Lost connection", true)
                return result
            }
        }
        val legacy = CreateThreadRequest("legacy", "alpha", "old")
        val store = CreationStore().apply { value = value.copy(pendingCreation = legacy) }
        val first = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); first.retryChatCreation(); runCurrent()
        assertEquals("old", first.state.value.selectedId); assertTrue(first.state.value.chatCreation!!.uncertain)
        val pending = store.value.pendingCreation!!; assertEquals("old", pending.fromThreadId)
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        assertEquals(1, api.requests.size); assertTrue(restored.state.value.chatCreation!!.uncertain)
        lose = false; restored.retryChatCreation(); runCurrent()
        assertEquals(listOf(pending, pending), api.requests); assertEquals(1, api.created.size)
        assertEquals("new-0", restored.state.value.selectedId); assertNull(store.value.pendingCreation)
    }
    @Test fun lateResultDoesNotSwitchAwayFromAnotherChatAndMustBeOpenedExplicitly() = runTest {
        val gate = CompletableDeferred<Unit>()
        val api = object : CreationApi() {
            override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult { gate.await(); return super.createThread(token, request) }
        }
        val store = CreationStore().apply { value = value.copy(pendingCreation = CreateThreadRequest("legacy", "alpha", "old")) }
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.retryChatCreation(); runCurrent(); c.select("other"); runCurrent()
        gate.complete(Unit); runCurrent()
        assertEquals("other", c.state.value.selectedId); assertEquals("new-0", c.state.value.chatCreation?.created?.id)
        assertNull(c.state.value.createdChatId); c.openCreatedChat(); runCurrent()
        assertEquals("new-0", c.state.value.selectedId); assertEquals("alpha", c.state.value.selectedChat?.projectId)
    }
    @Test fun returningToTheOriginChatStillRequiresExplicitOpeningAfterLateCreation() = runTest {
        val gate = CompletableDeferred<Unit>()
        val api = object : CreationApi() {
            override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
                gate.await()
                return super.createThread(token, request)
            }
        }
        val store = CreationStore().apply { value = value.copy(pendingCreation = CreateThreadRequest("legacy", "alpha", "old")) }
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent()
        c.retryChatCreation(); runCurrent()
        c.select("other"); c.select("old"); runCurrent()
        gate.complete(Unit); runCurrent()
        assertEquals("old", c.state.value.selectedId)
        assertEquals("Keep my draft", c.state.value.draft)
        assertEquals("new-0", c.state.value.chatCreation?.created?.id)
        c.openCreatedChat(); runCurrent()
        assertEquals("new-0", c.state.value.selectedId)
        assertEquals(1, api.requests.size)
    }
    @Test fun oldServerCannotCreateAndAnUnresolvedRequestCannotBeReplacedByAnotherProject() = runTest {
        val api = object : CreationApi() {
            var supportsComposer = false
            var refusedCatalog = false
            override suspend fun newComposer(token: String): ComposerOptions {
                if (supportsComposer) return super.newComposer(token)
                refusedCatalog = true
                throw ApiFailure(501, "Update the PC backend.")
            }
            override suspend fun createThread(token: String, request: CreateThreadRequest) = super.createThread(token, request).copy(status = "uncertain", thread = null)
        }
        val store = CreationStore( CreationStore().value.copy(session = creationSession.copy(capabilities = creationCaps.copy(createThreads = false))))
        val unsupported = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        unsupported.startNewChatDraft(projectFilter = "beta"); runCurrent(); unsupported.sendFirst(); runCurrent()
        assertTrue(api.refusedCatalog)
        assertTrue(api.requests.isEmpty())
        assertNull(unsupported.newChatDrafts.value.active?.creation)
        store.value = store.value.copy(session = creationSession)
        api.supportsComposer = true
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        c.startNewChatDraft(projectFilter = "beta"); runCurrent(); c.sendFirst(); runCurrent()
        c.newChatCoordinator.selectProject(Project("alpha", "Alpha")); runCurrent()
        assertEquals(1, api.requests.size); assertEquals("beta", c.newChatDrafts.value.active?.creation?.projectId)
    }
}
