package dev.codex.mobile

import java.io.IOException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private val logoutSession = Session(1, "server", "host", Capabilities(), "device", "access", "permanent", Long.MAX_VALUE, Long.MAX_VALUE)
private class LogoutTransport : MobileApi {
    var pairs = 0
    var revocations = 0
    var refuseRevocation = false
    var refusePairing = false
    override suspend fun pair(secret: String, operationId: String): Session { pairs++; if (refusePairing) throw IOException("Synthetic pairing failure"); return logoutSession }
    override suspend fun refresh(token: String, operationId: String) = logoutSession
    override suspend fun identity(token: String) = Identity(1, "server", "host", Capabilities())
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply<ChatPage>()
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply<HistoryPage>()
    override suspend fun logout(token: String) { revocations++; if (refuseRevocation) throw IOException("Synthetic offline PC") }
}

@OptIn(ExperimentalCoroutinesApi::class)
class LogoutRecoveryTest {
    @Test fun recreatedControllerRetainsLocalAndRemoteCleanupForTheSharedOwner() = runTest {
        var refuseClear = true
        var written = SavedState(serverUrl = "https://example.com", session = logoutSession, drafts = mapOf("chat" to "Old draft"))
        val disk = object : PrivateStore {
            override suspend fun load() = written
            override suspend fun save(value: SavedState) {
                if (value.session == null && refuseClear) throw IOException("Synthetic clear failure")
                written = value
            }
        }
        val api = LogoutTransport().apply { refuseRevocation = true }
        val computation = StandardTestDispatcher(testScheduler)
        val owner = MobileSessionOwner({ api }, disk, { 1000 }, computation)
        fun controller() = MobileController(backgroundScope, computation, { error("No capture requested") }, { 1000 }, owner)
        val original = controller()
        runCurrent(); original.logout(); runCurrent()
        assertEquals(logoutSession, written.session)
        assertEquals(1, api.revocations)

        val recreated = controller()
        runCurrent()
        assertNull(recreated.state.value.session)
        assertTrue(recreated.state.value.privateClearPending)
        assertTrue(recreated.state.value.remoteLogoutPending)
        recreated.pair("https://example.com", "new-secret")
        runCurrent()
        assertEquals(0, api.pairs)

        refuseClear = false
        api.refuseRevocation = false
        recreated.logout(); runCurrent()
        assertNull(written.session)
        assertTrue(written.drafts.isEmpty())
        assertEquals(2, api.revocations)
        assertFalse(recreated.state.value.privateClearPending)
        assertFalse(recreated.state.value.remoteLogoutPending)
    }

    @Test fun aNewPairCannotOverwriteAnInflightOrRefusedLocalClear() = runTest {
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>()
        var refuse = true
        var written = SavedState(serverUrl = "https://example.com", session = logoutSession)
        val disk = object : PrivateStore {
            override suspend fun load() = written
            override suspend fun save(value: SavedState) {
                if (value.session == null && refuse) { entered.complete(Unit); release.await(); throw IOException("Synthetic clear failure") }
                written = value
            }
        }
        val api = LogoutTransport()
        val controller = MobileController({ api }, disk, backgroundScope) { 1000 }
        runCurrent(); controller.logout(); runCurrent(); assertTrue(entered.isCompleted)
        assertTrue(controller.state.value.privateClearBusy)
        controller.pair("https://example.com", "new-secret"); runCurrent(); assertEquals(0, api.pairs)
        release.complete(Unit); runCurrent()
        assertTrue(controller.state.value.privateClearPending); assertEquals(1, api.revocations)
        controller.pair("https://example.com", "new-secret"); runCurrent(); assertEquals(0, api.pairs)
        refuse = false; controller.logout(); runCurrent()
        assertFalse(controller.state.value.privateClearPending); assertNull(written.session)
        controller.pair("https://example.com", "new-secret"); runCurrent(); assertEquals(1, api.pairs)
    }

    @Test fun remoteRevocationCanBeRetriedAfterSuccessfulLocalCleanup() = runTest {
        var written = SavedState(serverUrl = "https://example.com", session = logoutSession)
        val disk = object : PrivateStore {
            override suspend fun load() = written
            override suspend fun save(value: SavedState) { written = value }
        }
        val api = LogoutTransport().apply { refuseRevocation = true }
        val controller = MobileController({ api }, disk, backgroundScope) { 1000 }
        runCurrent(); controller.logout(); runCurrent()
        assertNull(written.session); assertNull(controller.state.value.session)
        assertFalse(controller.state.value.privateClearPending)
        assertTrue(controller.state.value.remoteLogoutPending); assertEquals(1, api.revocations)
        api.refuseRevocation = false; controller.logout(); runCurrent()
        assertEquals(2, api.revocations)
        assertFalse(controller.state.value.remoteLogoutPending); assertNull(controller.state.value.pairError)
        assertNull(written.session)
    }

    @Test fun failedPairingDoesNotDiscardThePreviousRemoteRevocationRetry() = runTest {
        var written = SavedState(serverUrl = "https://example.com", session = logoutSession)
        val disk = object : PrivateStore {
            override suspend fun load() = written
            override suspend fun save(value: SavedState) { written = value }
        }
        val api = LogoutTransport().apply { refuseRevocation = true }
        val controller = MobileController({ api }, disk, backgroundScope) { 1000 }
        runCurrent(); controller.logout(); runCurrent(); assertEquals(1, api.revocations)
        api.refusePairing = true
        controller.pair("https://example.com", "new-secret"); runCurrent()
        assertNull(controller.state.value.session)
        api.refuseRevocation = false
        controller.logout(); runCurrent()
        assertEquals("A failed pair must retain the older revocation retry", 2, api.revocations)
        assertNull(written.session)
    }
}
