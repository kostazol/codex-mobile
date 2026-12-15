package dev.codex.mobile

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

@OptIn(ExperimentalCoroutinesApi::class)
class NewChatDraftCoordinatorTest {
    @get:Rule val folder = TemporaryFolder()

    @Test fun openingAndAbandoningRemainLocalAndIndependentOfThreadDrafts() = runTest {
        val fixture = Fixture()
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home))
        val first = drafts.state.value.activeId
        runCurrent()
        drafts.close()
        runCurrent()
        assertTrue(fixture.disk.saved.newChatDrafts.isEmpty())

        drafts.start(fixture.destination(fixture.home))
        val second = requireNotNull(drafts.state.value.activeId)
        assertNotEquals(first, second)
        drafts.updateText("Keep this local draft")
        drafts.close()
        runCurrent()

        val restored = fixture.start(backgroundScope)
        restored.resume(second)
        runCurrent()
        assertEquals("Keep this local draft", restored.state.value.active?.text)
        assertEquals(mapOf("existing" to "Existing draft"), fixture.disk.saved.drafts)
        assertTrue(fixture.homePeer.creations.isEmpty() && fixture.homePeer.messages.isEmpty())
        assertTrue(fixture.officePeer.creations.isEmpty())
    }

    @Test fun lostCreationAndMessageRepliesReconcileAcrossRestartWithoutReplayingTheMessage() = runTest {
        val fixture = Fixture()
        val peer = fixture.officePeer
        peer.loseCreation = true
        peer.loseMessage = true
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.office))
        drafts.updateText("First message")
        val id = requireNotNull(drafts.state.value.activeId)
        peer.inspectCreation = { assertEquals(it, fixture.disk.saved.newChatDrafts.getValue(id).creation) }
        peer.inspectMessage = {
            val durable = fixture.disk.saved.newChatDrafts.getValue(id)
            assertNull(durable.creation)
            assertEquals("created", durable.thread?.id)
            assertEquals(it, durable.message)
        }
        runCurrent()
        drafts.submit()
        drafts.submit()
        runCurrent()
        assertEquals(1, peer.creations.size)
        assertTrue(peer.messages.isEmpty())
        assertTrue(fixture.homePeer.creations.isEmpty())

        val continued = fixture.start(backgroundScope)
        continued.resume(id); runCurrent()
        continued.submit(); runCurrent()
        assertEquals(listOf(peer.creations.first(), peer.creations.first()), peer.creations)
        assertEquals(1, peer.messages.size)
        assertEquals(peer.messages.single(), fixture.disk.saved.newChatDrafts.getValue(id).message)

        val recovery = fixture.start(backgroundScope)
        recovery.resume(id); runCurrent()
        recovery.submit(); runCurrent()
        assertEquals(listOf(peer.messages.single()), peer.receiptQueries)
        assertEquals(1, peer.messages.size)
        assertTrue(fixture.opened.isEmpty())
        peer.receiptVisible = true
        recovery.submit(); runCurrent()
        assertEquals(listOf(fixture.office to "created"), fixture.opened)
        assertTrue(fixture.disk.saved.newChatDrafts.isEmpty())
        assertEquals(PROJECTLESS_FILTER, fixture.disk.saved.lastMobileDestination(fixture.office)?.projectFilter)
        assertEquals(1, peer.messages.size)
    }

    @Test fun queueOnlyAfterCreationAndSafeRejectionKeepTheCreatedThread() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        peer.queueOnly = true
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home))
        drafts.updateText("Keep this draft")
        runCurrent()
        drafts.submit(); runCurrent()
        assertEquals("created", drafts.state.value.active?.thread?.id)
        assertTrue(peer.messages.isEmpty())
        assertTrue(drafts.state.value.active?.destinationLocked == true)

        peer.queueOnly = false
        peer.refuseMessage = true
        drafts.submit(); runCurrent()
        assertNull(drafts.state.value.active?.message)
        assertEquals("created", drafts.state.value.active?.thread?.id)
        assertTrue(drafts.state.value.active?.destinationLocked == true)
        assertFalse(drafts.state.value.busy)
        drafts.selectPc(fixture.office)
        assertEquals(fixture.home, drafts.state.value.active?.destination?.origin)

        peer.refuseMessage = false
        drafts.submit(); runCurrent()
        assertEquals(1, peer.creations.size)
        assertEquals(2, peer.messages.size)
        assertNotEquals(peer.messages[0].operationId, peer.messages[1].operationId)
        assertEquals(listOf(fixture.home to "created"), fixture.opened)
    }

    @Test fun fileOnlyDraftSurvivesPcChangeAndUploadsOnlyOnSendToTheChosenPc() = runTest {
        val fixture = Fixture()
        val files = NewChatFiles(folder.newFolder(), StandardTestDispatcher(testScheduler))
        val drafts = fixture.start(backgroundScope, files)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        val bytes = "local document".toByteArray()
        drafts.stage(listOf(AttachmentSource("note.txt", "text/plain", bytes.size.toLong()) { bytes.inputStream() }))
        runCurrent()
        val id = requireNotNull(drafts.state.value.activeId)
        assertEquals("note.txt", fixture.disk.saved.newChatDrafts[id]?.files?.single()?.name)
        drafts.selectPc(fixture.office); runCurrent()
        drafts.selectProject(Project(PROJECTLESS_FILTER, "")); runCurrent()
        drafts.close(); runCurrent()
        assertTrue(fixture.homePeer.uploads.isEmpty() && fixture.officePeer.uploads.isEmpty())

        val afterRestart = fixture.start(backgroundScope, files)
        afterRestart.resume(id); runCurrent()
        afterRestart.submit(); runCurrent()
        assertTrue(fixture.homePeer.creations.isEmpty() && fixture.homePeer.uploads.isEmpty())
        assertEquals(listOf("local document"), fixture.officePeer.uploads)
        assertEquals("", fixture.officePeer.messages.single().text)
        assertEquals(listOf("office-upload"), fixture.officePeer.messages.single().attachmentIds)
        assertEquals(listOf(fixture.office to "created"), fixture.opened)
    }

    private class Fixture {
        val home = "https://home.example.invalid"
        val office = "https://office.example.invalid"
        val homePeer = Peer("home")
        val officePeer = Peer("office")
        val disk = Disk(SavedState(serverUrl = home, session = homePeer.session, drafts = mapOf("existing" to "Existing draft"),
            inactiveServers = listOf(SavedState(serverUrl = office, session = officePeer.session))))
        val opened = mutableListOf<Pair<String, String>>()

        fun destination(origin: String) = requireNotNull(disk.saved.newChatDestination(origin))
            .withProject(PROJECTLESS_FILTER, null)

        fun start(scope: CoroutineScope, files: NewChatFiles? = null): NewChatDraftCoordinator {
            val local = PrivateStateRepository(disk, { 1000 }).also { it.value = disk.saved }
            val sessions = SessionRepository(mapOf(home to homePeer, office to officePeer)::getValue, local, { 1000 }).also { it.restore() }
            return NewChatDraftCoordinator(sessions, local, scope, { 1000 }, files, {},
                { origin, chat -> opened.add(origin to chat.id) }).also { it.restore() }
        }
    }

    private class Disk(var saved: SavedState) : PrivateStore {
        override suspend fun load() = saved
        override suspend fun save(value: SavedState) { saved = decodePrivateState(encodePrivateState(value)) }
    }

    private class Peer(private val name: String) : MobileApi {
        val session = Session(1, "$name-server", "$name-account", Capabilities(projects = true, createThreads = true),
            "$name-device", "$name-access", "$name-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val creations = mutableListOf<CreateThreadRequest>()
        val messages = mutableListOf<MessageRequest>()
        val receiptQueries = mutableListOf<MessageRequest>()
        val uploads = mutableListOf<String>()
        var queueOnly = false
        var loseCreation = false
        var loseMessage = false
        var receiptVisible = false
        var refuseMessage = false
        var inspectCreation: (CreateThreadRequest) -> Unit = {}
        var inspectMessage: (MessageRequest) -> Unit = {}

        override suspend fun pair(secret: String, operationId: String): Session = error("Unexpected pairing.")
        override suspend fun refresh(token: String, operationId: String): Session = error("Unexpected refresh.")
        override suspend fun logout(token: String): Unit = error("Unexpected logout.")
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply<ChatPage>()
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply<HistoryPage>()
        override suspend fun newComposer(token: String) = ComposerOptions(fileUpload = FileUploadPolicy("chunks-v1", 1024))
        override suspend fun composer(token: String, id: String) = newComposer(token).copy(queueOnly = queueOnly, canSend = true)

        override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
            assertEquals(session.accessToken, token)
            inspectCreation(request)
            creations += request
            if (loseCreation && creations.size == 1) throw ApiFailure(0, "Creation acknowledgement lost.")
            return CreateThreadResult(request.operationId, "accepted", "create",
                Chat("created", "New chat", 1000, "idle", projectId = request.projectId))
        }

        override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
            assertEquals(session.accessToken, token)
            assertEquals("created", id)
            inspectMessage(body)
            messages += body
            if (refuseMessage) throw ApiFailure(409, "Settings changed.", code = "composer_settings_conflict")
            if (loseMessage) throw ApiFailure(0, "Message acknowledgement lost.")
            return CommandResult(body.operationId, "accepted", "send")
        }

        override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? {
            assertEquals("created", id)
            receiptQueries += body
            return if (receiptVisible) CommandResult(body.operationId, "accepted", "send") else null
        }

        override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
            assertEquals(session.accessToken, token)
            uploads += source.open().bufferedReader().use { it.readText() }
            return Attachment("$name-upload", source.name, source.mimeType, requireNotNull(source.size), Long.MAX_VALUE)
        }
    }
}
