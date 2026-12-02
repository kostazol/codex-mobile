package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineExceptionHandler
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

internal val writeCapabilities = Capabilities(commands = true, composer = true, messageQueue = true)
internal fun writeSession(name: String) = Session(1, "$name-server", "$name-account", writeCapabilities, "$name-device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
internal open class WriteBoundaryApi(val session: Session) : MobileApi {
    val sends = mutableListOf<MessageRequest>()
    val changes = mutableListOf<QueueMutation>()
    val page = QueuePage(1, "shared-chat", listOf(QueueItem("queued-row", MessageRequest("source-item", "Queued request", "model-a", "low"), emptyList(), "queued", createdAt = 1, canSendNow = true)), "queue", 1000, source = "codex")
    override suspend fun pair(secret: String, operationId: String) = session
    override suspend fun refresh(token: String, operationId: String) = session
    override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("shared-chat", "Synthetic work", 1, "running")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
    override suspend fun composer(token: String, id: String) = ComposerOptions(models = listOf(ComposerModel("model-a", "Synthetic model", efforts = listOf("low"), defaultEffort = "low")), selectedModel = "model-a", selectedEffort = "low", canSend = true, canStop = true)
    override suspend fun queue(token: String, id: String, revision: String?) = Reply(page)
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sends += body; return CommandResult(body.operationId, "accepted", "send") }
    override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage { changes += mutation; return page.copy(revision = "changed") }
    override suspend fun logout(token: String) {}
}
internal class WriteBoundaryStore(var value: SavedState) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}

@OptIn(ExperimentalCoroutinesApi::class)
class DispatchOwnershipStateTest {
    @Test fun storageFailureWhileRecordingANetworkErrorCannotEscapeTheCommandAndLoseItsRetry() = runTest {
        var refusing = false
        val errors = mutableListOf<Throwable>()
        val scope = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler) + CoroutineExceptionHandler { _, error -> errors += error })
        val api = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sends += body
                if (sends.size == 1) { refusing = true; throw ApiFailure(0, "Synthetic connection loss", true) }
                return CommandResult(body.operationId, "accepted", "send")
            }
        }
        val stored = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = api.session, selectedId = "shared-chat"))
        val disk = object : PrivateStore {
            override suspend fun load() = stored.value
            override suspend fun save(value: SavedState) { if (refusing) throw java.io.IOException("Synthetic storage refusal"); stored.value = value }
        }
        val c = MobileController({ api }, disk, scope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.draft("Retain this exact request"); c.send(); runCurrent()
            assertTrue("Expected local write failures must stay in recoverable command state", errors.isEmpty())
            assertTrue(c.state.value.pendingSend); assertEquals("Retain this exact request", c.state.value.draft)
            refusing = false; c.send(); runCurrent()
            assertEquals(2, api.sends.size); assertEquals(api.sends[0], api.sends[1]); assertFalse(c.state.value.pendingSend)
        } finally { scope.cancel(); runCurrent() }
    }

    @Test fun oldSendCleanupCannotReleaseTheNewHostsSameChatCommand() = runTest {
        val oldRelease = CompletableDeferred<Unit>(); val newRelease = CompletableDeferred<Unit>()
        val old = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sends += body; withContext(NonCancellable) { oldRelease.await() }; return CommandResult(body.operationId, "accepted", "send")
            }
        }
        val fresh = object : WriteBoundaryApi(writeSession("new")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sends += body; newRelease.await(); return CommandResult(body.operationId, "accepted", "send")
            }
        }
        val store = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "shared-chat"))
        val c = MobileController({ if (it.contains("new")) fresh else old }, store, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.draft("Old request"); c.send(); runCurrent(); assertEquals(1, old.sends.size)
            c.logout(); runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent(); c.select("shared-chat"); runCurrent()
            c.draft("New independent request"); c.send(); runCurrent(); assertEquals(1, fresh.sends.size)
            oldRelease.complete(Unit); runCurrent(); c.send(); runCurrent()
            assertEquals("Old cleanup must not admit another request while the new command is active", 1, fresh.sends.size)
            assertTrue(c.state.value.sending); assertEquals("New independent request", c.state.value.draft)
        } finally { oldRelease.complete(Unit); newRelease.complete(Unit); c.background(); runCurrent() }
    }

    @Test fun oldQueueMutationCleanupCannotReleaseTheNewHostsSameChatMutation() = runTest {
        val oldRelease = CompletableDeferred<Unit>(); val newRelease = CompletableDeferred<Unit>()
        val old = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
                changes += mutation; withContext(NonCancellable) { oldRelease.await() }; return page.copy(revision = "old-result")
            }
        }
        val fresh = object : WriteBoundaryApi(writeSession("new")) {
            override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
                changes += mutation; newRelease.await(); return page.copy(revision = "new-result")
            }
        }
        val store = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "shared-chat"))
        val c = MobileController({ if (it.contains("new")) fresh else old }, store, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.editQueued("queued-row", "Old edit"); runCurrent(); assertEquals(1, old.changes.size)
            c.logout(); runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent(); c.select("shared-chat"); runCurrent()
            c.draft("Independent main draft"); c.editQueued("queued-row", "New edit"); runCurrent(); assertEquals(1, fresh.changes.size)
            oldRelease.complete(Unit); runCurrent(); c.retryQueueMutation(); runCurrent()
            assertEquals("Old cleanup must not release the new queue mutation slot", 1, fresh.changes.size)
            assertTrue(c.state.value.queueMutating); assertEquals("Independent main draft", c.state.value.draft)
        } finally { oldRelease.complete(Unit); newRelease.complete(Unit); c.background(); runCurrent() }
    }
}
