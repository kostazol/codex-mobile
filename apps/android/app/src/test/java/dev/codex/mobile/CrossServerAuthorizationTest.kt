package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class CrossServerAuthorizationTest {
    private val a = "https://a.example.invalid"
    private val b = "https://b.example.invalid"

    @Test fun inactiveRefreshCommitsOnlyItsOwnProfileAndUsesTheExistingOperationId() = runTest {
        val selected = session("a")
        val expired = session("b").copy(accessExpiresAt = 1)
        val fresh = session("b").copy(accessToken = "b-fresh-access")
        val store = TestStore(SavedState(serverUrl = a, session = selected, selectedId = "same", drafts = mapOf("same" to "A draft"),
            inactiveServers = listOf(SavedState(serverUrl = b, session = expired, selectedId = "same", drafts = mapOf("same" to "B draft"),
                pendingRefreshId = "existing-refresh"))))
        val reads = mutableListOf<String>()
        val api = TestApi({ token ->
            assertEquals(fresh.accessToken, token)
            identity(fresh)
        }) { token, operationId ->
            assertEquals(expired.refreshToken, token)
            assertEquals("existing-refresh", operationId)
            assertEquals(operationId, store.value.inactiveServers.single().pendingRefreshId)
            fresh
        }
        val observed = mutableListOf<Session>()
        val owner = MobileSessionOwner({ origin ->
            reads += origin
            if (origin == b) api else TestApi { _, _ -> error("Selected server refresh not expected") }
        }, store, { 1000 }, StandardTestDispatcher(testScheduler))
        owner.restore()
        owner.sessions.changed = { observed += it }

        assertEquals(fresh.accessToken, owner.sessions.authorizedOn(b) { it })
        assertEquals(listOf(a, b), reads)
        assertEquals(a, store.value.serverUrl)
        assertEquals(selected, store.value.session)
        assertEquals("A draft", store.value.drafts["same"])
        assertEquals("B draft", store.value.inactiveServers.single().drafts["same"])
        assertEquals(fresh, store.value.inactiveServers.single().session)
        assertNull(store.value.inactiveServers.single().pendingRefreshId)
        assertTrue(observed.isEmpty())
    }

    @Test fun anInactiveRefreshSharesItsGateWithTheNewForegroundOwner() = runTest {
        val selected = session("a")
        val expired = session("b").copy(accessExpiresAt = 1)
        val fresh = session("b").copy(accessToken = "b-fresh-access")
        val entered = CompletableDeferred<Unit>()
        val reply = CompletableDeferred<Session>()
        val store = TestStore(SavedState(serverUrl = a, session = selected, selectedId = "same", drafts = mapOf("same" to "A draft"),
            inactiveServers = listOf(SavedState(serverUrl = b, session = expired, selectedId = "same", drafts = mapOf("same" to "B draft")))))
        var refreshes = 0
        val api = TestApi({ token ->
            assertEquals(fresh.accessToken, token)
            identity(fresh)
        }) { token, operationId ->
            refreshes++
            assertEquals(expired.refreshToken, token)
            assertEquals(operationId, store.value.inactiveServers.single().pendingRefreshId)
            entered.complete(Unit)
            reply.await()
        }
        val owner = MobileSessionOwner({ origin -> if (origin == b) api else TestApi { _, _ -> error("Unexpected refresh") } },
            store, { 1000 }, StandardTestDispatcher(testScheduler))
        owner.restore()

        val background = async { owner.sessions.authorizedOn(b) { it } }
        entered.await()
        owner.sessions.switchServer(b, {}, {})
        val foreground = async { owner.sessions.authorized { it } }
        runCurrent()
        assertFalse(foreground.isCompleted)

        reply.complete(fresh)
        assertEquals(fresh.accessToken, background.await())
        assertEquals(fresh.accessToken, foreground.await())
        assertEquals(1, refreshes)
        assertEquals(b, store.value.serverUrl)
        assertEquals(fresh, store.value.session)
        assertEquals("B draft", store.value.drafts["same"])
        assertNull(store.value.pendingRefreshId)
        assertEquals("A draft", store.value.inactiveServers.single().drafts["same"])
    }

    @Test fun aDifferentHostCannotReadTheCatalogOrChangeTheSavedPairing() = runTest {
        val selected = session("a")
        val saved = session("b")
        val original = SavedState(serverUrl = a, session = selected, inactiveServers = listOf(SavedState(serverUrl = b,
            session = saved, drafts = mapOf("same" to "Keep this draft"))))
        val store = TestStore(original)
        val api = TestApi({ token ->
            assertEquals(saved.accessToken, token)
            identity(saved).copy(accountEpoch = "different-pairing-namespace")
        }) { _, _ -> error("Host identity mismatch must not refresh") }
        val owner = MobileSessionOwner({ api }, store, { 1000 }, StandardTestDispatcher(testScheduler))
        owner.restore()

        try {
            owner.sessions.authorizedOn(b) { fail("A replacement host must not supply catalog data") }
            fail("The saved pairing identity must match")
        } catch (error: ApiFailure) {
            assertEquals("server_identity_changed", error.code)
        }
        assertEquals(original, store.value)
        assertEquals(saved, owner.persistence.savedConnection(b)?.session)
    }

    @Test fun backgroundPushAuthorizesTheSavedDeviceWithoutUsingTheSelectedServer() = runTest {
        val foreground = session("a")
        val background = session("b").copy(accessExpiresAt = 1)
        val refreshed = session("b").copy(accessToken = "b-fresh-access")
        val store = TestStore(SavedState(serverUrl = a, session = foreground,
            inactiveServers = listOf(SavedState(serverUrl = b, session = background))))
        val pushApi = TestApi { token, _ ->
            assertEquals(background.refreshToken, token)
            refreshed
        }
        val owner = MobileSessionOwner({ origin ->
            if (origin == b) pushApi else TestApi { _, _ -> error("Unexpected foreground refresh") }
        }, store, { 1000 }, StandardTestDispatcher(testScheduler))
        owner.restore()

        owner.sessions.authorizedPushOn(b, { pairing ->
            assertEquals(b, pairing.origin)
            assertEquals(background.serverId, pairing.session?.serverId)
            assertEquals(background.deviceId, pairing.session?.deviceId)
        }) { token ->
            assertTrue(this === pushApi)
            assertEquals(refreshed.accessToken, token)
        }

        assertEquals(a, store.value.serverUrl)
        assertEquals(foreground, store.value.session)
        assertEquals(refreshed, store.value.inactiveServers.single().session)

        // Logout invalidates the active owner immediately, before its storage write.
        owner.sessions.invalidate()
        val detached = runCatching {
            owner.sessions.authorizedPushOn(a, {}) { fail("A detached owner cannot send Push work") }
        }
        assertTrue(detached.exceptionOrNull() is CancellationException)
        assertEquals(refreshed.accessToken, owner.sessions.authorizedPushOn(b, {}) { it })
    }

    private fun session(name: String) = Session(1, "$name-server", "$name-epoch", Capabilities(), "$name-device",
        "$name-access", "$name-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
    private fun identity(session: Session) = Identity(session.apiVersion, session.serverId, session.accountEpoch, session.capabilities)

    private class TestStore(var value: SavedState) : PrivateStore {
        override suspend fun load() = value
        override suspend fun save(value: SavedState) { this.value = value }
    }

    private class TestApi(private val hostIdentity: (String) -> Identity = { error("Unexpected identity read") },
        private val refreshSession: suspend (String, String) -> Session) : MobileApi {
        override suspend fun refresh(token: String, operationId: String) = refreshSession(token, operationId)
        override suspend fun pair(secret: String, operationId: String): Session = error("Unexpected pair")
        override suspend fun identity(token: String): Identity = hostIdentity(token)
        override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> = error("Unexpected catalog read")
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> = error("Unexpected history read")
        override suspend fun logout(token: String): Unit = error("Unexpected logout")
    }
}
