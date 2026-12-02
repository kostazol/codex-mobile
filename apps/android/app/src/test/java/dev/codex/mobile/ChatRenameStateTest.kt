package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private val renameCaps = Capabilities(renameThreads = true)
private val renameSession = Session(1, "server", "account", renameCaps, "device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private val renameChat = Chat("old", "Original", 1, "running", projectId = "alpha")
private class RenameStore : PrivateStore {
    var value = SavedState(serverUrl = "https://example.invalid", session = renameSession, selectedId = renameChat.id,
        selectedChatSummary = renameChat, drafts = mapOf("old" to "Keep this draft"),
        catalog = ChatPage(1, listOf(renameChat), emptyList(), revision = "before", observedAt = 1000, activityCoverage = "observed"))
    var fail = false
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { check(!fail); this.value = value }
}
private open class RenameApi : MobileApi {
    val requests = mutableListOf<RenameThreadRequest>()
    var title = renameChat.title
    override suspend fun renameThread(token: String, id: String, request: RenameThreadRequest): CommandResult {
        assertEquals("old", id); requests += request; title = request.name
        return CommandResult(request.operationId, "accepted", "settings")
    }
    override suspend fun identity(token: String) = Identity(1, "server", "account", renameCaps)
    override suspend fun pair(secret: String, operationId: String) = renameSession
    override suspend fun refresh(token: String, operationId: String) = renameSession
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, listOf(renameChat.copy(title = title)), emptyList(), revision = title, observedAt = 1000, activityCoverage = "observed"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
    override suspend fun logout(token: String) {}
}

@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class ChatRenameStateTest {
    @Test fun productionCSharpRenameCapabilityAndReceiptKeepIdentityDraftAndHeaderConsistent() = runTest {
        val wire = lifecycleWireFixture(); assertTrue(wire.capabilities.renameThreads)
        val api = object : RenameApi() {
            override suspend fun identity(token: String) = Identity(1, "server", "account", wire.capabilities)
            override suspend fun renameThread(token: String, id: String, request: RenameThreadRequest): CommandResult {
                assertEquals("old", id); requests += request; title = request.name
                return wire.rename.copy(operationId = request.operationId)
            }
        }
        val store = RenameStore().apply { value = value.copy(session = renameSession.copy(capabilities = wire.capabilities)) }
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        c.openChatRename(); c.editChatName("C# renamed chat"); c.saveChatName(); runCurrent()
        assertEquals("old", c.state.value.selectedId); assertEquals("C# renamed chat", c.state.value.selectedChat?.title)
        assertEquals("C# renamed chat", store.value.selectedChatSummary?.title); assertEquals("Keep this draft", c.state.value.draft)
        assertEquals(1, api.requests.size); assertTrue(store.value.pendingRenames.isEmpty())
    }
    @Test fun renameUpdatesStoredHeaderAndCatalogWithoutTouchingTheMessageDraft() = runTest {
        val api = RenameApi(); val store = RenameStore()
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.openChatRename(); controller.editChatName("Discarded"); controller.dismissChatRename()
        assertTrue(api.requests.isEmpty())
        controller.openChatRename(); controller.editChatName("Новая задача"); controller.saveChatName(); controller.saveChatName(); runCurrent()
        assertEquals("Новая задача", controller.state.value.selectedChat?.title)
        assertEquals("Новая задача", store.value.catalog?.priority?.single()?.title)
        assertEquals("Новая задача", store.value.selectedChatSummary?.title)
        assertEquals("Keep this draft", controller.state.value.draft)
        assertEquals(1, api.requests.size); assertTrue(store.value.pendingRenames.isEmpty())
        assertNull(controller.state.value.chatRename)
    }

    @Test fun lostRenameAcknowledgementKeepsTheSameOperationAfterRecreation() = runTest {
        var lost = true
        val api = object : RenameApi() {
            override suspend fun renameThread(token: String, id: String, request: RenameThreadRequest): CommandResult {
                val response = super.renameThread(token, id, request)
                if (lost) throw ApiFailure(0, "Lost acknowledgement", true)
                return response
            }
        }
        val store = RenameStore(); val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.openChatRename(); controller.editChatName("Recovered"); controller.saveChatName(); runCurrent()
        val operation = store.value.pendingRenames["old"]!!.operationId
        assertTrue(controller.state.value.chatRename!!.uncertain)
        lost = false
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); restored.openChatRename(); restored.saveChatName(); runCurrent()
        assertEquals(listOf(operation, operation), api.requests.map { it.operationId })
        assertTrue(store.value.pendingRenames.isEmpty()); assertEquals("Recovered", restored.state.value.selectedChat?.title)
    }

    @Test fun renameWaitsForDurableAdmissionAndLateSuccessCannotChangeTheSelectedChat() = runTest {
        val gate = CompletableDeferred<Unit>()
        val api = object : RenameApi() {
            override suspend fun renameThread(token: String, id: String, request: RenameThreadRequest): CommandResult {
                gate.await(); return super.renameThread(token, id, request)
            }
        }
        val store = RenameStore(); val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.openChatRename(); controller.editChatName("Saved name"); store.fail = true
        controller.saveChatName(); runCurrent(); assertTrue(api.requests.isEmpty())
        store.fail = false; controller.saveChatName(); runCurrent()
        controller.select(null); gate.complete(Unit); runCurrent()
        assertNull(controller.state.value.selectedId); assertNull(controller.state.value.chatRename)
        assertEquals("Saved name", store.value.catalog?.priority?.single()?.title)
        assertEquals("Keep this draft", store.value.drafts["old"])
    }
}
