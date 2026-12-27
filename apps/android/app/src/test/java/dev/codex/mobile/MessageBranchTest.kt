package dev.codex.mobile

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.decodeFromString
import org.junit.Assert.*
import org.junit.Test

private fun branchSession() = Session(1, "server", "account", Capabilities(messageBranching = true, composer = true, commands = true), "device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private class BranchStore(var value: SavedState) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}
private class BranchApi(private val original: HistoryPage) : MobileApi {
    val requests = mutableListOf<BranchRequest>(); var lose = false
    val sent = mutableListOf<MessageRequest>()
    var sourceEffort = "ultra"
    override suspend fun composer(token: String, id: String) = ComposerOptions(
        models = listOf(ComposerModel("source-model", "Source", efforts = listOf("low", "xhigh", "ultra"), defaultEffort = "low")),
        selectedModel = "source-model", selectedEffort = if (id == "one") sourceEffort else "xhigh", canSend = true)
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
        assertEquals("branch", id)
        sent += body
        return CommandResult(body.operationId, "accepted", "send")
    }
    override suspend fun branch(token: String, id: String, request: BranchRequest): CreateThreadResult {
        assertEquals("one", id); requests += request
        if (lose) throw ApiFailure(504, "Lost acknowledgement", code = "command_outcome_unknown")
        return CreateThreadResult(request.operationId, "accepted", "branch", Chat("branch", "Branch", 1000, "idle"))
    }
    override suspend fun pair(secret: String, operationId: String) = branchSession()
    override suspend fun refresh(token: String, operationId: String) = branchSession()
    override suspend fun identity(token: String) = Identity(1, "server", "account", branchSession().capabilities)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("one", "Source", 1000, "idle")), revision = "chats", observedAt = 1000, activityCoverage = "observed"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(original.copy(threadId = id))
    override suspend fun logout(token: String) {}
}

@OptIn(ExperimentalCoroutinesApi::class)
class MessageBranchTest {
    @Test fun productionCSharpBranchCapabilityAndReceiptPreserveSourceAndReturnNavigation() = runTest {
        val wire = lifecycleWireFixture(); assertTrue(wire.capabilities.messageBranching)
        assertTrue(wire.capabilities.liveEvents)
        val history = fixture(); val requests = mutableListOf<BranchRequest>()
        val api = object : MobileApi by BranchApi(history) {
            override suspend fun identity(token: String) = Identity(1, "server", "account", wire.capabilities)
            // This fixture advertises live updates. Model an idle long poll on
            // the virtual clock so runCurrent can drain the foreground reads.
            override suspend fun waitForChanges(token: String, threadId: String?, catalogRevision: String?,
                historyRevision: String?, activityRevision: String?, timeoutMs: Int): LiveWaitResult {
                assertTrue(timeoutMs > 0)
                delay(timeoutMs.toLong())
                return LiveWaitResult()
            }
            override suspend fun branch(token: String, id: String, request: BranchRequest): CreateThreadResult {
                assertEquals("one", id); requests += request; return wire.branch.copy(operationId = request.operationId)
            }
        }
        val store = store(history).apply { value = value.copy(session = branchSession().copy(capabilities = wire.capabilities)) }
        val attachment = Attachment("source-file", "notes.txt", "text/plain", 5, Long.MAX_VALUE)
        store.value = store.value.copy(attachments = mapOf("one" to listOf(attachment)))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val message = c.state.value.history!!.turns.single().messages.last(); assertTrue(canBranchMessage(c.state.value, "earlier", message))
        c.branchFromMessage("earlier", message); runCurrent(); assertEquals(wire.branch.thread?.id, c.state.value.selectedId)
        assertEquals("Keep original draft", store.value.drafts["one"]); assertEquals(listOf(attachment), store.value.attachments["one"])
        assertEquals("one", c.state.value.parentChat?.id); assertFalse(c.state.value.isSubagent); assertNull(store.value.pendingBranch); assertEquals(1, requests.size)
        c.backToParent(); runCurrent(); assertEquals("one", c.state.value.selectedId); assertEquals("Keep original draft", c.state.value.draft)
    }
    private fun fixture(): HistoryPage = javaClass.classLoader!!.getResourceAsStream("branch-history.json")!!.bufferedReader().use { WireJson.decodeFromString(it.readText()) }
    private fun store(history: HistoryPage) = BranchStore(SavedState(serverUrl = "https://example.com", session = branchSession(), selectedId = "one", selectedChatSummary = Chat("one", "Source", 1000, "idle"), drafts = mapOf("one" to "Keep original draft"), snapshots = mapOf("one" to Snapshot(history, 1000, HISTORY_PROJECTION_VERSION))))

    @Test fun adapterProducedBranchActionPreservesDraftAndReturnsToSourceAfterRecreation() = runTest {
        val history = fixture(); val api = BranchApi(history); val store = store(history)
        val attachment = Attachment("source-file", "notes.txt", "text/plain", 5, Long.MAX_VALUE)
        store.value = store.value.copy(attachments = mapOf("one" to listOf(attachment)), composerSelections = mapOf("one" to ComposerSelection("source-model", "low")))
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        val message = controller.state.value.history!!.turns.single().messages.last()
        assertTrue(canBranchMessage(controller.state.value, "earlier", message))
        controller.rememberHistoryPosition("one", 3, 17, false, "earlier:answer")
        controller.branchFromMessage("earlier", message); runCurrent()
        assertEquals("branch", controller.state.value.selectedId)
        assertEquals("", controller.state.value.draft); assertEquals("Keep original draft", store.value.drafts["one"])
        assertTrue(controller.state.value.attachments.isEmpty())
        assertEquals(listOf(attachment), store.value.attachments["one"])
        assertEquals("source-model", store.value.composerSelections["one"]?.model)
        assertFalse(controller.state.value.isSubagent); assertEquals("one", controller.state.value.parentChat!!.id)
        assertNull(store.value.pendingBranch); assertEquals(1, api.requests.size)
        controller.background()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        assertEquals("one", restored.state.value.parentChat!!.id)
        restored.backToParent(); runCurrent()
        assertEquals("one", restored.state.value.selectedId); assertEquals("Keep original draft", restored.state.value.draft)
        assertEquals(listOf(attachment), store.value.attachments["one"])
    }

    @Test fun branchKeepsTheDisplayedPairThroughRefreshAndFirstSend() = runTest {
        val history = fixture(); val api = BranchApi(history); val store = store(history)
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertEquals("ultra", c.state.value.selectedEffort)
        c.branchFromMessage("earlier", history.turns.single().messages.last()); runCurrent()
        c.refreshComposer(); runCurrent()
        assertEquals("xhigh", c.state.value.composer?.selectedEffort)
        assertEquals("ultra", c.state.value.selectedEffort)
        c.draft("First branch message"); c.sendNow(); runCurrent()
        assertEquals("source-model", api.sent.single().model)
        assertEquals("ultra", api.sent.single().effort)
        c.background()
    }

    @Test fun lostBranchAcknowledgementRetainsTheExactOperationAcrossRestart() = runTest {
        val history = fixture(); val api = BranchApi(history).apply { lose = true }; val store = store(history)
        val first = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); first.foreground(); runCurrent()
        val message = history.turns.single().messages.last()
        first.branchFromMessage("earlier", message); runCurrent()
        val pending = store.value.pendingBranch!!; assertTrue(first.state.value.branch!!.uncertain)
        assertEquals("one", first.state.value.selectedId); first.background()
        api.sourceEffort = "low"
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        api.lose = false; restored.retryBranch(); runCurrent()
        assertEquals(listOf(pending.request, pending.request), api.requests)
        assertEquals("branch", restored.state.value.selectedId); assertNull(store.value.pendingBranch)
        assertEquals("ultra", store.value.composerSelections["branch"]?.effort)
        assertFalse(canBranchMessage(first.state.value.copy(isSubagent = true), "earlier", message))
        assertFalse(canBranchMessage(first.state.value, "earlier", message.copy(branchable = false)))
        assertFalse(canBranchMessage(first.state.value.copy(history = history.copy(turns = history.turns.map { it.copy(status = "inProgress") })), "earlier", message))
    }
}
