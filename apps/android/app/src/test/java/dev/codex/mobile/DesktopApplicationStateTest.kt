package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test
import kotlinx.serialization.Serializable

private open class DesktopApi : MobileApi {
    var reads = 0
    val starts = mutableListOf<DesktopApplicationStart>()
    var status = DesktopApplicationStatus(1, true, false, "00000000-0000-4000-8000-000000000001", true, null)
    override suspend fun desktopStatus(token: String): DesktopApplicationStatus { reads++; return status }
    override suspend fun startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult { starts += request; return DesktopApplicationResult(request.operationId, "accepted", true) }
    override suspend fun pair(secret: String, operationId: String): Session = error("No enrollment in activation checks")
    override suspend fun refresh(token: String, operationId: String): Session = error("No credential change in activation checks")
    override suspend fun identity(token: String): Identity = error("Activation must not require a Codex source")
    override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> = error("No chat reads")
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> = error("No history reads")
    override suspend fun logout(token: String) = error("No logout")
}
private fun authorized(api: MobileApi) = object : AuthorizedSession {
    override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T) = block(api, "synthetic-access")
}

@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class DesktopApplicationStateTest {
    @Serializable private data class DesktopFixture(val stopped: DesktopApplicationStatus, val running: DesktopApplicationStatus, val accepted: DesktopApplicationResult)
    @Test fun productionCSharpDesktopStatusAndReceiptDriveTheSameExplicitAction() = runTest {
        val wire = requireNotNull(javaClass.classLoader!!.getResourceAsStream("csharp-desktop.json")).bufferedReader().use { WireJson.decodeFromString<DesktopFixture>(it.readText()) }
        val api = object : DesktopApi() {
            override suspend fun startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult { starts += request; status = wire.running; return wire.accepted.copy(operationId = request.operationId) }
        }.apply { status = wire.stopped }
        val coordinator = DesktopApplicationCoordinator(authorized(api), backgroundScope) { fail("Unexpected revoke") }
        coordinator.refresh(); runCurrent(); assertTrue(api.starts.isEmpty()); assertTrue(coordinator.state.value.status!!.canStart)
        coordinator.start(); runCurrent(); assertEquals(wire.stopped.hostInstance, api.starts.single().expectedHost)
        coordinator.refresh(); runCurrent(); assertEquals(wire.running, coordinator.state.value.status); assertEquals(1, api.starts.size)
    }
    @Test fun settingsReadNeverStartsCodexAndExplicitStartIsCoalesced() = runTest {
        val gate = CompletableDeferred<Unit>()
        val api = object : DesktopApi() {
            override suspend fun startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult { starts += request; gate.await(); return DesktopApplicationResult(request.operationId, "accepted", true) }
        }
        val coordinator = DesktopApplicationCoordinator(authorized(api), backgroundScope) { fail("Unexpected revoke") }
        coordinator.refresh(); runCurrent(); assertEquals(1, api.reads); assertTrue(api.starts.isEmpty())
        coordinator.start(); coordinator.start(); runCurrent(); assertEquals(1, api.starts.size)
        assertEquals(api.status.hostInstance, api.starts.single().expectedHost); assertTrue(coordinator.state.value.busy)
        gate.complete(Unit); runCurrent(); assertEquals(true, coordinator.state.value.status?.running); assertFalse(coordinator.state.value.status!!.canStart)
        coordinator.start(); runCurrent(); assertEquals(1, api.starts.size)
    }

    @Test fun lostReplyHasOneUncertainStateAndRefreshNeverReplaysACommand() = runTest {
        val api = object : DesktopApi() {
            override suspend fun startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult { starts += request; throw ApiFailure(0, "Synthetic connection loss", true) }
        }
        val coordinator = DesktopApplicationCoordinator(authorized(api), backgroundScope) { fail("Unexpected revoke") }
        coordinator.refresh(); runCurrent(); coordinator.start(); runCurrent(); assertTrue(coordinator.state.value.uncertain)
        coordinator.start(); runCurrent(); assertEquals(1, api.starts.size)
        api.status = api.status.copy(running = true, canStart = false)
        coordinator.refresh(); runCurrent(); assertEquals(1, api.starts.size); assertFalse(coordinator.state.value.error); assertFalse(coordinator.state.value.uncertain)
        coordinator.start(); runCurrent(); assertEquals(1, api.starts.size)
    }

    @Test fun stoppedSettingsIgnoreLateRepliesAndRequireFreshStatusForAnotherStart() = runTest {
        val gate = CompletableDeferred<Unit>(); val api = object : DesktopApi() {
            override suspend fun startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult = withContext(NonCancellable) { starts += request; gate.await(); DesktopApplicationResult(request.operationId, "accepted", true) }
        }
        val coordinator = DesktopApplicationCoordinator(authorized(api), backgroundScope) { fail("Unexpected revoke") }
        coordinator.refresh(); runCurrent(); coordinator.start(); runCurrent(); coordinator.stop(); gate.complete(Unit); runCurrent()
        assertTrue(coordinator.state.value.uncertain); assertEquals(false, coordinator.state.value.status?.running)
        coordinator.start(); runCurrent(); assertEquals(1, api.starts.size)
        coordinator.refresh(); runCurrent(); assertFalse(coordinator.state.value.uncertain); assertEquals(2, api.reads)
    }

    @Test fun accountClearCannotPublishOldSourceStatusOrActivationOutcome() = runTest {
        val gate = CompletableDeferred<Unit>(); val api = object : DesktopApi() {
            override suspend fun desktopStatus(token: String) = withContext(NonCancellable) { reads++; gate.await(); status }
        }
        val coordinator = DesktopApplicationCoordinator(authorized(api), backgroundScope) { fail("Unexpected revoke") }
        coordinator.refresh(); runCurrent(); coordinator.clear(); gate.complete(Unit); runCurrent()
        assertEquals(DesktopApplicationUiState(), coordinator.state.value); assertTrue(api.starts.isEmpty())
    }

    @Test fun unsupportedDesktopFailedRequestsAndRevokedPhonesHaveDistinctStates() = runTest {
        var revoked: String? = null; val api = object : DesktopApi() {
            var failure: ApiFailure? = null
            override suspend fun desktopStatus(token: String): DesktopApplicationStatus {
                failure?.let { throw it }
                return super.desktopStatus(token)
            }
        }
        val coordinator = DesktopApplicationCoordinator(authorized(api), backgroundScope) { revoked = it }
        api.failure = ApiFailure(404, "Not found")
        coordinator.refresh(); runCurrent(); assertNull(coordinator.state.value.status); assertTrue(coordinator.state.value.error)
        api.failure = null
        api.status = DesktopApplicationStatus(1, false, null, null, false, null)
        coordinator.refresh(); runCurrent(); assertEquals(false, coordinator.state.value.status?.supported); assertFalse(coordinator.state.value.error)
        coordinator.start(); runCurrent(); assertTrue(api.starts.isEmpty()); assertNull(revoked)
        api.failure = ApiFailure(401, "Revoked synthetic phone", code = "device_revoked")
        coordinator.refresh(); runCurrent(); assertTrue(coordinator.state.value.error); assertEquals(api.failure?.message, revoked)
    }

    @Test fun staleHostAndMalformedReceiptsRequireReadBeforeAnotherAction() = runTest {
        val api = object : DesktopApi() {
            override suspend fun startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult { starts += request; return DesktopApplicationResult("wrong-operation", "accepted", true) }
        }
        val coordinator = DesktopApplicationCoordinator(authorized(api), backgroundScope) { fail("Unexpected revoke") }
        coordinator.refresh(); runCurrent(); coordinator.start(); runCurrent(); assertTrue(coordinator.state.value.uncertain)
        coordinator.start(); runCurrent(); assertEquals(1, api.starts.size)
        api.status = api.status.copy(hostInstance = "00000000-0000-4000-8000-000000000002")
        coordinator.refresh(); runCurrent(); coordinator.start(); runCurrent()
        assertEquals(api.status.hostInstance, api.starts.last().expectedHost); assertNotEquals(api.starts[0].operationId, api.starts[1].operationId)
    }
}
