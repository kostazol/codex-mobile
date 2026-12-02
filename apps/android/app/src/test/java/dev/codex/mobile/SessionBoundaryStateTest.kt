package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

private val boundaryCapabilities = Capabilities(commands = true, composer = true, messageQueue = true)
private fun boundarySession(name: String) = Session(1, "$name-server", "$name-host", boundaryCapabilities, "$name-device", "$name-access", "$name-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private open class BoundaryApi(val session: Session) : MobileApi {
    val sent = mutableListOf<MessageRequest>()
    val pairOperations = mutableListOf<String>()
    override suspend fun pair(secret: String, operationId: String): Session { pairOperations += operationId; return session }
    override suspend fun refresh(token: String, operationId: String) = session
    override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("chat-01", "Synthetic chat", 1, "idle")), revision = "chats", observedAt = 1000, activityCoverage = "complete"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
    override suspend fun logout(token: String) {}
    override suspend fun composer(token: String, id: String) = ComposerOptions(models = listOf(ComposerModel("model-a", "Synthetic model", efforts = listOf("low"), defaultEffort = "low")), selectedModel = "model-a", selectedEffort = "low", canSend = true)
    override suspend fun queue(token: String, id: String, revision: String?) = Reply(QueuePage(1, id, emptyList(), "queue", 1000))
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sent += body; return CommandResult(body.operationId, "accepted", "send") }
}

private open class BoundaryStore(var value: SavedState) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}

@OptIn(ExperimentalCoroutinesApi::class)
class SessionBoundaryStateTest {
    @Test fun preferencesEditedDuringPairCommitSurviveActivationAndRestoration() = runTest {
        val old = BoundaryApi(boundarySession("old")); val fresh = BoundaryApi(boundarySession("new"))
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>()
        val store = object : BoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session)) {
            override suspend fun save(value: SavedState) {
                if (value.session == fresh.session && !entered.isCompleted) { entered.complete(Unit); release.await() }
                super.save(value)
            }
        }
        val c = MobileController({ if (it.contains("new")) fresh else old }, store, backgroundScope) { 1000 }
        try {
            runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent(); assertTrue(entered.isCompleted)
            c.theme("light"); c.keepAwake(false); runCurrent()
            assertEquals(old.session, c.state.value.session)
            release.complete(Unit); runCurrent(); advanceTimeBy(121); runCurrent()
            assertEquals(fresh.session, c.state.value.session); assertEquals("light", c.state.value.theme); assertFalse(c.state.value.keepAwake)
            assertEquals("The committed new pairing must keep the latest preferences", "light", store.value.theme); assertFalse(store.value.keepAwake)
            val restored = MobileController({ fresh }, store, backgroundScope) { 1000 }; runCurrent()
            assertEquals(fresh.session, restored.state.value.session); assertEquals("light", restored.state.value.theme); assertFalse(restored.state.value.keepAwake)
            restored.background()
        } finally { release.complete(Unit); c.background(); runCurrent() }
    }

    @Test fun lateUnauthorizedCommandCannotReplayItsPayloadIntoANewlyPairedHost() = runTest {
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>()
        val old = object : BoundaryApi(boundarySession("old")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                entered.complete(Unit); withContext(NonCancellable) { release.await() }
                throw ApiFailure(401, "Synthetic old access expired")
            }
        }
        val fresh = BoundaryApi(boundarySession("new"))
        val store = BoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "chat-01"))
        val c = MobileController({ origin -> if (origin.contains("new")) fresh else old }, store, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.draft("Original synthetic private request"); c.sendNow(); runCurrent(); assertTrue(entered.isCompleted)
            c.logout(); runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent()
            c.select("chat-01"); runCurrent(); c.draft("Independent new draft")
            release.complete(Unit); runCurrent()
            assertTrue("A cancelled old request must not dispatch through the new host API", fresh.sent.isEmpty())
            assertEquals(fresh.session, c.state.value.session); assertEquals("Independent new draft", c.state.value.draft)
        } finally { release.complete(Unit); c.background(); runCurrent() }
    }

    @Test fun lateRevocationFromTheOldHostCannotEraseNewPairingOrDrafts() = runTest {
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>()
        val old = object : BoundaryApi(boundarySession("old")) {
            override suspend fun identity(token: String): Identity {
                entered.complete(Unit); withContext(NonCancellable) { release.await() }
                throw ApiFailure(401, "Synthetic old device revoked", code = "device_revoked")
            }
        }
        val fresh = BoundaryApi(boundarySession("new"))
        val store = BoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "chat-01"))
        val c = MobileController({ origin -> if (origin.contains("new")) fresh else old }, store, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); assertTrue(entered.isCompleted)
            c.logout(); runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent()
            c.select("chat-01"); runCurrent(); c.draft("Independent new draft")
            release.complete(Unit); runCurrent()
            assertEquals("Old revocation must not clear the current host", fresh.session, c.state.value.session)
            assertEquals(fresh.session, store.value.session); assertEquals("Independent new draft", c.state.value.draft)
        } finally { release.complete(Unit); c.background(); runCurrent() }
    }

    @Test fun failedPairPersistenceKeepsTheWorkingSessionUntilTheExactRetryCommits() = runTest {
        val old = BoundaryApi(boundarySession("old")); val fresh = BoundaryApi(boundarySession("new")); var refusing = true
        val store = object : BoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "chat-01", drafts = mapOf("chat-01" to "Original draft"), theme = "light")) {
            override suspend fun save(value: SavedState) {
                if (refusing && value.session?.serverId == fresh.session.serverId) throw java.io.IOException("Synthetic private-store refusal")
                super.save(value)
            }
        }
        val c = MobileController({ origin -> if (origin.contains("new")) fresh else old }, store, backgroundScope) { 1000 }
        try {
            runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent()
            assertNotNull(c.state.value.pairError); assertEquals(old.session, store.value.session)
            c.foreground(); runCurrent()
            assertEquals("A refused credential save cannot replace the active session", old.session, c.state.value.session)
            assertEquals("Original draft", c.state.value.draft)
            c.background(); refusing = false; c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent()
            assertEquals(fresh.session, c.state.value.session); assertEquals(fresh.session, store.value.session)
            assertEquals(1, fresh.pairOperations.distinct().size); assertEquals("light", c.state.value.theme)
        } finally { c.background(); runCurrent() }
    }
}
