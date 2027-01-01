package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

private fun repositorySession(name: String = "original") = Session(1, "$name-server", "$name-host", Capabilities(), "$name-device", "$name-access", "$name-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private open class RepositoryStore(var saved: SavedState) : PrivateStore {
    override suspend fun load() = saved
    override suspend fun save(value: SavedState) { saved = value }
}
private open class RepositoryApi(val session: Session) : MobileApi {
    var refreshes = 0
    var pairs = 0
    var logouts = 0
    override suspend fun pair(secret: String, operationId: String): Session { pairs++; return session }
    override suspend fun refresh(token: String, operationId: String): Session { refreshes++; return session }
    override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), emptyList(), revision = "empty", observedAt = 1000, activityCoverage = "complete"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "empty", observedAt = 1000))
    override suspend fun logout(token: String) { logouts++ }
}

@OptIn(ExperimentalCoroutinesApi::class)
class SessionRepositoryTest {
    @Test fun addressProofUsesTheBridgeWireFormat() {
        assertEquals("2e6448e96d71014a21fc1b32bff5a3aa3b755ec2ee4f29e624e225cedf4b11cd",
            serverAddressProof("https://new.example.invalid", repositorySession("laptop"),
                "75809129-d207-4165-89d0-350cb2c4afbf"))
    }

    @Test fun changingAnOfflineComputersAddressRetainsItsPairingDraftAndPendingOperation() = runTest {
        val office = "https://office.example.invalid"
        val old = "https://old.example.invalid"
        val new = "https://new.example.invalid"
        val savedSession = repositorySession("laptop")
        val refreshed = savedSession.copy(accessToken = "rotated-access")
        val operations = mutableListOf<String>()
        val replacement = object : RepositoryApi(refreshed) {
            override suspend fun addressProof(deviceId: String, challenge: String): String {
                assertEquals(savedSession.deviceId, deviceId)
                operations += "prove-address"
                return serverAddressProof(new, savedSession, challenge)
            }
            override suspend fun refresh(token: String, operationId: String): Session {
                assertEquals(savedSession.refreshToken, token)
                operations += "refresh-existing"
                return refreshed
            }
        }
        val pending = PendingCommand("operation", "send", MessageRequest("operation", "Pending input"), uncertain = true)
        val laptop = SavedState(serverUrl = old, session = savedSession, serverName = "Laptop", selectedId = "chat",
            drafts = mapOf("chat" to "Laptop draft"), pendingCommands = mapOf("chat" to pending))
        val officeSession = repositorySession("office")
        val store = object : RepositoryStore(SavedState(serverUrl = office, session = officeSession,
            selectedId = "office-chat", drafts = mapOf("office-chat" to "Office draft"), inactiveServers = listOf(laptop))) {
            override suspend fun save(value: SavedState) { saved = decodePrivateState(encodePrivateState(value)) }
        }
        val dispatcher = StandardTestDispatcher(testScheduler)
        val apis = mapOf(office to RepositoryApi(officeSession), old to RepositoryApi(savedSession), new to replacement)
        val controller = MobileController(apis::getValue, store, backgroundScope, dispatcher, now = { 1000 })
        runCurrent()
        controller.changeServerAddress(old, "$new/")
        runCurrent()
        assertEquals(listOf("prove-address", "refresh-existing"), operations)
        assertEquals(0, replacement.pairs)
        assertEquals(0, replacement.logouts)
        assertEquals(office, controller.state.value.serverUrl)
        assertEquals("Office draft", controller.state.value.draft)
        assertEquals(new, controller.state.value.serverAddress(old))
        assertEquals(laptop.copy(serverAddress = new, session = refreshed), store.saved.inactiveServers.single())
        assertEquals(laptop.pushUiBinding(), store.saved.inactiveServers.single().pushUiBinding())

        val reopened = MobileController(apis::getValue, store, backgroundScope, dispatcher, now = { 1000 })
        runCurrent()
        reopened.switchServer(old)
        runCurrent()
        assertEquals("Laptop draft", reopened.state.value.draft)
        assertEquals(pending, store.saved.pendingCommands["chat"])
        assertEquals(new, reopened.state.value.serverAddress(old))
        assertEquals(savedSession.deviceId, store.saved.session?.deviceId)
    }

    @Test fun changingAddressDoesNotSendSavedCredentialsToAnotherComputer() = runTest {
        val old = "https://old.example.invalid"
        val wrong = "https://wrong.example.invalid"
        val prior = repositorySession("laptop")
        val other = repositorySession("different")
        var proofs = 0
        val wrongApi = object : RepositoryApi(other) {
            override suspend fun addressProof(deviceId: String, challenge: String): String {
                assertEquals(prior.deviceId, deviceId)
                proofs++
                return serverAddressProof(old, prior, challenge)
            }
        }
        val stored = SavedState(serverUrl = old, session = prior, drafts = mapOf("chat" to "Saved draft"))
        val store = RepositoryStore(stored)
        val controller = MobileController(mapOf(old to RepositoryApi(prior), wrong to wrongApi)::getValue,
            store, backgroundScope, StandardTestDispatcher(testScheduler), now = { 1000 })
        runCurrent()
        controller.changeServerAddress(old, wrong)
        runCurrent()
        assertEquals(1, proofs)
        assertEquals(0, wrongApi.refreshes)
        assertEquals(0, wrongApi.pairs)
        assertEquals(0, wrongApi.logouts)
        assertEquals(FAILURE_ADDRESS_OWNER, controller.state.value.pairError)
        assertEquals(old, controller.state.value.serverAddress(old))
        assertEquals(stored, store.saved)
    }

    @Test fun changingAddressRequiresProofSupportBeforeRefreshingSavedPairing() = runTest {
        val old = "https://old.example.invalid"
        val new = "https://new.example.invalid"
        val session = repositorySession("laptop")
        val replacement = RepositoryApi(session)
        val stored = SavedState(serverUrl = old, session = session)
        val store = RepositoryStore(stored)
        val controller = MobileController(mapOf(old to RepositoryApi(session), new to replacement)::getValue,
            store, backgroundScope, StandardTestDispatcher(testScheduler), now = { 1000 })
        runCurrent()
        controller.changeServerAddress(old, new)
        runCurrent()

        assertEquals(FAILURE_ADDRESS_PROOF_UNSUPPORTED, controller.state.value.pairError)
        assertEquals(old, controller.state.value.serverAddress(old))
        assertEquals(stored, store.saved)
        assertEquals(0, replacement.refreshes)
        assertEquals(0, replacement.pairs)
        assertEquals(0, replacement.logouts)
    }

    @Test fun changingTheActiveAddressKeepsTheCurrentWorkspace() = runTest {
        val old = "https://old.example.invalid"
        val new = "https://new.example.invalid"
        val session = repositorySession("laptop")
        val replacement = object : RepositoryApi(session) {
            override suspend fun addressProof(deviceId: String, challenge: String): String {
                assertEquals(session.deviceId, deviceId)
                return serverAddressProof(new, session, challenge)
            }
        }
        val store = RepositoryStore(SavedState(serverUrl = old, session = session, selectedId = "chat",
            drafts = mapOf("chat" to "Current draft")))
        val controller = MobileController(mapOf(old to RepositoryApi(session), new to replacement)::getValue,
            store, backgroundScope, StandardTestDispatcher(testScheduler), now = { 1000 })
        runCurrent()
        controller.changeServerAddress(old, new)
        runCurrent()
        assertEquals(new, controller.state.value.serverAddress(old))
        assertEquals("chat", controller.state.value.selectedId)
        assertEquals("Current draft", controller.state.value.draft)
        assertEquals(listOf(old), controller.state.value.savedServers)
        assertEquals(session, store.saved.session)
        assertEquals(1, replacement.refreshes)
        assertEquals(0, replacement.pairs)
        assertEquals(0, replacement.logouts)
    }

    @Test fun projectPinsSurviveRestoreAndStayWithTheirSavedComputer() = runTest {
        val work = "https://work.example.invalid"
        val home = "https://home.example.invalid"
        val workSession = repositorySession("work").copy(capabilities = Capabilities(projects = true))
        val homeSession = repositorySession("home").copy(capabilities = Capabilities(projects = true))
        val apis = mapOf(work to RepositoryApi(workSession), home to RepositoryApi(homeSession))
        val legacy = SavedState(serverUrl = work, session = workSession, selectedId = "work-chat",
            drafts = mapOf("work-chat" to "Keep this draft"),
            inactiveServers = listOf(SavedState(serverUrl = home, session = homeSession)))
        val legacyJson = encodePrivateState(legacy)
        assertFalse(legacyJson.contains("pinnedProjects"))
        val store = object : RepositoryStore(decodePrivateState(legacyJson)) {
            override suspend fun save(value: SavedState) {
                saved = decodePrivateState(encodePrivateState(privateStateForWrite(value, 1000)))
            }
        }
        val dispatcher = StandardTestDispatcher(testScheduler)
        val controller = MobileController(apis::getValue, store, backgroundScope, dispatcher, now = { 1000 })
        runCurrent()
        val workGeneration = controller.state.value.serverSelectionGeneration
        val workProject = Project("shared-id", "Work project")
        val anotherWorkProject = Project("another-id", "Another work project")
        controller.setProjectPinned(workProject, true, workGeneration)
        controller.setProjectPinned(anotherWorkProject, true, workGeneration)
        assertEquals(listOf(anotherWorkProject, workProject), controller.state.value.pinnedProjects)
        controller.switchServer(home)
        runCurrent()
        assertEquals(home, controller.state.value.serverUrl)
        controller.setProjectPinned(workProject, true, workGeneration)
        assertTrue(controller.state.value.pinnedProjects.isEmpty())
        val homeProject = Project("shared-id", "Home project")
        controller.setProjectPinned(homeProject, true, controller.state.value.serverSelectionGeneration)
        advanceTimeBy(121)
        runCurrent()
        assertEquals(listOf(homeProject), store.saved.pinnedProjects)
        assertEquals(homeSession, store.saved.session)

        val restored = MobileController(apis::getValue, store, backgroundScope, dispatcher, now = { 1000 })
        runCurrent()
        assertEquals(listOf(homeProject), restored.state.value.pinnedProjects)
        restored.logout()
        runCurrent()
        restored.switchServer(work)
        runCurrent()
        assertEquals(listOf(anotherWorkProject, workProject), restored.state.value.pinnedProjects)
        assertEquals(workSession, store.saved.session)
        assertEquals("Keep this draft", restored.state.value.draft)
        assertEquals(listOf(work), restored.state.value.savedServers)
        restored.setProjectPinned(anotherWorkProject, false, restored.state.value.serverSelectionGeneration)
        advanceTimeBy(121)
        runCurrent()
        assertEquals(listOf(workProject), store.saved.pinnedProjects)
    }

    @Test fun threeConnectionsKeepTheirOwnDraftsAndReceiptsAcrossSwitchRestartAndLogout() = runTest {
        val a = "https://a.example.invalid"
        val b = "https://b.example.invalid"
        val c = "https://c.example.invalid"
        val apis = mapOf(a to RepositoryApi(repositorySession("a")), b to RepositoryApi(repositorySession("b")),
            c to RepositoryApi(repositorySession("c")))
        val draft = PendingCommand("receipt-a", "send", MessageRequest("receipt-a", "Pending A"), uncertain = true)
        val legacy = SavedState(serverUrl = a, session = apis.getValue(a).session, selectedId = "same", theme = "light",
            drafts = mapOf("same" to "Draft A"), pendingCommands = mapOf("same" to draft))
        val store = object : RepositoryStore(decodePrivateState(encodePrivateState(legacy))) {
            override suspend fun save(value: SavedState) {
                saved = decodePrivateState(encodePrivateState(privateStateForWrite(value, 1000)))
            }
        }
        val dispatcher = StandardTestDispatcher(testScheduler)
        val first = MobileController(apis::getValue, store, backgroundScope, dispatcher, now = { 1000 })
        runCurrent()
        assertEquals(listOf(a), first.state.value.savedServers)
        first.pair(b, "synthetic-b"); runCurrent()
        assertEquals(b, first.state.value.serverUrl)
        first.select("same"); first.draft("Draft B")
        first.pair(c, "synthetic-c"); runCurrent()
        assertEquals(listOf(a, b, c), first.state.value.savedServers)
        assertTrue(first.state.value.draft.isEmpty())
        first.switchServer(a); runCurrent()
        assertEquals("Draft A", first.state.value.draft)
        assertEquals(draft, store.saved.pendingCommands["same"])
        first.switchServer(b); runCurrent()
        assertEquals("Draft B", first.state.value.draft)
        assertTrue(store.saved.pendingCommands.isEmpty())
        assertEquals(1, apis.getValue(b).pairs)
        val reopened = MobileController(apis::getValue, store, backgroundScope, dispatcher, now = { 1000 })
        runCurrent()
        assertEquals(b, reopened.state.value.serverUrl)
        assertEquals("Draft B", reopened.state.value.draft)
        assertEquals("light", reopened.state.value.theme)
        reopened.logout(); runCurrent()
        assertNull(reopened.state.value.session)
        assertEquals(listOf(a, c), reopened.state.value.savedServers)
        reopened.switchServer(a); runCurrent()
        assertEquals("Draft A", reopened.state.value.draft)
        assertEquals(0, apis.getValue(a).pairs)
    }

    @Test fun savedServerSwitchRejectsLateRepliesEvenAfterReselectingTheOriginalServer() = runTest {
        val a = "https://a.example.invalid"
        val b = "https://b.example.invalid"
        val owned = repositorySession("a")
        val alternate = repositorySession("b")
        val entered = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        val api = object : RepositoryApi(owned) {
            override suspend fun identity(token: String): Identity {
                entered.complete(Unit)
                withContext(NonCancellable) { release.await() }
                throw ApiFailure(401, "Retired revocation", code = "device_revoked")
            }
        }
        val store = RepositoryStore(SavedState(serverUrl = a, session = owned,
            inactiveServers = listOf(SavedState(serverUrl = b, session = alternate))))
        val persistence = PrivateStateRepository(store) { 1000 }; persistence.restore()
        val sessions = SessionRepository({ if (it == a) api else RepositoryApi(alternate) }, persistence) { 1000 }
        sessions.restore()
        val late = async { sessions.authorized { identity(it) } }
        entered.await()
        try {
            sessions.switchServer(b, {}, {})
            assertEquals(alternate.accessToken, sessions.authorized { it })
            sessions.switchServer(a, {}, {})
        } finally { release.complete(Unit) }
        try { late.await(); fail("A retired response retained authority") } catch (_: CancellationException) { }
        assertEquals(owned.accessToken, sessions.authorized { it })
        assertEquals(a, store.saved.serverUrl)
    }

    @Test fun concurrentRejectionsShareOneRefreshAndUseTheCapturedClientAndCommittedToken() = runTest {
        val fresh = repositorySession().copy(accessToken = "refreshed-access")
        val release = CompletableDeferred<Unit>(); val used = mutableListOf<String>(); val published = mutableListOf<Session>()
        val store = RepositoryStore(SavedState(serverUrl = "https://original.example.invalid", session = repositorySession()))
        val persistence = PrivateStateRepository(store) { 1000 }; persistence.restore()
        val api = object : RepositoryApi(fresh) {
            override suspend fun refresh(token: String, operationId: String): Session {
                refreshes++; assertEquals(store.saved.pendingRefreshId, operationId); release.await(); return session
            }
            override suspend fun identity(token: String): Identity {
                used += token
                if (token != session.accessToken) throw ApiFailure(401, "Synthetic rejected access")
                assertEquals(session.accessToken, store.saved.session!!.accessToken)
                return super.identity(token)
            }
        }
        val repository = SessionRepository({ api }, persistence) { 1000 }.apply { changed = { published += it }; restore() }
        val one = async { repository.authorized { identity(it) } }
        val two = async { repository.authorized({ assertEquals(fresh.deviceId, it.session?.deviceId) }) { identity(it) } }
        val three = async { repository.authorized({ assertEquals(fresh.deviceId, it.session?.deviceId) }) { identity(it) } }
        runCurrent(); assertEquals(1, api.refreshes); release.complete(Unit); runCurrent()
        assertEquals(fresh.serverId, one.await().serverId); assertEquals(fresh.serverId, two.await().serverId); assertEquals(fresh.serverId, three.await().serverId)
        assertEquals(1, api.refreshes); assertEquals(listOf(fresh), published); assertNull(store.saved.pendingRefreshId)
        assertEquals(3, used.count { it == fresh.accessToken })
    }

    @Test fun failedRefreshCommitRetainsTheKnownResultAndDoesNotPublishOrRepeatNetworkWork() = runTest {
        val original = repositorySession().copy(accessExpiresAt = 1); val fresh = original.copy(accessToken = "refreshed-access", accessExpiresAt = Long.MAX_VALUE)
        var refusing = true
        val store = object : RepositoryStore(SavedState(serverUrl = "https://original.example.invalid", session = original, selectedId = "chat", drafts = mapOf("chat" to "Original draft"))) {
            override suspend fun save(value: SavedState) {
                if (refusing && value.session?.accessToken == fresh.accessToken) throw java.io.IOException("Synthetic refresh commit refusal")
                super.save(value)
            }
        }
        val persistence = PrivateStateRepository(store) { 1000 }; persistence.restore()
        val api = RepositoryApi(fresh); val published = mutableListOf<Session>()
        val repository = SessionRepository({ api }, persistence) { 1000 }.apply { changed = { published += it }; restore() }
        try { repository.authorized { identity(it) }; fail("The failed credential commit must fail authorization") } catch (_: java.io.IOException) { }
        assertEquals(original, persistence.value.session); assertEquals(original, store.saved.session); assertTrue(published.isEmpty()); assertNotNull(store.saved.pendingRefreshId)
        persistence.value = persistence.value.copy(drafts = mapOf("chat" to "Independent edited draft"))
        refusing = false
        assertEquals(fresh.serverId, repository.authorized { identity(it) }.serverId)
        assertEquals(1, api.refreshes); assertEquals(fresh, persistence.value.session); assertEquals(fresh, store.saved.session)
        assertEquals("Independent edited draft", store.saved.drafts["chat"]); assertEquals(listOf(fresh), published)
    }

    @Test fun aNewPairingHasItsOwnRefreshGateAndOldNonCancellableRefreshCannotPublish() = runTest {
        val original = repositorySession().copy(accessExpiresAt = 1); val fresh = repositorySession("new")
        val release = CompletableDeferred<Unit>(); val entered = CompletableDeferred<Unit>()
        val old = object : RepositoryApi(original) {
            override suspend fun refresh(token: String, operationId: String): Session {
                refreshes++; entered.complete(Unit); withContext(NonCancellable) { release.await() }; return session.copy(accessToken = "late-access")
            }
        }
        val next = RepositoryApi(fresh); val published = mutableListOf<Session>()
        val persistence = PrivateStateRepository(RepositoryStore(SavedState(serverUrl = "https://original.example.invalid", session = original))) { 1000 }; persistence.restore()
        val repository = SessionRepository({ if (it.contains("new")) next else old }, persistence) { 1000 }.apply { changed = { published += it }; restore() }
        val pending = async { repository.authorized { identity(it) } }; runCurrent(); assertTrue(entered.isCompleted)
        try {
            repository.pair("https://new.example.invalid", "synthetic-enrollment", backgroundScope, { _, _ -> }) { published += it }; runCurrent()
            assertEquals(listOf(fresh), published)
            assertEquals(fresh.serverId, repository.authorized { identity(it) }.serverId)
            assertFalse(pending.isCompleted)
            release.complete(Unit); runCurrent()
            try { pending.await(); fail("Old refresh must not cross the pairing boundary") } catch (_: CancellationException) { }
            assertEquals(fresh, persistence.value.session); assertEquals(listOf(fresh), published)
        } finally { release.complete(Unit); runCurrent() }
    }

    @Test fun duplicatePairRequestsCoalesceAndAStoredCandidateRetriesWithoutRepeatingEnrollment() = runTest {
        val original = repositorySession(); val fresh = repositorySession("new"); val release = CompletableDeferred<Unit>(); var refusing = true
        val store = object : RepositoryStore(SavedState(serverUrl = "https://original.example.invalid", session = original, theme = "light")) {
            override suspend fun save(value: SavedState) { if (refusing && value.session == fresh) throw java.io.IOException("Synthetic pairing commit refusal"); super.save(value) }
        }
        val persistence = PrivateStateRepository(store) { 1000 }; persistence.restore()
        val old = RepositoryApi(original); val next = object : RepositoryApi(fresh) {
            override suspend fun pair(secret: String, operationId: String): Session { pairs++; release.await(); return session }
        }
        val established = mutableListOf<Session>(); val errors = mutableListOf<String>()
        val repository = SessionRepository({ if (it.contains("new")) next else old }, persistence) { 1000 }.apply { restore() }
        val pair = { repository.pair("https://new.example.invalid", "synthetic-enrollment", backgroundScope,
            { _, error -> error?.let { errors += it } }) { established += it } }
        pair(); pair(); runCurrent()
        assertEquals(1, next.pairs); release.complete(Unit); runCurrent()
        assertEquals(original, persistence.value.session); assertTrue(established.isEmpty()); assertEquals(1, errors.size)
        refusing = false; pair(); runCurrent()
        assertEquals(1, next.pairs); assertEquals(listOf(fresh), established); assertEquals(fresh, store.saved.session); assertEquals("light", persistence.value.theme)
    }

    @Test fun invalidatedPairingCannotPublishAfterItsNonCancellableServerReply() = runTest {
        val release = CompletableDeferred<Unit>(); val fresh = repositorySession("new")
        val api = object : RepositoryApi(fresh) { override suspend fun pair(secret: String, operationId: String): Session { withContext(NonCancellable) { release.await() }; return session } }
        val store = RepositoryStore(SavedState()); val persistence = PrivateStateRepository(store) { 1000 }; persistence.restore()
        val established = mutableListOf<Session>()
        val repository = SessionRepository({ api }, persistence) { 1000 }
        repository.pair("https://new.example.invalid", "synthetic-enrollment", backgroundScope, { _, _ -> }) { established += it }
        runCurrent(); repository.invalidate(); release.complete(Unit); runCurrent()
        assertTrue(established.isEmpty()); assertNull(store.saved.session); assertNull(persistence.value.session)
    }

    @Test fun receiptExpiryDuringRefreshSavePublishesTheTokenAndSkipsThePost() = runTest {
        val original = repositorySession().copy(accessExpiresAt = 1)
        val fresh = original.copy(accessToken = "next-access", accessExpiresAt = Long.MAX_VALUE)
        val replaced = CompletableDeferred<Unit>()
        val finishSave = CompletableDeferred<Unit>()
        var intentCurrent = true
        val store = object : RepositoryStore(SavedState(serverUrl = "https://original.example.invalid", session = original,
            drafts = mapOf("chat" to "Keep my draft"))) {
            override suspend fun save(value: SavedState) {
                super.save(value)
                if (value.session == fresh) {
                    replaced.complete(Unit)
                    finishSave.await()
                }
            }
        }
        val api = object : RepositoryApi(fresh) {
            override suspend fun refresh(token: String, operationId: String): Session {
                assertEquals(original.refreshToken, token)
                assertEquals(store.saved.pendingRefreshId, operationId)
                return super.refresh(token, operationId)
            }
        }
        val owner = MobileSessionOwner({ api }, store, { 1000 }, StandardTestDispatcher(testScheduler))
        owner.restore()
        val published = mutableListOf<Session>()
        owner.sessions.changed = { published += it }
        val stale = async {
            try {
                owner.sessions.authorized({ if (!intentCurrent) throw PushAuthorityChanged() }) { fail("The stale worker sent a request") }
                fail("A stale worker retained authorization")
            } catch (_: PushAuthorityChanged) { }
        }
        replaced.await()
        assertEquals(fresh, store.saved.session)
        assertEquals(original, owner.persistence.credentials.session)
        intentCurrent = false
        finishSave.complete(Unit)
        stale.await()
        assertEquals(fresh, owner.persistence.credentials.session)
        assertEquals(listOf(fresh), published)
        owner.restore()
        assertEquals(fresh.accessToken, owner.sessions.authorized { it })
        assertEquals(1, api.refreshes)
        assertEquals(fresh, store.saved.session)
        assertNull(store.saved.pendingRefreshId)
        assertEquals("Keep my draft", store.saved.drafts["chat"])
    }

    @Test fun aLatePrivateRestoreCannotReplaceANewerState() = runTest {
        val release = CompletableDeferred<Unit>()
        val store = object : RepositoryStore(SavedState(session = repositorySession())) { override suspend fun load(): SavedState { withContext(NonCancellable) { release.await() }; return saved } }
        val persistence = PrivateStateRepository(store) { 1000 }
        val load = backgroundScope.launch { persistence.restore() }; runCurrent()
        val fresh = SavedState(theme = "light", drafts = mapOf("new-chat" to "Independent draft"))
        persistence.value = fresh; release.complete(Unit); runCurrent()
        assertTrue(load.isCancelled); assertEquals(fresh, persistence.value)
    }
}
