package dev.codex.mobile

import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

private fun session() = Session(1, "test-server", "account-a", Capabilities(), "test-device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private fun sampleHistory(id: String = "chat-01", revision: String = "current", start: Int = 26) = HistoryPage(1, id,
    (start until start + 10).map { Turn("$id-$it", "completed", it.toLong(), listOf(Message("m-$it", "assistant", "Result $it"))) }, if (start > 1) "older-$start" else null, revision, 1000)
private class MemoryStore(var value: SavedState) : PrivateStore {
    var writes = 0
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { writes++; this.value = value }
}
private open class FakeApi : MobileApi {
    var reads = 0; var olderReads = 0; var refreshes = 0; var fail = false
    var serverToken = "access"; var rejectOld = false
    val page = ChatPage(1, listOf(Chat("chat-01", "Active example", 1, "running")), listOf(Chat("chat-02", "Another example", 1, "idle")), null, "list-v1", 1000, "complete")
    override suspend fun pair(secret: String, operationId: String) = session()
    override suspend fun refresh(token: String, operationId: String): Session { delay(20); refreshes++; serverToken = "access-$refreshes"; return session().copy(accessToken = serverToken, refreshToken = "refresh-$refreshes") }
    private fun check(token: String) { if (rejectOld && token != serverToken) throw ApiFailure(401, "Expired") }
    override suspend fun identity(token: String): Identity { check(token); return Identity(1, "test-server", "account-a", Capabilities()) }
    override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> { check(token); return Reply(page) }
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
        reads++; check(token); if (fail) throw ApiFailure(503, "Temporary network failure", true)
        if (cursor != null) { olderReads++; delay(30); return Reply(sampleHistory(id, start = 16)) }
        return Reply(sampleHistory(id))
    }
    override suspend fun logout(token: String) {}
}
private val composerCapabilities = Capabilities(commands = true, attachments = true, composer = true, plugins = true, messageQueue = true)
@kotlinx.serialization.Serializable
private data class CSharpChatWireCase(val capabilities: Capabilities, val composer: ComposerOptions)
private open class ComposerApi : FakeApi() {
    var composerReads = 0
    val sent = mutableListOf<MessageRequest>()
    override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities)
    override suspend fun composer(token: String, id: String): ComposerOptions {
        composerReads++
        return ComposerOptions(models = listOf(ComposerModel("model-a", "Model A", efforts = listOf("medium", "high"), defaultEffort = "medium"),
            ComposerModel("model-b", "Model B", efforts = listOf("low"), defaultEffort = "low")),
            modes = listOf(ComposerMode("default", "Code"), ComposerMode("plan", "Plan")),
            plugins = listOf(ComposerPlugin("plugin-a", "Example plugin")), selectedModel = "model-a", selectedEffort = "medium", canSend = true, canStop = true, fileUpload = FileUploadPolicy("chunks-v1", 512 * 1024))
    }
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sent += body; return CommandResult(body.operationId, "accepted", "send") }
    override suspend fun queue(token: String, id: String, revision: String?) = Reply(QueuePage(1, id, emptyList(), "empty", 1000))
    override suspend fun stop(token: String, id: String, operationId: String) = CommandResult(operationId, "accepted", "stop")
}
private class RecoveryApi : ComposerApi() {
    val capabilities = composerCapabilities.copy(activity = true, questions = true)
    var unavailable = false
    var queueUnavailable = false
    var questionsFailure: ApiFailure? = null
    var pendingQuestions = emptyList<Question>()
    var barrier: CompletableDeferred<Unit>? = null
    val observations = mutableMapOf<String, Int>()
    var stops = 0
    private suspend fun read(area: String) {
        observations[area] = (observations[area] ?: 0) + 1
        barrier?.await()
        if (unavailable || area == "queue" && queueUnavailable) throw ApiFailure(503, "Temporary network failure", true)
    }
    override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", capabilities)
    override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> { read("catalog"); return super.chats(token, cursor, revision) }
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> { read("history"); return super.history(token, id, cursor, revision) }
    override suspend fun composer(token: String, id: String): ComposerOptions { read("composer"); return super.composer(token, id) }
    override suspend fun queue(token: String, id: String, revision: String?): Reply<QueuePage> { read("queue"); return super.queue(token, id, revision) }
    override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> { read("activity"); return Reply(ActivityPage(1, id, phase = "idle", items = emptyList(), revision = "a", observedAt = 1000)) }
    override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
        read("questions")
        questionsFailure?.let { throw it }
        return Reply(QuestionPage(1, id, pendingQuestions, revision = "q-${pendingQuestions.size}",
            observedAt = 1000, canAnswer = pendingQuestions.isNotEmpty()))
    }
    override suspend fun stop(token: String, id: String, operationId: String): CommandResult { stops++; return super.stop(token, id, operationId) }
}
private class SpeedApi : ComposerApi() {
    var speed = ComposerSpeed(true, "default")
    var readFailure: ApiFailure? = null
    var ownerEffort = "medium"
    var waitForWrite: CompletableDeferred<Unit>? = null
    var failure: ApiFailure? = null
    val changes = mutableListOf<Pair<String, ComposerSpeedChange>>()
    override suspend fun composer(token: String, id: String) = super.composer(token, id).let { options ->
        readFailure?.let { throw it }
        options.copy(models = options.models.map { it.copy(serviceTiers = listOf(ComposerServiceTier("priority", "Fast"))) }, speed = speed, selectedEffort = ownerEffort)
    }
    override suspend fun changeSpeed(token: String, id: String, body: ComposerSpeedChange): CommandResult {
        changes += id to body
        waitForWrite?.await()
        failure?.let { throw it }
        speed = ComposerSpeed(true, body.tier ?: "default")
        return CommandResult(body.operationId, "accepted", "settings")
    }
}
private class PermissionApi : ComposerApi() {
    var permissions: ComposerPermissions? = ComposerPermissions(true, "default", PERMISSION_PRESETS.toList(), true)
    var failure: Exception? = null
    override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(permissions = permissions)
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
        sent += body
        failure?.let { throw it }
        return CommandResult(body.operationId, "accepted", "send")
    }
}
private open class ProjectActivityApi : ComposerApi() {
    val projectRequests = mutableListOf<Triple<String?, Boolean, String?>>()
    var activityFail = false
    var activityPhase = "running"
    var activityReads = 0
    override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(projects = true, activity = true))
    override suspend fun projects(token: String, cursor: String?, revision: String?, query: String?) = Reply(ProjectPage(1,
        if (cursor == null) listOf(Project("alpha", "Alpha"), Project("beta", "Beta")) else listOf(Project("gamma", "Gamma")),
        if (cursor == null) "projects-next" else null, "projects-v1", 1000))
    override suspend fun projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String?, revision: String?): Reply<ChatPage> {
        projectRequests += Triple(projectId, projectless, cursor)
        if (cursor != null) delay(30)
        val chats = when {
            projectless -> listOf(Chat("free-chat", "No project", 1, "idle"))
            projectId == "alpha" -> (if (cursor == null) 1..10 else 11..11).map { Chat("alpha-$it", "Alpha $it", it.toLong(), "idle", project = "Alpha", projectId = "alpha") }
            else -> listOf(Chat("beta-1", "Beta 1", 1, "idle", project = "Beta", projectId = "beta"))
        }
        return Reply(ChatPage(1, emptyList(), chats, if (projectId == "alpha" && cursor == null) "alpha-next" else null, "$projectId-$cursor", 1000, "complete"))
    }
    override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
        activityReads++
        if (activityFail) throw ApiFailure(503, "Activity unavailable", true)
        return Reply(ActivityPage(1, id, "$id-35", activityPhase,
            listOf(ActivityItem("source-tool", "tool", "Read a file", "Inspect src/a.kt", if (activityPhase == "running") "running" else "completed")), revision = activityPhase, observedAt = 1000))
    }
}
private open class QuestionsApi : ComposerApi() {
    var questionReads = 0
    var questionsFail = false
    var removed = false
    val answers = mutableListOf<AnswerRequest>()
    override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(questions = true))
    override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
        questionReads++
        if (questionsFail) throw ApiFailure(503, "Questions temporarily unavailable", true)
        return Reply(QuestionPage(1, id, if (removed) emptyList() else listOf(Question("[\"$id\",\"choice\"]", "turn-one", "Choose a direction", listOf("First", "Second"))), revision = "q-$questionReads", observedAt = 1000, canAnswer = true))
    }
    override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult { answers += body; removed = true; return CommandResult(body.operationId, "accepted", "answer") }
}
private open class DetailApi : ProjectActivityApi() {
    val detailReads = mutableListOf<Pair<ActivityDetailTarget, String?>>()
    var detailFail = false
    override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(activity = true, activityDetails = true))
    override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
        val page = super.activity(token, id, revision).body!!
        return Reply(page.copy(items = page.items + ActivityItem("second-tool", "tool", "Second command", "pwd", "completed")))
    }
    override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
        detailReads += ActivityDetailTarget(id, turnId, itemId) to revision
        if (detailFail) throw ApiFailure(503, "Command detail temporarily unavailable", true)
        return if (revision == "detail-v1") Reply(notModified = true) else Reply(ActivityDetail(1, id, turnId, itemId, "tool", "Terminal", "completed", command = "printf synthetic", output = "Synthetic command output $itemId", exitCode = 0, available = true, revision = "detail-v1", observedAt = 1000))
    }
}
private open class SubagentsApi : ComposerApi() {
    val agentReads = mutableListOf<Pair<String, String?>>()
    var agentsFail = false
    var missingChild = false
    var childReads = 0
    override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(subagents = true, questions = true))
    override suspend fun questions(token: String, id: String, revision: String?) = Reply(QuestionPage(1, id, questions = emptyList(), revision = "none", observedAt = 1000))
    override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> {
        agentReads += id to cursor
        if (agentsFail) throw ApiFailure(503, "Agents temporarily unavailable", true)
        if (revision == "agents-$cursor") return Reply(notModified = true)
        val range = if (cursor == null) 1..20 else 21..21
        return Reply(SubagentPage(1, id, agents = range.map { SubagentSummary("$id-child-$it", id, "Agent $it", nickname = "Worker $it", phase = "running", updatedAt = 1000) },
            nextCursor = if (cursor == null) "next-agents" else null, revision = "agents-$cursor", observedAt = 1000))
    }
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
        if (id.contains("child")) childReads++
        if (missingChild && id.contains("child")) throw ApiFailure(404, "Agent conversation unavailable")
        return super.history(token, id, cursor, revision)
    }
}
private open class LiveActivityApi : SubagentsApi() {
    val activityReads = mutableListOf<String>()
    var failActivity = false
    var headline = "Inspecting the published result"
    override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(activity = true, subagents = true))
    override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
        activityReads += id
        if (failActivity) throw ApiFailure(503, "Activity unavailable", true)
        return Reply(ActivityPage(1, id, "$id-turn", "running", emptyList(), revision = headline, observedAt = 1000,
            progress = ActivityProgress("progress-source", headline),
            participants = listOf(ActivityParticipant(SubagentSummary("$id-child-1", id, "Source agent", phase = "running", updatedAt = 1000), "source-event", "started"))))
    }
}
private open class QueueApi : ComposerApi() {
    val queueReads = mutableListOf<String>()
    val mutations = mutableListOf<QueueMutation>()
    val receipts = mutableMapOf<String, QueuePage>()
    var revision = 1
    var loseMutationReply = false
    var conflict = false
    var rows = listOf(
        QueueItem("q-one", MessageRequest("op-one", "First queued", model = "model-a", pluginIds = listOf("plugin-a"), attachmentIds = listOf("file-one"), delivery = "queue"), listOf(Attachment("file-one", "synthetic.txt", "text/plain", 1, Long.MAX_VALUE)), "queued", createdAt = 1),
        QueueItem("q-two", MessageRequest("op-two", "Second queued", delivery = "queue"), emptyList(), "queued", createdAt = 2))
    override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities)
    fun page(id: String) = QueuePage(1, id, rows, "queue-$revision", 1000)
    override suspend fun queue(token: String, id: String, revision: String?): Reply<QueuePage> { queueReads += id; return Reply(page(id)) }
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
        sent += body
        if (body.delivery == "queue") { rows = rows + QueueItem(body.operationId, body, emptyList(), "queued", createdAt = 3); revision++ }
        return CommandResult(body.operationId, "accepted", if (body.delivery == "queue") "queue" else "send")
    }
    override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
        mutations += mutation
        receipts[mutation.operationId]?.let { return it }
        if (conflict) { revision++; throw ApiFailure(409, "Queue changed", code = "queue_conflict") }
        if (mutation.expectedRevision != "queue-$revision") throw ApiFailure(409, "Queue changed", code = "queue_conflict")
        rows = when (mutation.action) {
            "edit" -> rows.map { if (it.id == mutation.itemId) it.copy(message = it.message.copy(text = mutation.text!!)) else it }
            "remove" -> rows.filterNot { it.id == mutation.itemId }
            else -> rows.toMutableList().apply { val item = first { it.id == mutation.itemId }; remove(item); add(mutation.index!!, item) }
        }
        revision++; val result = page(id); receipts[mutation.operationId] = result
        if (loseMutationReply) { loseMutationReply = false; throw ApiFailure(0, "Reply lost", true) }
        return result
    }
}

private class PredispatchQueueApi(private val status: Int, private val code: String) : QueueApi() {
    private val refusals = mutableMapOf<String, ApiFailure>()
    init { rows = rows.map { it.copy(canSendNow = true) } }
    override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
        if (mutation.action != "send_now") return super.changeQueue(token, id, mutation)
        mutations += mutation
        refusals[mutation.operationId]?.let { throw it }
        val failure = ApiFailure(status, "Synthetic pre-dispatch refusal: $code", true, code)
        refusals[mutation.operationId] = failure
        rows = rows.map { if (it.id == mutation.itemId) it.copy(state = "failed", error = failure.message) else it }
        revision++
        throw failure
    }
}

private class FakePcmCapture(private val pcm: ByteArray = ByteArray(16_000), private val atLimit: Boolean = false) : PcmCapture {
    val stopped = CompletableDeferred<Unit>()
    var starts = 0; var finishes = 0; var cancels = 0
    override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording {
        starts++; onProgress(pcm.size * 1000L / 32_000, .25f)
        if (!atLimit) stopped.await()
        return PcmRecording.memory(pcm)
    }
    override fun finish() { finishes++; stopped.complete(Unit) }
    override fun cancel() { cancels++; stopped.cancel() }
}
private open class RecordedApi : QuestionsApi() {
    val transcriptions = mutableListOf<Pair<String, ByteArray>>()
    var transcriptionFailure = false
    override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(questions = true, dictation = true))
    override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
        transcriptions += operationId to wav.copyOf()
        if (transcriptionFailure) throw ApiFailure(503, "Transcription unavailable", true)
        return DictationResult(operationId, "Recorded words")
    }
}

@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class StateTest {
    @Test fun failedRestoreCannotOverwritePairingDraftOrCommandAndCanBeRetried() = runTest {
        val original = SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            drafts = mapOf("chat-01" to "Keep draft"), pendingCommands = mapOf("chat-01" to PendingCommand("operation", "stop", uncertain = true)))
        var loadFails = true
        var writes = 0
        val store = object : PrivateStore {
            override suspend fun load(): SavedState { if (loadFails) error("Temporary read error"); return original }
            override suspend fun save(value: SavedState) { writes++ }
        }
        val controller = MobileController({ FakeApi() }, store, backgroundScope) { 1000 }
        runCurrent(); assertEquals(PrivateStateRestoreFailure.Temporary, controller.state.value.privateStateRestoreFailure)
        assertFalse(controller.state.value.privateStateRestored)
        val paired = requireNotNull(original.session)
        fun notification() = controller.state.value.pushNavigation(paired.serverId, paired.deviceId, "chat-02")
        assertEquals(PushNavigation.Defer, notification())
        controller.background(); advanceTimeBy(121); runCurrent()
        assertEquals(0, writes)
        loadFails = false
        controller.retryPrivateStateRestore(); runCurrent()
        assertTrue(controller.state.value.privateStateRestored)
        assertEquals("Keep draft", controller.state.value.draft)
        assertEquals(original.session, controller.state.value.session)
        assertTrue(controller.state.value.pendingStop)
        assertEquals(PushNavigation.Open("chat-02"), notification())
        assertEquals(PushNavigation.Ignore, controller.state.value.pushNavigation(paired.serverId, "another-device", "chat-02"))
    }

    @Test fun notificationOpensTheSameChatIdOnlyAfterRestoringTheSendingServer() = runTest {
        val chat = "chat-01"
        val paired = session().copy(capabilities = Capabilities(push = true))
        val first = SavedState(serverUrl = "https://first.example", session = paired,
            selectedId = chat, drafts = mapOf(chat to "First draft"))
        val second = SavedState(serverUrl = "https://second.example", session = paired,
            selectedId = "chat-02", drafts = mapOf(chat to "Second draft"))
        val receiver = requireNotNull(second.pushUiBinding())
        val store = MemoryStore(first.copy(inactiveServers = listOf(second)))
        val controller = MobileController({ FakeApi() }, store, backgroundScope) { 1000 }
        runCurrent()
        assertEquals("First draft", controller.state.value.draft)

        assertTrue(controller.openPushTarget(receiver.serverId, receiver.deviceId, chat, receiver.profileId))
        assertTrue(controller.state.value.serverSwitchBusy)
        assertEquals(first.serverUrl, controller.state.value.serverUrl)
        runCurrent()

        assertEquals(second.serverUrl, controller.state.value.serverUrl)
        assertEquals(chat, controller.state.value.selectedId)
        assertEquals("Second draft", controller.state.value.draft)
        assertEquals(first, store.value.inactiveServers.single())
    }

    @Test fun permanentRestoreFailureKeepsPairingAndWritesBlocked() = runTest {
        for (failure in listOf(PrivateStateRestoreFailure.UnsupportedVersion, PrivateStateRestoreFailure.Unreadable)) {
            var reads = 0
            val store = object : PrivateStore {
                override suspend fun load(): SavedState { reads++; throw PrivateStateReadException(failure) }
                override suspend fun save(value: SavedState) { fail("An unreadable store must not be replaced") }
            }
            val controller = MobileController({ error("Pairing must stay blocked") }, store, backgroundScope) { 1000 }
            runCurrent()
            assertEquals(failure, controller.state.value.privateStateRestoreFailure)
            assertFalse(controller.state.value.privateStateRestored)
            controller.retryPrivateStateRestore()
            controller.pair("https://example.com", "secret")
            controller.background(); advanceTimeBy(121); runCurrent()
            assertEquals(1, reads)
        }
    }

    @Test fun newerPrivateStateSchemaIsRecognizedBeforeDecodingItsFields() {
        val newer = runCatching { decodePrivateState("""{"schemaVersion":3,"drafts":[]}""") }.exceptionOrNull() as PrivateStateReadException
        assertEquals(PrivateStateRestoreFailure.UnsupportedVersion, newer.failure)
        val damaged = runCatching { decodePrivateState("""{"schemaVersion":1,"drafts":[]}""") }.exceptionOrNull() as PrivateStateReadException
        assertEquals(PrivateStateRestoreFailure.Unreadable, damaged.failure)
        assertEquals(SavedState(), decodePrivateState("{}"))
    }

    @Test fun failedTurnIsVisibleAndRetryIsScopedToCurrentWritableChat() {
        val page = ActivityPage(1, "chat", "turn", "waiting", emptyList(), revision = "r", observedAt = 1,
            failure = TurnFailure("turn", "capacity", canRetry = true))
        val screen = ScreenState(selectedId = "chat", activity = page, activityCurrent = true)
        assertTrue(screen.activityProgressUi().failure!!.canRetry)
        assertFalse(screen.copy(activityCurrent = false).activityProgressUi().failure!!.canRetry)
        assertFalse(screen.copy(isSubagent = true).activityProgressUi().failure!!.canRetry)
        assertNull(screen.copy(selectedId = "other").activityProgressUi().failure)
        assertNull(screen.copy(activity = page.copy(phase = "running")).activityProgressUi().failure)
        assertNull(screen.copy(turnRetry = TurnRetryState("chat", "older", busy = true)).activityProgressUi().retry)
    }
    @Test fun separateDesktopQuestionLimitStaysQuietAndAutomaticallyRecovers() = runTest {
        val question = Question("question", "turn", "Proceed?", emptyList())
        val api = RecoveryApi().apply { pendingQuestions = listOf(question) }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com",
            session = session().copy(capabilities = api.capabilities), selectedId = "chat-01"))
        val controller = MobileController({ api }, store, backgroundScope, now = { testScheduler.currentTime })
        runCurrent(); controller.foreground(); runCurrent()
        assertTrue(controller.state.value.questionsCurrent)
        controller.questionDraft(question.id, "Retain my draft")

        api.questionsFailure = ApiFailure(503, "Check Desktop for questions.", true, "desktop_incompatible", "adapt_pc_server")
        advanceTimeBy(5_001); runCurrent()
        val limited = controller.state.value
        assertFalse(limited.questionsCurrent)
        assertNull(limited.questionsError)
        assertTrue(conversationReadFailures(limited).isEmpty())
        assertEquals(listOf(question), limited.questions?.questions)
        assertEquals("Retain my draft", limited.questionDrafts[question.id])

        val limitedReads = api.observations.getValue("questions")
        advanceTimeBy(15_000); runCurrent()
        assertTrue(api.observations.getValue("questions") > limitedReads)
        api.pendingQuestions = emptyList()
        api.questionsFailure = null
        advanceTimeBy(35_000); runCurrent()
        assertTrue(controller.state.value.questionsCurrent)
        assertTrue(controller.state.value.questions!!.questions.isEmpty())
        assertTrue(conversationReadFailures(controller.state.value).isEmpty())

        api.questionsFailure = ApiFailure(503, "Question connection failed.", true)
        advanceTimeBy(5_000); runCurrent()
        assertEquals(ConversationReadArea.Questions, conversationReadFailures(controller.state.value).single().area)
        api.questionsFailure = ApiFailure(503, "Unsupported Desktop protocol.", false, "desktop_incompatible", "adapt_pc_server")
        advanceTimeBy(5_000); runCurrent()
        assertEquals("Unsupported Desktop protocol.", conversationReadFailures(controller.state.value).single().message)
        controller.background()
    }

    @Test fun oneReadRecoveryRestartsExhaustedSourcesCoalescesTapsAndClearsOnlyRecoveredProblems() = runTest {
        val api = RecoveryApi()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session().copy(capabilities = api.capabilities), selectedId = "chat-01", drafts = mapOf("chat-01" to "Independent draft")))
        val controller = MobileController({ api }, store, backgroundScope)
        runCurrent(); controller.foreground(); runCurrent()
        api.unavailable = true
        advanceTimeBy(60001); runCurrent()
        assertEquals(listOf("Temporary network failure"), conversationProblemMessages(conversationReadFailures(controller.state.value)))
        val backingOff = api.observations["history"] ?: 0
        advanceTimeBy(30001); runCurrent()
        assertTrue("Temporary failures continue with capped automatic recovery", (api.observations["history"] ?: 0) > backingOff)
        api.unavailable = false; api.queueUnavailable = true; api.barrier = CompletableDeferred()
        controller.retryConversationProblems(); runCurrent()
        assertTrue(controller.state.value.readRecoveryPending)
        val pending = api.observations.toMap()
        controller.retryConversationProblems(); runCurrent(); assertEquals("Repeated taps must join the active recovery", pending, api.observations)
        api.barrier!!.complete(Unit); runCurrent(); api.barrier = null
        assertFalse(controller.state.value.readRecoveryPending)
        assertNull(controller.state.value.historyError); assertNull(controller.state.value.activityError); assertNull(controller.state.value.questionsError)
        assertNotNull(controller.state.value.queueError)
        assertEquals(setOf(ConversationReadArea.Queue), conversationReadFailures(controller.state.value).map { it.area }.toSet())
        api.queueUnavailable = false
        controller.retryConversationProblems(); runCurrent()
        assertTrue(conversationReadFailures(controller.state.value).isEmpty())
        assertFalse(controller.state.value.readRecoveryPending)
        assertEquals("Independent draft", controller.state.value.draft)
        assertTrue(api.sent.isEmpty()); assertEquals(0, api.stops)
        controller.background()
    }
    @Test fun automaticReadRecoveryClearsEveryObserverWithoutATapAndPreservesPendingCommands() = runTest {
        val api = RecoveryApi().apply { unavailable = true }
        val command = PendingCommand("uncertain-send", "send", MessageRequest("uncertain-send", "Keep pending bytes"), uncertain = true)
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session().copy(capabilities = api.capabilities),
            selectedId = "chat-01", drafts = mapOf("chat-01" to "Independent draft"), pendingCommands = mapOf("chat-01" to command)))
        val controller = MobileController({ api }, store, backgroundScope) { testScheduler.currentTime }
        runCurrent(); controller.foreground(); runCurrent()
        advanceTimeBy(95000); runCurrent()
        for (area in listOf("history", "catalog", "activity", "questions", "queue", "composer"))
            assertTrue("$area must continue after three failures", (api.observations[area] ?: 0) > 3)
        assertFalse(conversationReadFailures(controller.state.value).isEmpty())
        api.unavailable = false
        advanceTimeBy(35000); runCurrent()
        assertTrue(conversationReadFailures(controller.state.value).isEmpty())
        assertEquals(command, store.value.pendingCommands["chat-01"])
        assertEquals("Independent draft", controller.state.value.draft)
        assertTrue(api.sent.isEmpty()); assertEquals(0, api.stops)
        controller.background(); runCurrent()
        val stopped = api.observations.toMap()
        advanceTimeBy(120000); runCurrent(); assertEquals(stopped, api.observations)
        api.unavailable = true; controller.foreground(); runCurrent()
        assertTrue(api.observations != stopped)
        api.unavailable = false
        advanceTimeBy(35000); runCurrent()
        assertTrue(conversationReadFailures(controller.state.value).isEmpty())
        assertEquals(command, store.value.pendingCommands["chat-01"])
        assertTrue(api.sent.isEmpty()); controller.background()
    }
    @Test fun readRecoveryNeverReplaysAnUncertainCommandAndBackgroundReleasesItsBusyState() = runTest {
        val api = RecoveryApi()
        val command = PendingCommand("uncertain-send", "send", MessageRequest("uncertain-send", "Keep the exact pending bytes"), uncertain = true)
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session().copy(capabilities = api.capabilities), selectedId = "chat-01", drafts = mapOf("chat-01" to "Independent draft"), pendingCommands = mapOf("chat-01" to command)))
        val controller = MobileController({ api }, store, backgroundScope)
        runCurrent(); api.unavailable = true; controller.foreground(); runCurrent()
        api.unavailable = false; api.barrier = CompletableDeferred()
        controller.retryConversationProblems(); runCurrent()
        assertTrue(controller.state.value.readRecoveryPending)
        controller.background(); runCurrent()
        assertFalse(controller.state.value.readRecoveryPending)
        api.barrier!!.complete(Unit); api.barrier = null
        controller.foreground(); runCurrent()
        assertEquals(command, store.value.pendingCommands["chat-01"])
        assertTrue(controller.state.value.commandUncertain)
        assertTrue(api.sent.isEmpty()); assertEquals(0, api.stops)
        assertEquals("Independent draft", controller.state.value.draft)
        controller.background()
    }
    @Test fun backgroundComposerObservationDoesNotConnectUntilExplicitSettingsAction() = runTest {
        var connects = 0
        val capabilities = composerCapabilities.copy(sessionConnect = true)
        val api = object : ComposerApi() {
            override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", capabilities)
            override suspend fun connectSession(token: String, id: String) { connects++ }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session().copy(capabilities = capabilities), selectedId = "chat-01"))
        val controller = MobileController({ api }, store, backgroundScope)
        runCurrent(); controller.refreshComposer(); runCurrent()
        assertEquals(0, connects)
        assertTrue(controller.state.value.composer?.canSend == true)
        controller.connectComposer(); runCurrent()
        assertEquals(1, connects)
        controller.refreshComposer(); runCurrent()
        assertEquals(1, connects)
    }
    @Test fun retiredLiveSubscriptionCannotRefreshTheSameChatAfterReselection() = runTest {
        var generation = 1
        var connected = 0
        var wakeups = 0
        var refreshes = 0
        lateinit var emit: suspend () -> Unit
        val api = object : FakeApi() {
            override suspend fun streamEvents(token: String, threadId: String?, catalogRevision: String?, historyRevision: String?,
                activityRevision: String?, onConnected: () -> Unit, onEvent: suspend (LiveWaitResult) -> Unit) {
                assertEquals("chat-01", threadId)
                assertEquals("current", historyRevision)
                emit = { onConnected(); onEvent(LiveWaitResult(changed = true, historyChanged = true)) }
                CompletableDeferred<Unit>().await()
            }
        }
        val session = object : AuthorizedSession {
            override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T = api.block("synthetic")
        }
        val current = ScreenState(selectedId = "chat-01", history = sampleHistory())
        val reads = LiveReadCoordinator(session, { true }, { current }, { generation }, { true }) { refreshes++ }
        val stream = async { reads.observe({ connected++ }, { wakeups++ }) }
        runCurrent()
        emit()
        generation++ // A new selection can have the same thread ID.
        emit()
        stream.cancel()
        stream.join()
        assertEquals(1, connected)
        assertEquals(1, wakeups)
        assertEquals(1, refreshes)
    }

    @Test fun foregroundComposerKeepsTenSecondReadsWhileQuietSseSuppressesCatalogPolling() = runTest {
        val capabilities = composerCapabilities.copy(sessionConnect = true, liveEvents = true)
        val api = object : ComposerApi() {
            var catalogReads = 0
            var streamStarts = 0
            var connects = 0
            override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", capabilities)
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                catalogReads++
                return super.chats(token, cursor, revision)
            }
            override suspend fun streamEvents(token: String, threadId: String?, catalogRevision: String?, historyRevision: String?,
                activityRevision: String?, onConnected: () -> Unit, onEvent: suspend (LiveWaitResult) -> Unit) {
                streamStarts++; onConnected(); CompletableDeferred<Unit>().await()
            }
            override suspend fun connectSession(token: String, id: String) { connects++ }
        }
        val controller = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")),
            backgroundScope) { testScheduler.currentTime + 1_000 }
        runCurrent(); controller.foreground(); runCurrent()
        assertEquals(1, api.streamStarts)
        assertEquals(1, api.composerReads)
        val catalogReads = api.catalogReads
        controller.model("model-b"); controller.draft("Keep my draft")
        advanceTimeBy(9_999); runCurrent(); assertEquals(1, api.composerReads)
        advanceTimeBy(1); runCurrent(); assertEquals(2, api.composerReads)
        advanceTimeBy(10_000); runCurrent(); assertEquals(3, api.composerReads)
        assertEquals(catalogReads, api.catalogReads)
        assertEquals("model-b", controller.state.value.selectedModel)
        assertEquals("Keep my draft", controller.state.value.draft)
        assertEquals(0, api.connects); assertTrue(api.sent.isEmpty())
        controller.background(); advanceTimeBy(30_000); runCurrent(); assertEquals(3, api.composerReads)
    }
    @Test fun composerRecoversWithItsOwnBackoffEvenAfterCatalogAndHistoryCannotRefresh() = runTest {
        val api = object : ComposerApi() {
            var catalogReads = 0
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                catalogReads++; throw ApiFailure(403, "Catalog unavailable")
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                reads++; throw ApiFailure(503, "History unavailable", true)
            }
            override suspend fun composer(token: String, id: String): ComposerOptions {
                val options = super.composer(token, id)
                if (composerReads <= 2) throw ApiFailure(503, "Composer unavailable", true)
                return options
            }
        }
        val controller = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            drafts = mapOf("chat-01" to "Keep the draft"))), backgroundScope) { testScheduler.currentTime + 1_000 }
        runCurrent(); controller.foreground(); runCurrent()
        assertEquals(1, api.composerReads)
        assertNotNull(controller.state.value.composerError)
        val catalogReads = api.catalogReads
        advanceTimeBy(999); runCurrent(); assertEquals(1, api.composerReads)
        advanceTimeBy(1); runCurrent(); assertEquals(2, api.composerReads)
        advanceTimeBy(1_999); runCurrent(); assertEquals(2, api.composerReads)
        advanceTimeBy(1); runCurrent(); assertEquals(3, api.composerReads)
        assertNull(controller.state.value.composerError)
        assertTrue(controller.state.value.composer?.canSend == true)
        assertEquals("Keep the draft", controller.state.value.draft)
        advanceTimeBy(9_999); runCurrent(); assertEquals(3, api.composerReads)
        advanceTimeBy(1); runCurrent(); assertEquals(4, api.composerReads)
        assertEquals(catalogReads, api.catalogReads)
        assertTrue(api.sent.isEmpty()); controller.background()
    }
    @Test fun retiredComposerReadCannotOverlapTheNextOwnerEvenThroughRepeatedRefreshes() = runTest {
        val started = mutableListOf<String>()
        val held = CompletableDeferred<Unit>()
        var inFlight = 0; var maxInFlight = 0
        val api = object : ComposerApi() {
            override suspend fun composer(token: String, id: String): ComposerOptions {
                started += id; inFlight++; maxInFlight = maxOf(maxInFlight, inFlight)
                try {
                    val options = super.composer(token, id)
                    if (started.size == 2) withContext(NonCancellable) { held.await() }
                    return if (id == "chat-02") options.copy(selectedModel = "model-b", selectedEffort = "low") else options
                } finally { inFlight-- }
            }
        }
        val controller = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")),
            backgroundScope) { testScheduler.currentTime + 1_000 }
        try {
            runCurrent(); controller.foreground(); runCurrent()
            advanceTimeBy(10_000); runCurrent()
            assertEquals(listOf("chat-01", "chat-01"), started)
            controller.select("chat-02"); runCurrent()
            controller.refreshComposer(); controller.refreshComposer(); runCurrent()
            advanceTimeBy(20_000); runCurrent()
            assertEquals(listOf("chat-01", "chat-01"), started)
            held.complete(Unit); runCurrent()
            assertEquals(listOf("chat-01", "chat-01", "chat-02"), started)
            assertEquals(1, maxInFlight)
            assertEquals("chat-02", controller.state.value.selectedId)
            assertEquals("model-b", controller.state.value.selectedModel)
            controller.background(); advanceTimeBy(30_000); runCurrent()
            assertEquals(3, started.size); assertTrue(api.sent.isEmpty())
        } finally { held.complete(Unit); controller.background(); runCurrent() }
    }
    @Test fun upgradeReloadsGoalDiscardedByOldDecoderDespiteMatchingServerRevision() = runTest {
        val full = ActivityPage(1, "chat-01", phase = "idle", items = emptyList(), revision = "unchanged-source", observedAt = 1000,
            goalKnown = true, goal = ThreadGoal("Finish the synthetic task", status = "blocked"))
        val revisions = mutableListOf<String?>()
        val api = object : ProjectActivityApi() {
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                revisions += revision
                return if (revision == full.revision) Reply(notModified = true) else Reply(full)
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session().copy(capabilities = composerCapabilities.copy(activity = true)), selectedId = "chat-01",
            activities = mapOf("chat-01" to ActivitySnapshot(full.copy(goalKnown = false, goal = null), 1000, 1))))
        val controller = MobileController({ api }, store, backgroundScope, now = { 1000L })
        runCurrent(); controller.foreground(); runCurrent(); advanceTimeBy(100); runCurrent()
        assertTrue(controller.state.value.activityCurrent)
        assertEquals("Finish the synthetic task", controller.state.value.activity?.goal?.objective)
        assertNull(revisions.first())
        controller.background()
    }
    @Test fun permissionChoiceIsLocalPerChatAndTravelsWithTheQueuedMessage() = runTest {
        val api = PermissionApi()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.togglePlugin("plugin-a"); c.permission("read-only"); c.refreshComposer(); runCurrent()
        assertEquals("read-only", c.state.value.selectedPermission); assertEquals("Keep draft", c.state.value.draft)
        assertEquals(listOf("plugin-a"), c.state.value.selectedPluginIds); assertTrue(api.sent.isEmpty())
        assertEquals("default", api.permissions?.current)
        c.select("chat-02"); runCurrent(); assertNull(c.state.value.selectedPermission)
        c.select("chat-01"); runCurrent(); assertEquals("read-only", c.state.value.selectedPermission)
        c.send(); runCurrent()
        assertEquals("read-only", api.sent.single().permission); assertEquals("queue", api.sent.single().delivery)
        assertEquals("Keep draft", api.sent.single().text); assertEquals(listOf("plugin-a"), api.sent.single().pluginIds)
        c.background()
    }
    @Test fun unavailablePermissionRemainsSelectedUntilExplicitlyClearedAndCannotSend() = runTest {
        val api = PermissionApi()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.draft("Keep"); c.permission("read-only")
        api.permissions = api.permissions!!.copy(available = listOf("default")); c.refreshComposer(); runCurrent(); c.send(); runCurrent()
        assertTrue(api.sent.isEmpty()); assertEquals("read-only", c.state.value.selectedPermission); assertFalse(c.state.value.pendingSend)
        api.permissions = null; c.refreshComposer(); runCurrent(); c.permission("full-access"); c.send(); runCurrent()
        assertEquals("read-only", c.state.value.selectedPermission); assertTrue(api.sent.isEmpty()); assertEquals("Keep", c.state.value.draft)
        c.permission(null); c.send(); runCurrent()
        assertNull(api.sent.single().permission); c.background()
    }
    @Test fun changedPermissionCannotSteerActiveWorkAndKnownServerRefusalRetainsEditableDraft() = runTest {
        val api = PermissionApi()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.draft("Keep"); c.permission("read-only"); c.sendNow(); runCurrent()
        assertTrue(api.sent.isEmpty()); assertFalse(c.state.value.pendingSend)
        for (code in listOf("permission_unavailable", "permission_requires_idle")) {
            api.failure = ApiFailure(409, "Source refused before dispatch", false, code)
            c.send(); runCurrent()
            assertFalse(c.state.value.commandUncertain); assertFalse(c.state.value.pendingSend)
            c.draft("Still editable: $code"); assertEquals("Still editable: $code", c.state.value.draft)
        }
        api.failure = null; c.permission("default"); assertNull(c.state.value.selectedPermission)
        c.sendNow(); runCurrent(); assertNull(api.sent.last().permission); assertEquals("now", api.sent.last().delivery); c.background()
    }
    @Test fun pendingPermissionSubmissionLocksSelectionAndRetriesExactSavedPayload() = runTest {
        val api = PermissionApi(); api.failure = ApiFailure(503, "Connection lost", true)
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.draft("One operation"); c.permission("read-only"); c.send(); runCurrent()
        val original = api.sent.single(); assertTrue(c.state.value.pendingSend)
        c.permission("full-access"); assertEquals("read-only", c.state.value.selectedPermission); c.background()
        api.failure = null; api.permissions = null
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); restored.foreground(); runCurrent(); restored.send(); runCurrent()
        assertEquals(listOf(original, original), api.sent); assertFalse(restored.state.value.pendingSend); restored.background()
    }
    @Test fun desktopMobileDesktopUsesTheChatPairAndNeverReplaysThePhoneCache() = runTest {
        val api = object : ComposerApi() {
            var owner = "model-b" to "low"
            override suspend fun composer(token: String, id: String) = super.composer(token, id)
                .copy(selectedModel = owner.first, selectedEffort = owner.second)
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                if (body.model != null) owner = body.model to requireNotNull(body.effort)
                return super.send(token, id, body)
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        fun phone() = MobileController({ api }, store, backgroundScope) { 1000 }
        val c = phone()
        runCurrent(); c.foreground(); runCurrent()
        assertEquals("model-b", c.state.value.selectedModel); assertEquals("low", c.state.value.selectedEffort)
        c.model("model-a"); c.effort("high"); c.draft("From mobile"); c.background(); advanceTimeBy(200); runCurrent()
        val restored = phone()
        runCurrent(); restored.foreground(); runCurrent()
        assertEquals("model-a", restored.state.value.selectedModel); assertEquals("high", restored.state.value.selectedEffort)
        restored.send(); runCurrent()
        assertEquals("model-a" to "high", api.owner)
        restored.background(); runCurrent()
        api.owner = "model-b" to "low"
        restored.foreground(); runCurrent()
        assertEquals("model-b", restored.state.value.selectedModel); assertEquals("low", restored.state.value.selectedEffort)
        restored.draft("Use the latest PC choice"); restored.send(); runCurrent()
        assertNull(api.sent.last().model); assertNull(api.sent.last().effort)
        assertEquals("model-b" to "low", api.owner); assertEquals(2, api.sent.size)
        restored.background()
    }

    @Test fun composerUsesOnlyTheLatestMatchingTurnWhenOwnerSettingsAreMissing() = runTest {
        val api = object : ComposerApi() {
            var next: String? = null
            override suspend fun composer(token: String, id: String) = super.composer(token, id)
                .copy(selectedModel = next, selectedEffort = next?.let { "low" })
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                delay(35)
                return Reply(HistoryPage(1, id, listOf(Turn("last", "completed", messages = emptyList(),
                    settings = TurnSettings("model-a", "high"))), revision = "latest", observedAt = 1))
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertNull(c.state.value.selectedModel)
        advanceTimeBy(50); runCurrent()
        assertEquals("model-a", c.state.value.selectedModel); assertEquals("high", c.state.value.selectedEffort)
        api.next = "model-b"; c.refreshComposer(); runCurrent()
        assertEquals("model-b", c.state.value.selectedModel); assertEquals("low", c.state.value.selectedEffort)
        api.next = null; c.refreshComposer(); runCurrent()
        c.draft("Follow chat"); c.send(); runCurrent()
        assertNull(api.sent.single().model); assertNull(api.sent.single().effort)
        c.background()
    }

    @Test fun queueEditorUsesTheRowOrChatWithoutStealingAnIndependentChoice() = runTest {
        val api = QueueApi()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.model("model-b"); c.draft("Later")
        fun settings() = c.state.value.composerUi().settings.let { it.selectedModel to it.selectedEffort }
        assertEquals("model-b" to "low", settings())
        c.beginQueueEdit("q-two")
        assertEquals("model-a" to "medium", settings())
        c.cancelQueueEdit(); c.beginQueueEdit("q-one")
        assertEquals("model-a" to null, settings())
        c.cancelQueueEdit()
        assertEquals("model-b" to "low", settings())
        c.send(); runCurrent()
        assertEquals("model-b", api.sent.single().model); assertEquals("low", api.sent.single().effort)
        c.background()
    }

    @Test fun removingTheLastLegacyAttachmentRetiresItsOldChoice() = runTest {
        val file = Attachment("draft-file", "draft.txt", "text/plain", 1, Long.MAX_VALUE)
        val api = ComposerApi()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            attachments = mapOf("chat-01" to listOf(file)),
            composerSelections = mapOf("chat-01" to ComposerSelection("model-b", "low"))))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertEquals("model-b", c.state.value.selectedModel)
        c.removeAttachment(file.id); runCurrent()
        assertEquals("model-a", c.state.value.selectedModel)
        c.draft("New text"); c.send(); runCurrent()
        assertNull(api.sent.single().model); assertNull(api.sent.single().effort)
        c.background()
    }

    @Test fun staleOrUnrelatedTurnsCannotSupplyMissingSettings() {
        val latest = Turn("last", "completed", messages = emptyList(), settings = TurnSettings("model-a", "high"))
        val page = sampleHistory().copy(turns = listOf(latest))
        val state = ScreenState(selectedId = page.threadId, history = page)
        val empty = ComposerOptions()
        assertEquals(SavedDesktopComposerSettings("model-a", "high"), state.chatModel(empty))
        for (invalid in listOf(state.copy(retainedHistory = true), state.copy(historyNewerAvailable = true),
            state.copy(selectedId = "another"), state.copy(historyError = "stale"),
            state.copy(history = page.copy(turns = listOf(latest, latest.copy(id = "new", settings = null))))))
            assertEquals(SavedDesktopComposerSettings(), invalid.chatModel(empty))
        assertEquals(SavedDesktopComposerSettings("model-b", null), state.chatModel(empty.copy(selectedModel = "model-b")))
    }

    @Test fun clearingAnOldDraftCannotRearmItsModelWhenTypingAgain() = runTest {
        val api = ComposerApi()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            drafts = mapOf("chat-01" to "Before upgrade"),
            composerSelections = mapOf("chat-01" to ComposerSelection("model-b", "low"))))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertEquals("model-b", c.state.value.selectedModel)
        c.draft(""); c.refreshComposer(); runCurrent()
        assertEquals("model-a", c.state.value.selectedModel)
        c.draft("Independent"); c.send(); runCurrent()
        assertNull(api.sent.single().model); assertNull(api.sent.single().effort)
        c.background()
    }

    @Test fun oldPhoneChoiceFollowsDesktopUntilAnotherDeliberateChoice() = runTest {
        val api = object : QueueApi() {
            var astra = true
            override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(
                models = listOf(ComposerModel("astra", "Astra", efforts = listOf("xhigh", "ultra"), defaultEffort = "xhigh"),
                    ComposerModel("sol", "Sol", efforts = listOf("xhigh"), defaultEffort = "xhigh")),
                selectedModel = if (astra) "astra" else "sol", selectedEffort = if (astra) "ultra" else "xhigh")
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            composerSelections = mapOf("chat-01" to ComposerSelection("sol", "xhigh", pluginIds = listOf("plugin-a")))))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertEquals("astra", c.state.value.selectedModel); assertEquals("ultra", c.state.value.selectedEffort)
        c.draft("Unrelated"); c.beginQueueEdit("q-two"); c.queueEditText("In progress")
        api.astra = false; c.refreshComposer(); runCurrent()
        assertEquals("In progress", c.state.value.queueEdit?.text)
        c.cancelQueueEdit()
        assertEquals("Unrelated", c.state.value.draft)
        assertEquals("sol", c.state.value.selectedModel); assertEquals("xhigh", c.state.value.selectedEffort)
        api.astra = true // The owner changed again while the phone still displays Sol.
        c.send(); runCurrent()
        assertNull(api.sent.single().model); assertNull(api.sent.single().effort)
        assertEquals(listOf("plugin-a"), api.sent.single().pluginIds)
        c.refreshComposer(); runCurrent(); c.model("sol"); c.refreshComposer(); runCurrent()
        assertEquals("sol", c.state.value.selectedModel)
        c.draft("Explicit"); c.send(); runCurrent()
        assertEquals("sol", api.sent.last().model); assertEquals("xhigh", api.sent.last().effort)
        c.refreshComposer(); runCurrent()
        assertEquals(false, store.value.composerSelections["chat-01"]?.pendingModelChoice)
        assertEquals("astra", c.state.value.selectedModel); assertEquals("ultra", c.state.value.selectedEffort)
        c.draft("Next"); c.send(); runCurrent()
        assertNull(api.sent.last().model); assertNull(api.sent.last().effort)
        assertEquals(3, api.sent.size)
        c.background()
    }

    @Test fun reselectingTheCurrentModelDoesNotResetItsEffort() = runTest {
        val api = ComposerApi()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.effort("high"); c.model("model-a"); c.refreshComposer(); runCurrent()
        assertEquals("high", c.state.value.selectedEffort)
        c.background()
    }

    @Test fun changingModelKeepsSupportedEffortAndUsesNearestLowerEffort() = runTest {
        val api = object : ComposerApi() {
            override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(
                models = listOf(
                    ComposerModel("astra", "Astra", efforts = listOf("low", "ultra", "persist"), defaultEffort = "low"),
                    ComposerModel("sol", "Sol", efforts = listOf("low", "ultra", "xhigh"), defaultEffort = "low"),
                    ComposerModel("other", "Other", efforts = listOf("low", "xhigh", "high"), defaultEffort = "low")),
                selectedModel = "astra", selectedEffort = "ultra")
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.model("sol"); assertEquals("ultra", c.state.value.selectedEffort)
        c.model("astra"); c.effort("persist"); c.model("sol")
        assertEquals("ultra", c.state.value.selectedEffort)
        c.model("other"); assertEquals("xhigh", c.state.value.selectedEffort)
        c.model("sol"); c.refreshComposer(); runCurrent()
        assertEquals("xhigh", c.state.value.selectedEffort)
        c.draft("Keep my settings"); c.sendNow(); runCurrent()
        assertEquals("sol", api.sent.single().model)
        assertEquals("xhigh", api.sent.single().effort)
        c.background()
    }

    @Test fun draftModelSpeedFallbackPreservesCompatibleTiersAndDoesNotInventUnknownSpeed() {
        val fast = ComposerServiceTier("priority", "Fast")
        val ultra = ComposerServiceTier("ultrafast", "Ultra")
        val model = ComposerModel("model", "Model", serviceTiers = listOf(fast, ultra))
        assertEquals("ultrafast", model.speedTierForModelChange("ultrafast"))
        assertEquals("priority", model.speedTierForModelChange("priority"))
        assertEquals("priority", model.copy(serviceTiers = listOf(fast)).speedTierForModelChange("ultrafast"))
        assertEquals("default", model.copy(serviceTiers = emptyList()).speedTierForModelChange("priority"))
        assertEquals("ultrafast", model.copy(serviceTiers = null).speedTierForModelChange("ultrafast"))
        assertNull(model.speedTierForModelChange(null))
        assertEquals("flex", model.speedTierForModelChange("flex"))
    }

    @Test fun unsupportedLocalChoiceSurvivesCatalogGapsAndNeverSendsAnotherPair() = runTest {
        val api = object : ComposerApi() {
            var missing = false
            override suspend fun composer(token: String, id: String) = super.composer(token, id).let {
                if (missing) it.copy(models = it.models.take(1)) else it
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.model("model-b"); c.draft("Keep my choice")
        api.missing = true; c.refreshComposer(); runCurrent(); c.sendNow(); runCurrent()
        assertTrue(api.sent.isEmpty()); assertEquals("Keep my choice", c.state.value.draft)
        assertEquals("model-b", c.state.value.selectedModel)
        api.missing = false; c.refreshComposer(); runCurrent(); c.sendNow(); runCurrent()
        assertEquals("model-b", api.sent.single().model)
        assertEquals("low", api.sent.single().effort)
        c.background()
    }

    @Test fun confirmedSpeedChangesStayWithTheChatAndNeverSend() = runTest {
        val api = SpeedApi()
        val id = "chat-01"
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = id))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertTrue(c.state.value.speedChanges.isEmpty())
        c.draft("Keep my draft")
        c.changeSpeed("priority"); runCurrent()
        val first = c.state.value.speedChanges.single()
        assertEquals("default", first.from)
        assertEquals("priority", first.to)
        assertEquals("chat-01-35", first.turnId)
        assertEquals("m-35", first.afterMessageId)
        c.model("model-b"); c.refreshComposer(); runCurrent()
        api.speed = ComposerSpeed(true, null)
        c.openSessionStatus(); runCurrent()
        assertEquals(listOf("priority", "default"), c.state.value.speedChanges.map { it.to })
        assertEquals("model-b", c.state.value.selectedModel)
        assertEquals("Keep my draft", c.state.value.draft)
        assertEquals(1, api.changes.size)
        assertTrue(api.sent.isEmpty())
        c.closeSessionStatus(); c.foreground(); runCurrent()
        assertEquals(c.state.value.speedChanges, store.value.snapshots.getValue(id).speedChanges)
        c.select("chat-02"); runCurrent()
        assertTrue(c.state.value.speedChanges.isEmpty())
        c.select(id); runCurrent()
        assertEquals(2, c.state.value.speedChanges.size)
        c.background()
    }

    @Test fun transientSpeedObservationDoesNotBlockTheDraftOrInventAChange() = runTest {
        val api = SpeedApi()
        var clock = 1000L
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { clock }
        runCurrent(); c.foreground(); runCurrent()
        c.model("model-b"); c.draft("Still writing")
        api.readFailure = ApiFailure(503, "Unavailable", true)
        c.openSessionStatus(); runCurrent()
        assertNull(c.state.value.sessionStatusUi().speedTier)
        assertNull(c.state.value.composerError)
        assertFalse(c.state.value.composerBusy)
        assertEquals("Still writing", c.state.value.draft)
        assertEquals("model-b", c.state.value.selectedModel)
        api.readFailure = null
        clock += 61_000
        c.refreshSessionStatus(); runCurrent()
        assertEquals("default", c.state.value.sessionStatusUi().speedTier)
        assertTrue(c.state.value.speedChanges.isEmpty())
        assertTrue(api.changes.isEmpty() && api.sent.isEmpty())
        c.background()
    }

    @Test fun speedEvidenceNeedsTwoKnownObservationsAndCurrentHistory() {
        val before = ComposerOptions(speed = ComposerSpeed(true, "priority"))
        val after = ComposerOptions(speed = ComposerSpeed(true, "default"))
        val state = ScreenState(selectedId = "a", history = sampleHistory("a"), composer = before)
        assertNull(state.speedTransition("b", after))
        assertNull(state.speedTransition("a", before.copy(speed = ComposerSpeed(true, "fast"))))
        assertNull(state.speedTransition("a", after.copy(speed = ComposerSpeed(false, null))))
        assertNull(state.speedTransition("a", after.copy(speed = ComposerSpeed(true, "unexpected"))))
        assertNull(state.speedTransition("a", after.copy(queueOnly = true)))
        assertNull(state.copy(retainedHistory = true).speedTransition("a", after))
        assertNull(state.copy(composer = null).speedTransition("a", after))
        assertEquals("default", state.speedTransition("a", after)?.to)
    }

    @Test fun changingSpeedDoesNotWriteBackAnOldObservationAfterOwnerRefresh() = runTest {
        val api = SpeedApi()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.togglePlugin("plugin-a")
        api.ownerEffort = "high"; c.refreshComposer(); runCurrent()
        assertEquals("high", c.state.value.selectedEffort)
        c.changeSpeed("priority"); runCurrent()
        assertEquals("high", api.changes.single().second.effort)
        assertEquals("high", api.changes.single().second.expected.effort)
        assertNull(c.state.value.composerError)
        c.background()
    }

    @Test fun desktopSpeedAllowsExplicitNormalFromUnknownWithoutSendingOrInferringAChange() = runTest {
        val api = SpeedApi()
        api.speed = ComposerSpeed(lastKnownTier = "priority")
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com",
            session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.draft("Unsent")
        c.changeSpeed(null); c.changeSpeed("priority"); runCurrent()
        assertTrue(api.changes.isEmpty())
        api.speed = api.speed.copy(desktopWritable = true)
        c.refreshComposer(); runCurrent()
        assertTrue(api.changes.isEmpty())
        c.changeSpeed(null); runCurrent()
        val change = api.changes.single().second
        assertEquals(ComposerSpeedExpected("model-a", "medium", null, known = false), change.expected)
        assertNull(change.tier)
        assertEquals("default", c.state.value.sessionStatusUi().speedTier)
        assertNull(c.state.value.sessionStatusUi().lastKnownTier)
        assertTrue(c.state.value.speedChanges.isEmpty())
        assertEquals("Unsent", c.state.value.draft)
        assertTrue(api.sent.isEmpty())
        c.background()
    }

    @Test fun desktopSpeedCannotCommitDraftModelOrEffortEvenWhenTheTierIsKnown() = runTest {
        val api = SpeedApi()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com",
            session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        for (known in listOf(false, true)) {
            api.speed = ComposerSpeed(known = known, desktopWritable = true)
            c.refreshComposer(); runCurrent()
            c.effort("high"); c.changeSpeed("priority"); runCurrent()
            assertEquals("high", c.state.value.selectedEffort)
            c.model("model-b"); c.changeSpeed("priority"); runCurrent()
            assertEquals("model-b", c.state.value.selectedModel)
            assertTrue(api.changes.isEmpty())
            c.model("model-a"); c.effort("medium")
        }
        c.changeSpeed("priority"); runCurrent()
        assertEquals(ComposerSpeedExpected("model-a", "medium", null), api.changes.single().second.expected)
        assertEquals("priority", c.state.value.sessionStatusUi().speedTier)
        c.refreshComposer(); runCurrent()
        assertEquals(listOf("priority"), c.state.value.speedChanges.map { it.to })
        assertTrue(api.sent.isEmpty())
        c.background()
    }

    @Test fun speedChangePreservesDraftAndContextAndDoesNotSendOrRepeatPendingWrites() = runTest {
        val api = SpeedApi(); api.waitForWrite = CompletableDeferred()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep this draft"))), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.togglePlugin("plugin-a")
        c.changeSpeed("priority"); c.changeSpeed("priority"); runCurrent()
        assertEquals(1, api.changes.size); assertTrue(c.state.value.settingsBusy)
        c.send(); c.model("model-b"); c.effort("high"); runCurrent()
        assertTrue(api.sent.isEmpty()); assertEquals("model-a", c.state.value.selectedModel); assertEquals("medium", c.state.value.selectedEffort)
        api.waitForWrite!!.complete(Unit); runCurrent()
        assertFalse(c.state.value.settingsBusy); assertEquals(ComposerSpeed(true, "priority"), c.state.value.composer?.speed)
        assertEquals("Keep this draft", c.state.value.draft); assertEquals(listOf("plugin-a"), c.state.value.selectedPluginIds)
        assertEquals(ComposerSpeedExpected("model-a", "medium", "default"), api.changes.single().second.expected)
        c.changeSpeed(null); runCurrent()
        assertEquals(2, api.changes.size); assertNull(api.changes.last().second.tier)
        assertEquals("priority", api.changes.last().second.expected.tier); assertTrue(api.sent.isEmpty())
        c.changeSpeed(null); runCurrent(); assertEquals("Normal and default are the same setting", 2, api.changes.size)
        c.background()
    }
    @Test fun uncertainSpeedRequiresReadbackAndNeverReplaysTheWrite() = runTest {
        val api = SpeedApi(); api.failure = ApiFailure(504, "Setting outcome is unknown", true)
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep"))), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.changeSpeed("priority"); runCurrent()
        assertFalse(c.state.value.settingsBusy); assertEquals(false, c.state.value.composer?.speed?.known)
        assertTrue(c.state.value.composerErrorIsLoad); assertEquals("Keep", c.state.value.draft)
        c.changeSpeed("priority"); runCurrent(); assertEquals(1, api.changes.size)
        api.speed = ComposerSpeed(true, "priority"); c.refreshComposer(); runCurrent()
        assertEquals("priority", c.state.value.composer?.speed?.selectedTier); assertEquals(1, api.changes.size)
        assertNull(c.state.value.composerError); assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun lateSpeedCompletionCannotReplaceAnotherChatsComposerOrDraft() = runTest {
        val api = SpeedApi(); api.waitForWrite = CompletableDeferred()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "First", "chat-02" to "Second"))), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.changeSpeed("priority"); runCurrent()
        c.select("chat-02"); runCurrent(); val next = c.state.value.composer
        api.waitForWrite!!.complete(Unit); runCurrent()
        assertEquals("chat-02", c.state.value.selectedId); assertEquals("Second", c.state.value.draft)
        assertEquals(next, c.state.value.composer); assertFalse(c.state.value.settingsBusy)
        assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun aFullDraftOrAnswerReportsDictationCapacityWithoutSilentlyClipping() = runTest {
        for (questionTarget in listOf(false, true)) {
            val api = RecordedApi(); val original = "x".repeat(if (questionTarget) 4000 else 16000)
            val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to original))), backgroundScope, captureFactory = { FakePcmCapture(atLimit = true) }) { 1000 }
            runCurrent(); c.foreground(); runCurrent(); val question = c.state.value.questions!!.questions.single()
            if (questionTarget) { c.questionDraft(question.id, original); c.startQuestionDictation(question.id, question.turnId) } else c.startMainDictation()
            runCurrent(); c.finishRecordedDictation(); runCurrent()
            assertEquals("error", c.state.value.recordedDictation?.phase); assertTrue(c.state.value.recordedDictation!!.error!!.contains("limit"))
            assertEquals(original, if (questionTarget) c.state.value.questionDrafts[question.id] else c.state.value.draft)
            assertTrue(c.state.value.recordedDictation!!.canRetry); assertTrue(c.state.value.recordedDictation!!.canEditDraft)
            if (questionTarget) c.questionDraft(question.id, "Second\n\nShort") else c.draft("Short")
            c.retryRecordedDictation(); runCurrent(); assertEquals(1, api.transcriptions.size)
            assertEquals(if (questionTarget) "Second\n\nShort Recorded words" else "Short Recorded words", if (questionTarget) c.state.value.questionDrafts[question.id] else c.state.value.draft)
            assertNull(c.state.value.recordedDictation); assertTrue(api.sent.isEmpty()); assertTrue(api.answers.isEmpty()); c.background()
        }
    }
    @Test fun rapidCancelThenStartWaitsForPreviousCaptureToRelease() = runTest {
        val release = CompletableDeferred<Unit>(); var factories = 0
        val first = object : PcmCapture {
            override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording { onProgress(300, .2f); withContext(NonCancellable) { release.await() }; return PcmRecording.memory(ByteArray(9600)) }
            override fun finish() {}; override fun cancel() {}
        }
        val api = RecordedApi()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope, captureFactory = { factories++; if (factories == 1) first else FakePcmCapture() }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent(); c.cancelRecordedDictation(); c.startMainDictation(); runCurrent()
        try { assertEquals(1, factories) } finally { release.complete(Unit); runCurrent(); c.background(); runCurrent() }
        assertEquals(2, factories); assertTrue(api.transcriptions.isEmpty())
    }
    @Test fun recordedDictationFinishesOnceAndOnlyAppendsEditableText() = runTest {
        val api = RecordedApi(); val capture = FakePcmCapture()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Before"))), backgroundScope, captureFactory = { capture }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent()
        assertEquals("recording", c.state.value.recordedDictation?.phase); assertEquals(.25f, c.state.value.recordedDictation!!.level)
        assertTrue(api.transcriptions.isEmpty()); c.finishRecordedDictation(); c.finishRecordedDictation(); runCurrent()
        assertEquals(1, capture.finishes); assertEquals(1, api.transcriptions.size)
        assertEquals("Before Recorded words", c.state.value.draft); assertNull(c.state.value.recordedDictation); assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun speechPastOneMinuteKeepsItsMeasuredDurationWithoutStartingTranscription() = runTest {
        val stopped = CompletableDeferred<Unit>()
        val capture = object : PcmCapture {
            override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording {
                onProgress(65_000, .25f); stopped.await(); return PcmRecording.memory(ByteArray(16_000))
            }
            override fun finish() { stopped.complete(Unit) }
            override fun cancel() { stopped.cancel() }
        }
        val api = RecordedApi()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope, captureFactory = { capture }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent()
        assertEquals("recording", c.state.value.recordedDictation?.phase)
        assertEquals(65_000L, c.state.value.recordedDictation!!.durationMs)
        assertTrue(api.transcriptions.isEmpty()); c.background()
    }
    @Test fun completedCaptureRetainsAudioWithoutUploadingUntilExplicitFinish() = runTest {
        val api = RecordedApi(); val capture = FakePcmCapture(ByteArray(1_920_000), atLimit = true)
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope, captureFactory = { capture }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent()
        assertEquals("recorded", c.state.value.recordedDictation?.phase); assertEquals(60_000L, c.state.value.recordedDictation!!.durationMs); assertTrue(api.transcriptions.isEmpty())
        c.finishRecordedDictation(); runCurrent(); assertEquals(1_920_044, api.transcriptions.single().second.size); c.background()
    }
    @Test fun longRecordingRetriesOnlyTheFailedPartAndNeverInsertsOrSendsPartialText() = runTest {
        val ids = mutableListOf<String>(); var failSecond = true
        val api = object : RecordedApi() {
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                transcriptions += operationId to wav.copyOf()
                if (operationId !in ids) ids += operationId
                val index = ids.indexOf(operationId)
                if (index == 1 && failSecond) throw ApiFailure(503, "Synthetic second-part failure", true)
                return DictationResult(operationId, "Part${index + 1}")
            }
        }
        val pcm = ByteArray(4_000_000) { (it % 251).toByte() }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Before"))), backgroundScope, captureFactory = { FakePcmCapture(pcm, atLimit = true) }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent(); c.sendRecordedDictation(); runCurrent()
        assertEquals("Before", c.state.value.draft); assertTrue(api.sent.isEmpty())
        assertEquals("error", c.state.value.recordedDictation?.phase)
        assertTrue(c.state.value.recordedDictation!!.canRetry)
        failSecond = false; c.retryRecordedDictation(); runCurrent()
        assertEquals(listOf(ids[0], ids[1], ids[1], ids[2]), api.transcriptions.map { it.first })
        assertTrue(api.transcriptions.all { it.second.size in 8_044..1_920_044 })
        assertEquals("Before Part1 Part2 Part3", c.state.value.draft)
        assertTrue("Retry must clear the original Send intent", api.sent.isEmpty())
        assertNull(c.state.value.recordedDictation); c.background()
    }
    @Test fun cancellingMultipartTranscriptionDeletesItsFileAndRejectsLatePartialText() = runTest {
        val file = kotlin.io.path.createTempFile("dictation-test-", ".pcm").toFile().apply { writeBytes(ByteArray(4_000_000)) }
        val entered = CompletableDeferred<Unit>(); val reply = CompletableDeferred<Unit>(); val returned = CompletableDeferred<Unit>()
        val api = object : RecordedApi() {
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                transcriptions += operationId to wav
                if (transcriptions.size == 2) { entered.complete(Unit); withContext(NonCancellable) { reply.await() }; returned.complete(Unit) }
                return DictationResult(operationId, "Partial")
            }
        }
        val capture = object : PcmCapture {
            override suspend fun capture(onProgress: (Long, Float) -> Unit) = PcmRecording.file(file, 125_000, false)
            override fun finish() {}; override fun cancel() {}
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Before"))), backgroundScope, captureFactory = { capture }) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent(); c.sendRecordedDictation(); entered.await()
            c.cancelRecordedDictation(); assertFalse(file.exists()); reply.complete(Unit); returned.await(); runCurrent()
            assertEquals("Before", c.state.value.draft); assertTrue(api.sent.isEmpty()); assertEquals(2, api.transcriptions.size)
            assertNull(c.state.value.recordedDictation)
        } finally { reply.complete(Unit); c.background(); file.delete() }
    }
    @Test fun explicitRecordingArrowSendsOnceThroughTheOrdinaryQueuePath() = runTest {
        val api = RecordedApi(); val capture = FakePcmCapture()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Before"))), backgroundScope, captureFactory = { capture }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.model("model-b"); c.model("model-a"); c.startMainDictation(); runCurrent()
        c.sendRecordedDictation(); c.sendRecordedDictation(); runCurrent()
        assertEquals(1, capture.finishes); assertEquals(1, api.transcriptions.size)
        assertEquals(1, api.sent.size); assertEquals("Before Recorded words", api.sent.single().text)
        assertEquals("queue", api.sent.single().delivery); assertEquals("model-a", api.sent.single().model)
        assertEquals("medium", api.sent.single().effort); assertEquals("", c.state.value.draft); c.background()
    }
    @Test fun recordedSendIntentIsNotReplayedAfterFailureOrRetargeting() = runTest {
        val api = RecordedApi().apply { transcriptionFailure = true }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Before"))), backgroundScope, captureFactory = { FakePcmCapture(atLimit = true) }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent(); c.sendRecordedDictation(); runCurrent()
        assertEquals("error", c.state.value.recordedDictation?.phase); assertTrue(api.sent.isEmpty())
        api.transcriptionFailure = false; c.retryRecordedDictation(); runCurrent()
        assertEquals("Before Recorded words", c.state.value.draft); assertTrue(api.sent.isEmpty())
        val question = c.state.value.questions!!.questions.single()
        c.startQuestionDictation(question.id, question.turnId); runCurrent(); c.sendRecordedDictation(); runCurrent()
        assertTrue(api.sent.isEmpty()); assertTrue(api.answers.isEmpty()); c.cancelRecordedDictation(); c.background()
    }
    @Test fun transcriptionFailureRetainsAudioForAnExplicitExactRetry() = runTest {
        val api = RecordedApi().apply { transcriptionFailure = true }; val capture = FakePcmCapture(atLimit = true)
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep"))), backgroundScope, captureFactory = { capture }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent(); c.finishRecordedDictation(); runCurrent()
        assertEquals("error", c.state.value.recordedDictation?.phase); assertTrue(c.state.value.recordedDictation!!.canRetry); assertEquals("Keep", c.state.value.draft)
        c.background(); runCurrent(); assertTrue(c.state.value.recordedDictation!!.canRetry)
        advanceTimeBy(10_000); runCurrent(); assertEquals(1, api.transcriptions.size)
        c.foreground(); runCurrent()
        api.transcriptionFailure = false; c.retryRecordedDictation(); c.retryRecordedDictation(); runCurrent()
        assertEquals(2, api.transcriptions.size); assertEquals(api.transcriptions[0].first, api.transcriptions[1].first); assertArrayEquals(api.transcriptions[0].second, api.transcriptions[1].second)
        assertEquals("Keep Recorded words", c.state.value.draft); assertEquals(1, capture.starts); assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun cancelledOrRetargetedTranscriptionCannotInsertLateText() = runTest {
        for (action in listOf("cancel", "chat", "logout")) {
            val reply = CompletableDeferred<Unit>()
            val api = object : RecordedApi() { override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                transcriptions += operationId to wav; withContext(NonCancellable) { reply.await() }; return DictationResult(operationId, "Late text")
            } }
            val capture = FakePcmCapture(atLimit = true)
            val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Original", "chat-02" to "Other"))), backgroundScope, captureFactory = { capture }) { 1000 }
            runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent(); c.sendRecordedDictation(); runCurrent(); assertEquals(1, api.transcriptions.size)
            when (action) { "cancel" -> c.cancelRecordedDictation(); "chat" -> { c.select("chat-02"); c.select("chat-01") }; else -> c.logout() }
            runCurrent(); reply.complete(Unit); runCurrent(); assertNull(c.state.value.recordedDictation); assertFalse(c.state.value.draft.contains("Late text")); assertTrue(api.sent.isEmpty()); c.background()
        }
    }
    @Test fun backgroundingBeforeVoiceSendCompletesKeepsTheTranscriptAsDraft() = runTest {
        val reply = CompletableDeferred<Unit>()
        val api = object : RecordedApi() {
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                reply.await()
                return DictationResult(operationId, "Dictated text")
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope,
            captureFactory = { FakePcmCapture(atLimit = true) }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent(); c.sendRecordedDictation(); runCurrent()
        assertEquals("transcribing", c.state.value.recordedDictation?.phase)
        c.background(); reply.complete(Unit); runCurrent()
        assertEquals("Dictated text", c.state.value.draft); assertTrue(api.sent.isEmpty()); assertNull(c.state.value.recordedDictation)
    }
    @Test fun recordedQuestionAnswerPreservesChoiceAndRejectsAClosedOrChangedTarget() = runTest {
        val api = RecordedApi(); val captures = mutableListOf<FakePcmCapture>()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Main draft"))), backgroundScope, captureFactory = { FakePcmCapture(atLimit = true).also(captures::add) }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); val question = c.state.value.questions!!.questions.single()
        c.questionDraft(question.id, "Second\n\nExtra"); c.startQuestionDictation(question.id, question.turnId); runCurrent()
        c.background(); c.finishRecordedDictation(); runCurrent()
        assertEquals("Second\n\nExtra Recorded words", c.state.value.questionDrafts[question.id]); assertEquals("Main draft", c.state.value.draft); assertTrue(api.answers.isEmpty())
        c.foreground(); runCurrent()
        c.startQuestionDictation(question.id, question.turnId); runCurrent(); api.removed = true; c.refreshQuestions(); runCurrent(); c.finishRecordedDictation(); runCurrent()
        assertNull(c.state.value.recordedDictation); assertEquals(1, api.transcriptions.size); c.background()
    }
    @Test fun aStaleSkipCannotRetireAQuestionDuringRecordedDictation() = runTest {
        for (phase in listOf("starting", "recording", "finishing", "transcribing")) {
            val reply = CompletableDeferred<Unit>()
            val api = object : RecordedApi() {
                override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                    transcriptions += operationId to wav.copyOf(); reply.await()
                    return DictationResult(operationId, "Recorded words")
                }
            }
            val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Main draft")))
            val c = MobileController({ api }, store, backgroundScope, captureFactory = { FakePcmCapture() }) { 1000 }
            try {
                runCurrent(); c.foreground(); runCurrent()
                val question = c.state.value.questions!!.questions.single()
                c.openHistoryQuestion(question.id, question.turnId)
                c.questionDraft(question.id, "Second\n\nEditable answer")
                c.startQuestionDictation(question.id, question.turnId)
                if (phase != "starting") runCurrent()
                if (phase in listOf("finishing", "transcribing")) c.finishRecordedDictation()
                if (phase == "transcribing") runCurrent()
                assertEquals(phase, c.state.value.recordedDictation?.phase)
                assertFalse(c.skipQuestion(question.id)) // Callback retained before disabled UI recomposes.
                assertTrue("Skip must stay blocked during $phase", c.state.value.skippedQuestionIds.isEmpty())
                assertEquals(question.id, c.state.value.requestedQuestionId)
                assertEquals(phase, c.state.value.recordedDictation?.phase)
                if (phase == "starting") runCurrent()
                if (phase in listOf("starting", "recording")) c.finishRecordedDictation()
                runCurrent(); reply.complete(Unit); runCurrent()
                assertEquals("Second\n\nEditable answer Recorded words", c.state.value.questionDrafts[question.id])
                assertEquals(question.id, c.state.value.requestedQuestionId)
                assertTrue(api.answers.isEmpty()); assertTrue(api.sent.isEmpty())
                assertTrue(c.skipQuestion(question.id)) // Explicit Skip is available after review.
                assertTrue(question.id in c.state.value.skippedQuestionIds)
            } finally { reply.complete(Unit); c.background(); runCurrent() }
        }
    }
    @Test fun recordedCaptureIsExclusiveAndContinuesOnBackgroundWithoutUpload() = runTest {
        val api = RecordedApi(); val capture = FakePcmCapture()
        var factories = 0
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope, captureFactory = { factories++; capture }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); val question = c.state.value.questions!!.questions.single()
        c.startMainDictation(); runCurrent(); c.startQuestionDictation(question.id, question.turnId); runCurrent(); assertEquals(1, factories)
        c.background(); runCurrent(); assertEquals(0, capture.cancels); assertEquals("recording", c.state.value.recordedDictation?.phase); assertTrue(api.transcriptions.isEmpty())
        c.startMainDictation(); runCurrent(); assertEquals(1, factories)
        c.finishRecordedDictation(); runCurrent()
        assertEquals("Recorded words", c.state.value.draft); assertEquals(1, api.transcriptions.size)
        assertTrue(api.sent.isEmpty()); assertNull(c.state.value.recordedDictation)
    }
    @Test fun oldBackendCannotStartRecordedCapture() = runTest {
        val api = QuestionsApi(); var factories = 0
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope, captureFactory = { factories++; FakePcmCapture() }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent()
        assertEquals(0, factories)
        val unavailable = c.state.value.recordedDictation
        assertEquals("error", unavailable?.phase)
        assertEquals(DictationProblemKind.ProviderSetup, unavailable?.problem?.kind)
        c.background()
    }
    @Test fun pcmWavEncodingEnforcesDurationAndCanonicalLittleEndianHeader() {
        val pcm = ByteArray(8000) { (it % 251).toByte() }; val wav = pcmToWav(pcm)
        assertEquals(8044, wav.size); assertEquals("RIFF", String(wav.copyOfRange(0, 4), Charsets.US_ASCII)); assertEquals("WAVEfmt ", String(wav.copyOfRange(8, 16), Charsets.US_ASCII))
        val header = java.nio.ByteBuffer.wrap(wav).order(java.nio.ByteOrder.LITTLE_ENDIAN)
        assertEquals(8036, header.getInt(4)); assertEquals(16, header.getInt(16)); assertEquals(1, header.getShort(20).toInt()); assertEquals(1, header.getShort(22).toInt())
        assertEquals(16000, header.getInt(24)); assertEquals(32000, header.getInt(28)); assertEquals(2, header.getShort(32).toInt()); assertEquals(16, header.getShort(34).toInt()); assertEquals(8000, header.getInt(40))
        assertArrayEquals(pcm, wav.copyOfRange(44, wav.size))
        for (size in listOf(0, 7998, 8001, 1_920_002)) assertTrue(runCatching { pcmToWav(ByteArray(size)) }.isFailure)
    }
    @Test fun upgradingLegacyActivityCacheFetchesNewProjectionWithoutLosingOfflineSnapshots() = runTest {
        var now = 1000L
        fun legacySnapshot(id: String) = WireJson.decodeFromString<ActivitySnapshot>("""{"page":{"schemaVersion":1,"threadId":"$id","turnId":"$id-turn","phase":"running","items":[{"id":"old-tool","kind":"tool","title":"Terminal","text":"Saved preview","status":"running","truncated":false}],"truncated":false,"revision":"source-$id","observedAt":1000},"storedAt":1000}""")
        val requests = mutableListOf<Pair<String, String?>>()
        var offline = true
        var unsolicitedNotModified = false
        val api = object : LiveActivityApi() {
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                requests += id to revision
                if (offline) throw ApiFailure(503, "Offline", true)
                if (unsolicitedNotModified || revision == "source-$id") return Reply(notModified = true)
                return Reply(super.activity(token, id, revision).body!!.copy(revision = "source-$id"))
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            drafts = mapOf("chat-01" to "Keep my draft"), snapshots = mapOf("chat-01" to Snapshot(sampleHistory(), 1000)),
            activities = mapOf("chat-01" to legacySnapshot("chat-01"), "chat-02" to legacySnapshot("chat-02"))))
        val initial = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        assertEquals("Saved preview", initial.state.value.activity!!.items.single().text); assertNull(initial.state.value.activity!!.progress)
        initial.foreground(); runCurrent(); assertFalse(initial.state.value.activityCurrent)
        assertEquals("Saved preview", initial.state.value.activity!!.items.single().text); assertEquals("Keep my draft", initial.state.value.draft)
        offline = false; unsolicitedNotModified = true; initial.refreshActivity(); runCurrent()
        assertFalse(initial.state.value.activityCurrent); assertEquals("Saved preview", initial.state.value.activity!!.items.single().text)
        initial.background(); advanceTimeBy(121); runCurrent()
        unsolicitedNotModified = false; requests.clear()
        val upgraded = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); upgraded.foreground(); runCurrent()
        assertEquals(listOf("chat-01" to null), requests)
        assertEquals(api.headline, upgraded.state.value.activity!!.progress!!.text)
        assertEquals("chat-01-child-1", upgraded.state.value.activity!!.participants.single().agent.id)
        assertEquals("Keep my draft", upgraded.state.value.draft); assertEquals(10, upgraded.state.value.history!!.turns.size)
        val writesBeforeNotModified = store.writes
        upgraded.refreshActivity(); runCurrent(); assertEquals("chat-01" to "source-chat-01", requests.last())
        assertEquals(writesBeforeNotModified, store.writes)
        assertEquals(api.headline, upgraded.state.value.activity!!.progress!!.text)
        upgraded.select("chat-02"); runCurrent(); assertEquals("chat-02" to null, requests.last())
        assertEquals("chat-02-child-1", upgraded.state.value.activity!!.participants.single().agent.id)
        upgraded.select("chat-01"); runCurrent(); upgraded.background(); advanceTimeBy(121); runCurrent(); requests.clear()
        val current = MobileController({ api }, store, backgroundScope) { now }; runCurrent(); current.foreground(); runCurrent()
        assertEquals(listOf("chat-01" to "source-chat-01"), requests)
        assertTrue(current.state.value.activityCurrent); assertEquals(api.headline, current.state.value.activity!!.progress!!.text)
        assertEquals("chat-01-child-1", current.state.value.activity!!.participants.single().agent.id)
        now += 23 * 60 * 60 * 1000
        val writesBeforeCheckpoint = store.writes
        current.refreshActivity(); runCurrent()
        assertEquals(writesBeforeCheckpoint + 1, store.writes)
        assertEquals(now, store.value.activities.getValue("chat-01").storedAt)
        current.refreshActivity(); runCurrent()
        assertEquals(writesBeforeCheckpoint + 1, store.writes)
        current.background()
        now += 2 * 60 * 60 * 1000
        val bounded = boundSavedState(store.value, now)
        val restarted = MobileController({ api }, MemoryStore(bounded), backgroundScope) { now }
        runCurrent()
        assertEquals(api.headline, restarted.state.value.activity?.progress?.text)
        assertFalse(restarted.state.value.activityCurrent)
    }
    @Test fun stoppingRefreshesTheSharedQueueWithoutMutatingItsRows() = runTest {
        val api = QueueApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        val rows = c.state.value.queue!!.items
        val reads = api.queueReads.size
        c.stop(); runCurrent()
        assertTrue(api.queueReads.size > reads); assertTrue(api.mutations.isEmpty())
        assertEquals(rows, c.state.value.queue!!.items)
        assertEquals("codex", c.state.value.queue!!.source); c.background()
    }
    @Test fun aFullMobileQueueIsConfirmedRejectionAndKeepsAnEditableDraft() = runTest {
        val api = object : QueueApi() { override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult = throw ApiFailure(409, "Mobile queue full", code = "queue_full") }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.draft("Keep this queued draft"); c.send(); runCurrent()
        assertFalse(c.state.value.commandUncertain); assertFalse(c.state.value.pendingSend); assertTrue(store.value.pendingCommands.isEmpty())
        assertEquals("Keep this queued draft", c.state.value.draft); c.draft("Shorter draft"); assertEquals("Shorter draft", c.state.value.draft); c.background()
    }
    @Test fun newMessagesQueueByDefaultAndSendNowIsExplicitWhileLegacyRetryBytesStayIdentical() = runTest {
        val api = QueueApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.draft("Queue me"); c.send(); runCurrent()
        assertEquals("queue", api.sent.single().delivery); assertEquals("Queue me", c.state.value.queue!!.items.last().message.text); assertEquals("", c.state.value.draft)
        c.draft("Explicit immediate"); c.sendNow(); runCurrent(); assertEquals("now", api.sent.last().delivery); assertEquals(3, api.rows.size); c.background()
        val legacy = MessageRequest("legacy-receipt", "Old pending", mode = "plan"); val bytes = WireJson.encodeToString(legacy)
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to legacy.text), pendingCommands = mapOf("chat-01" to PendingCommand(legacy.operationId, "send", legacy))))
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent(); restored.send(); runCurrent()
        assertEquals(bytes, WireJson.encodeToString(api.sent.last())); assertNull(api.sent.last().delivery); restored.background()
    }
    @Test fun queueEditMoveAndRemovalKeepMessageOptionsAndRequireReviewOfUncertainRows() = runTest {
        val api = QueueApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.editQueued("q-one", "Edited text"); runCurrent()
        assertEquals("Edited text", c.state.value.queue!!.items.first().message.text)
        assertEquals(listOf("file-one"), c.state.value.queue!!.items.first().message.attachmentIds); assertEquals(listOf("plugin-a"), c.state.value.queue!!.items.first().message.pluginIds)
        c.moveQueued("q-one", 1); runCurrent(); assertEquals(listOf("q-two", "q-one"), c.state.value.queue!!.items.map { it.id })
        api.rows = api.rows.map { if (it.id == "q-one") it.copy(state = "uncertain") else it }; api.revision++; c.refreshQueue(); runCurrent()
        val count = api.mutations.size; c.removeQueued("q-one"); c.editQueued("q-one", "No resend"); runCurrent(); assertEquals(count, api.mutations.size)
        c.removeQueuedAfterReview("q-one"); runCurrent(); assertEquals(listOf("q-two"), c.state.value.queue!!.items.map { it.id }); assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun mainComposerQueueEditCancelPreservesIndependentDraftFilesAndSelections() = runTest {
        val api = QueueApi(); val originalRows = api.rows
        val file = Attachment("draft-file", "draft.txt", "text/plain", 1, Long.MAX_VALUE)
        val selection = ComposerSelection("model-b", "low", pluginIds = listOf("plugin-a"))
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            drafts = mapOf("chat-01" to "Independent draft"), attachments = mapOf("chat-01" to listOf(file)), composerSelections = mapOf("chat-01" to selection)))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.beginQueueEdit("q-one"); assertEquals(originalRows.first(), c.state.value.queueEdit!!.item)
        assertEquals("First queued", c.state.value.queueEdit!!.text); assertEquals("Independent draft", c.state.value.draft)
        c.queueEditText("Unsubmitted edit"); c.draft("Wrong target"); c.model("model-a"); c.togglePlugin("plugin-a"); c.removeAttachment(file.id)
        c.send(); c.sendNow(); c.removeQueued("q-two"); c.moveQueued("q-one", 1); c.refreshComposer(); runCurrent()
        assertTrue(api.sent.isEmpty()); assertTrue(api.mutations.isEmpty()); assertEquals(originalRows, api.rows)
        c.cancelQueueEdit(); assertNull(c.state.value.queueEdit); assertEquals("Independent draft", c.state.value.draft)
        assertEquals("model-b", c.state.value.selectedModel); assertEquals("low", c.state.value.selectedEffort)
        assertEquals(listOf("plugin-a"), c.state.value.selectedPluginIds); assertEquals(listOf(file.id), c.state.value.attachments.map { it.id })
        advanceTimeBy(150); runCurrent(); assertEquals("Independent draft", store.value.drafts["chat-01"])
        assertEquals(listOf(file), store.value.attachments["chat-01"]); assertEquals(selection, store.value.composerSelections["chat-01"])
        c.beginQueueEdit("q-one"); c.queueEditText("Ephemeral unsaved edit"); c.background(); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent()
        assertNull(restored.state.value.queueEdit); assertEquals("Independent draft", restored.state.value.draft)
        assertEquals(listOf(file.id), restored.state.value.attachments.map { it.id }); restored.background()
    }
    @Test fun mainComposerQueueSaveChangesOnlyExactRowTextAndReturnsToIndependentDraft() = runTest {
        val api = QueueApi(); val original = api.rows.first(); val neighbor = api.rows.last()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Independent draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.beginQueueEdit(original.id); val revision = c.state.value.queueEdit!!.revision
        c.queueEditText("Edited through composer"); assertTrue(c.state.value.queueEditCanSave); c.saveQueueEdit(); c.saveQueueEdit(); runCurrent()
        val request = api.mutations.single(); assertEquals("edit", request.action); assertEquals(original.id, request.itemId)
        assertEquals(revision, request.expectedRevision); assertEquals("Edited through composer", request.text)
        assertEquals(original.copy(message = original.message.copy(text = request.text!!)), api.rows.first()); assertEquals(neighbor, api.rows.last())
        assertNull(c.state.value.queueEdit); assertEquals("Independent draft", c.state.value.draft)
        assertTrue(api.sent.isEmpty()); assertTrue(store.value.pendingQueueMutations.isEmpty()); c.background()
    }
    @Test fun queueEditorFollowsUnchangedSecondMessageAcrossPollsAndSavesOnlyOnTap() = runTest {
        val api = QueueApi()
        val original = api.rows.last()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            drafts = mapOf("chat-01" to "Independent draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.beginQueueEdit(original.id)
        val editor = c.state.value.queueEdit!!
        c.queueEditText("Revised second message")
        // An unrelated revision can arrive while the row is still in the same position.
        api.revision++
        advanceTimeBy(5000); runCurrent() // The initial poll starts before the first queue response.
        assertEquals("queue-2", c.state.value.queue?.revision)
        assertNull(c.state.value.queueEditError)
        assertTrue(c.state.value.queueEditCanSave)
        // Desktop then consumes the first message and changes send-now availability.
        api.rows = listOf(original.copy(canSendNow = true))
        api.revision++
        advanceTimeBy(1000); runCurrent()
        val refreshed = c.state.value
        assertEquals("queue-3", refreshed.queueEdit?.revision)
        assertEquals(editor.contextId, refreshed.queueEdit?.contextId)
        assertEquals("Revised second message", refreshed.queueEdit?.text)
        assertTrue(refreshed.queueEditCanSave)
        assertTrue(api.mutations.isEmpty())
        c.saveQueueEdit(); c.saveQueueEdit(); runCurrent()
        val edit = api.mutations.single()
        assertEquals("edit", edit.action)
        assertEquals(original.id, edit.itemId)
        assertEquals("queue-3", edit.expectedRevision)
        assertEquals("Revised second message", api.rows.single().message.text)
        assertNull(c.state.value.queueEdit)
        assertEquals("Independent draft", c.state.value.draft)
        assertTrue(api.sent.isEmpty()); assertTrue(store.value.pendingQueueMutations.isEmpty())
        c.background()
    }

    @Test fun queueEditorRequiresAnotherTapAfterARevisionConflictEvenIfTheRowIsUnchanged() = runTest {
        val api = QueueApi()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.beginQueueEdit("q-two"); c.queueEditText("Keep this edit")
        api.conflict = true
        c.saveQueueEdit(); runCurrent()
        val refused = api.mutations.single()
        assertEquals("queue-1", refused.expectedRevision)
        assertTrue(store.value.pendingQueueMutations.isEmpty())
        assertEquals("Keep this edit", c.state.value.queueEdit?.text)
        assertEquals("queue-2", c.state.value.queue?.revision)
        assertTrue(c.state.value.queueEdit!!.saveConflict)
        assertTrue(c.state.value.queueEditCanSave)
        api.conflict = false
        c.saveQueueEdit(); runCurrent()
        assertEquals(2, api.mutations.size)
        assertNotEquals(refused.operationId, api.mutations.last().operationId)
        assertEquals("queue-2", api.mutations.last().expectedRevision)
        assertEquals("Keep this edit", api.rows.last().message.text)
        assertNull(c.state.value.queueEdit)
        assertTrue(api.sent.isEmpty())
        c.background()
    }

    @Test fun queueEditorCanSaveAfterPendingRequestIsExplicitlyRefusedOnANewerPage() = runTest {
        for (targetLeft in listOf(false, true)) {
            val api = object : QueueApi() {
                override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
                    if (mutations.isEmpty()) {
                        mutations += mutation
                        throw ApiFailure(0, "Connection lost", true)
                    }
                    return super.changeQueue(token, id, mutation)
                }
            }
            val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
            val c = MobileController({ api }, store, backgroundScope) { 1000 }
            runCurrent(); c.foreground(); runCurrent()
            val original = api.rows.last()
            c.beginQueueEdit(original.id); c.queueEditText("Keep my change"); c.saveQueueEdit(); runCurrent()
            val pending = api.mutations.single()
            assertTrue(c.state.value.pendingQueueMutation)
            api.rows = if (targetLeft) api.rows.dropLast(1) else listOf(original)
            api.revision++; c.refreshQueue(); runCurrent()
            assertEquals("queue-2", c.state.value.queue?.revision)
            assertEquals("queue-1", c.state.value.queueEdit?.revision)
            assertFalse(c.state.value.queueEditCanSave)
            assertEquals(1, api.mutations.size)
            if (targetLeft) {
                // Reappearance after an observed removal must not transfer an old edit.
                api.rows = listOf(original)
                api.revision++; c.refreshQueue(); runCurrent()
            }
            c.retryQueueMutation(); runCurrent()
            assertEquals(listOf(pending, pending), api.mutations)
            assertFalse(c.state.value.pendingQueueMutation)
            assertEquals("Keep my change", c.state.value.queueEdit?.text)
            assertEquals(!targetLeft, c.state.value.queueEditCanSave)
            c.saveQueueEdit(); runCurrent()
            if (targetLeft) {
                assertEquals(2, api.mutations.size)
                assertEquals(original, api.rows.single())
            } else {
                assertEquals(3, api.mutations.size)
                assertNotEquals(pending.operationId, api.mutations.last().operationId)
                assertEquals("queue-2", api.mutations.last().expectedRevision)
                assertNull(c.state.value.queueEdit)
            }
            assertTrue(api.sent.isEmpty())
            c.background()
        }
    }

    @Test fun queueEditorKeepsTextButNeverOverwritesChangedRemovedOrDispatchingRows() = runTest {
        for (change in listOf("changed", "removed", "dispatching", "replaced", "files", "previews", "settings", "read-only")) {
            val api = QueueApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Original"))), backgroundScope) { 1000 }
            runCurrent(); c.foreground(); runCurrent(); c.beginQueueEdit("q-one"); c.queueEditText("Keep edited text")
            api.rows = when (change) {
                "removed" -> api.rows.drop(1)
                "dispatching" -> api.rows.map { if (it.id == "q-one") it.copy(state = "dispatching") else it }
                "replaced" -> api.rows.map { it.copy(message = it.message.copy(operationId = "new-${it.id}")) }
                "files" -> api.rows.map { it.copy(attachments = emptyList()) }
                "previews" -> api.rows.map { it.copy(previewAttachments = listOf(QueuePreviewAttachment("new.png", "image"))) }
                "settings" -> api.rows.map { it.copy(message = it.message.copy(model = "model-b")) }
                "read-only" -> api.rows.map { it.copy(editable = false) }
                else -> api.rows.map { if (it.id == "q-one") it.copy(message = it.message.copy(text = "Changed on PC")) else it }
            }; api.revision++; c.refreshQueue(); runCurrent()
            assertEquals("Keep edited text", c.state.value.queueEdit!!.text); assertFalse(c.state.value.queueEditCanSave); assertNotNull(c.state.value.queueEditError)
            val expected = when (change) {
                "removed" -> R.string.failure_queue_edit_gone
                "dispatching", "read-only" -> R.string.failure_queue_edit_locked
                else -> R.string.failure_queue_edit_changed
            }
            assertEquals(expected, failureResource(c.state.value.queueEditError!!))
            c.saveQueueEdit(); runCurrent(); assertTrue(api.mutations.isEmpty()); assertTrue(api.sent.isEmpty()); assertEquals("Original", c.state.value.draft)
            c.cancelQueueEdit(); if (change == "changed") { c.beginQueueEdit("q-one"); assertEquals("Changed on PC", c.state.value.queueEdit!!.text); assertTrue(c.state.value.queueEditCanSave) }
            c.background()
        }
    }
    @Test fun lostQueuedEditAckKeepsExactPendingReceiptEvenAfterCancelAndRecreation() = runTest {
        for (cancelBeforeRetry in listOf(false, true)) {
            val api = QueueApi(); api.loseMutationReply = true
            val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Independent draft")))
            val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
            c.beginQueueEdit("q-one"); c.queueEditText("Edited once"); c.saveQueueEdit(); runCurrent()
            assertTrue(c.state.value.pendingQueueMutation); assertNotNull(c.state.value.queueEdit); assertFalse(c.state.value.queueEditCanSave)
            c.queueEditText("Must not replace pending payload"); c.saveQueueEdit(); assertEquals("Edited once", c.state.value.queueEdit!!.text)
            val retrying = if (cancelBeforeRetry) {
                c.cancelQueueEdit(); assertNull(c.state.value.queueEdit); assertTrue(c.state.value.pendingQueueMutation)
                c.background(); advanceTimeBy(150); runCurrent()
                MobileController({ api }, store, backgroundScope) { 1000 }.also { runCurrent(); it.foreground(); runCurrent(); assertNull(it.state.value.queueEdit) }
            } else c
            assertEquals(1, api.mutations.size); retrying.retryQueueMutation(); runCurrent()
            assertEquals(2, api.mutations.size); assertEquals(api.mutations[0], api.mutations[1]); assertNull(retrying.state.value.queueEdit)
            assertFalse(retrying.state.value.pendingQueueMutation); assertEquals("Independent draft", retrying.state.value.draft)
            assertEquals("Edited once", api.rows.first().message.text); assertTrue(api.sent.isEmpty()); retrying.background()
        }
    }
    @Test fun queuedEditorDictationTargetsOnlyThatEditorAndRejectsOldPermissionContext() = runTest {
        val api = object : QueueApi() {
            var transcriptions = 0
            override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(dictation = true))
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult { transcriptions++; return DictationResult(operationId, "Recorded queue words") }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Independent draft"))), backgroundScope, captureFactory = { FakePcmCapture(atLimit = true) }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.beginQueueEdit("q-one"); val first = c.state.value.queueEdit!!
        c.startMainDictation(); runCurrent(); assertEquals(first.itemId, c.state.value.recordedDictation!!.target.queueItemId)
        assertEquals(first.contextId, c.state.value.recordedDictation!!.target.queueEditContextId); c.finishRecordedDictation(); runCurrent()
        assertEquals("First queued Recorded queue words", c.state.value.queueEdit!!.text); assertEquals("Independent draft", c.state.value.draft)
        assertEquals(1, api.transcriptions); assertTrue(api.sent.isEmpty()); assertTrue(api.mutations.isEmpty())
        c.cancelQueueEdit(); c.beginQueueEdit("q-one"); assertNotEquals(first.contextId, c.state.value.queueEdit!!.contextId)
        c.recordedDictationError("Old permission result", queueItemId = first.itemId, queueEditContextId = first.contextId)
        assertNull(c.state.value.recordedDictation); assertEquals("First queued", c.state.value.queueEdit!!.text)
        c.cancelQueueEdit(); c.beginQueueEdit("q-two"); c.queueEditText(""); assertFalse(c.state.value.queueEditCanSave)
        c.startMainDictation(); runCurrent(); c.finishRecordedDictation(); runCurrent()
        assertEquals("Recorded queue words", c.state.value.queueEdit!!.text); assertTrue(c.state.value.queueEditCanSave)
        assertEquals("Independent draft", c.state.value.draft); c.background()
    }
    @Test fun lateQueuedDictationSurvivesBackgroundAndCannotEscapeItsEditor() = runTest {
        for (transition in listOf("cancel", "reopen", "select", "background", "read-failure", "logout", "changed", "revision-only")) {
            val reply = CompletableDeferred<Unit>()
            var queueOffline = false
            val api = object : QueueApi() {
                override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(dictation = true))
                override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult { withContext(NonCancellable) { reply.await() }; return DictationResult(operationId, "Late transcript") }
                override suspend fun queue(token: String, id: String, revision: String?): Reply<QueuePage> {
                    if (queueOffline) throw ApiFailure(503, "Queue temporarily unavailable", true)
                    return super.queue(token, id, revision)
                }
            }
            val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Original", "chat-02" to "Other draft")))
            val c = MobileController({ api }, store, backgroundScope, captureFactory = { FakePcmCapture(atLimit = true) }) { 1000 }
            runCurrent(); c.foreground(); runCurrent(); c.beginQueueEdit("q-one"); c.startMainDictation(); runCurrent(); c.finishRecordedDictation(); runCurrent()
            assertEquals("transcribing", c.state.value.recordedDictation!!.phase)
            when (transition) {
                "cancel" -> c.cancelQueueEdit()
                "reopen" -> { c.cancelQueueEdit(); c.beginQueueEdit("q-one") }
                "select" -> c.select("chat-02")
                "background" -> c.background()
                "read-failure" -> { queueOffline = true; c.refreshQueue() }
                "logout" -> c.logout()
                "changed" -> {
                    api.rows = api.rows.map { if (it.id == "q-one") it.copy(message = it.message.copy(text = "Edited elsewhere")) else it }
                    api.revision++; c.refreshQueue()
                }
                "revision-only" -> { api.revision++; c.refreshQueue() }
            }; runCurrent(); reply.complete(Unit); runCurrent()
            assertNull(c.state.value.recordedDictation)
            if (transition in setOf("background", "read-failure", "revision-only")) assertEquals("First queued Late transcript", c.state.value.queueEdit?.text)
            else assertFalse(c.state.value.queueEdit?.text?.contains("Late transcript") == true)
            assertEquals(when (transition) { "select" -> "Other draft"; "logout" -> ""; else -> "Original" }, c.state.value.draft)
            assertTrue(api.mutations.isEmpty()); assertTrue(api.sent.isEmpty()); c.background()
        }
    }
    @Test fun lostQueueMutationReplyRestoresExactReceiptWithoutAutomaticReplay() = runTest {
        val api = QueueApi(); api.loseMutationReply = true
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.editQueued("q-one", "Edited once"); runCurrent()
        assertTrue(c.state.value.pendingQueueMutation); assertEquals(1, api.mutations.size); c.background(); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent(); assertEquals(1, api.mutations.size)
        restored.retryQueueMutation(); runCurrent(); assertEquals(2, api.mutations.size); assertEquals(api.mutations[0], api.mutations[1])
        assertFalse(restored.state.value.pendingQueueMutation); assertTrue(store.value.pendingQueueMutations.isEmpty()); assertEquals("Edited once", restored.state.value.queue!!.items.first().message.text); restored.background()
    }
    @Test fun queueConflictRefreshesWithoutNewMutationAndLateReadsCannotCrossChats() = runTest {
        val api = object : QueueApi() {
            var slow = false
            override suspend fun queue(token: String, id: String, revision: String?): Reply<QueuePage> {
                if (slow && id == "chat-01") withContext(NonCancellable) { delay(150) }
                return super.queue(token, id, revision)
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); api.conflict = true; c.removeQueued("q-one"); runCurrent()
        assertEquals(1, api.mutations.size); assertFalse(c.state.value.pendingQueueMutation); assertNotNull(c.state.value.queueMutationError)
        assertEquals("queue-2", c.state.value.queue!!.revision); api.slow = true; c.refreshQueue(); runCurrent(); c.select("chat-02"); runCurrent(); advanceTimeBy(200); runCurrent()
        assertEquals("chat-02", c.state.value.queue!!.threadId); c.background(); val count = api.queueReads.size; advanceTimeBy(10_000); runCurrent(); assertEquals(count, api.queueReads.size)
    }
    @Test fun queuedSendPluginRefusalRefreshesFailedRowAndUnblocksExplicitRemovalWithoutReplayingReceipt() = runTest {
        val api = PredispatchQueueApi(503, "plugin_catalog_unavailable")
        val original = api.rows.first(); val neighbor = api.rows.last()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Independent draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val initialReads = api.queueReads.size
        c.sendQueuedNow(original.id); runCurrent()
        assertFalse(c.state.value.pendingQueueMutation); assertFalse(c.state.value.queueMutationUncertain)
        assertTrue(store.value.pendingQueueMutations.isEmpty()); assertTrue(c.state.value.queueCurrent)
        assertTrue(api.queueReads.size > initialReads); assertEquals("failed", c.state.value.queue!!.items.first().state)
        assertEquals(original.message, c.state.value.queue!!.items.first().message)
        assertEquals(original.attachments, c.state.value.queue!!.items.first().attachments)
        assertEquals(neighbor, c.state.value.queue!!.items.last()); assertEquals("Independent draft", c.state.value.draft)
        assertTrue(c.state.value.queueMutationError!!.contains("plugin_catalog_unavailable"))
        c.retryQueueMutation(); advanceTimeBy(5001); runCurrent()
        assertEquals(1, api.mutations.size); assertTrue(api.sent.isEmpty())
        c.removeQueued(original.id); runCurrent()
        assertEquals(listOf("send_now", "remove"), api.mutations.map { it.action })
        assertEquals(listOf(neighbor), api.rows); assertEquals("Independent draft", c.state.value.draft); c.background()
    }
    @Test fun queuedSendSettingsConflictStaysConfirmedRefusalAcrossRecreationWithoutAutomaticRedispatch() = runTest {
        val api = PredispatchQueueApi(409, "composer_settings_conflict")
        val original = api.rows.first(); val neighbor = api.rows.last()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep draft and queue")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.sendQueuedNow(original.id); runCurrent()
        assertFalse(c.state.value.queueMutationUncertain); assertFalse(c.state.value.pendingQueueMutation)
        assertTrue(store.value.pendingQueueMutations.isEmpty()); assertTrue(c.state.value.queueCurrent)
        assertEquals("failed", c.state.value.queue!!.items.first().state)
        assertEquals(original.message, c.state.value.queue!!.items.first().message)
        assertEquals(original.attachments, c.state.value.queue!!.items.first().attachments)
        assertEquals(neighbor, c.state.value.queue!!.items.last()); assertNotNull(c.state.value.queueMutationError)
        c.background(); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent()
        restored.retryQueueMutation(); advanceTimeBy(5001); runCurrent()
        assertEquals(1, api.mutations.size); assertTrue(api.sent.isEmpty())
        assertFalse(restored.state.value.pendingQueueMutation); assertFalse(restored.state.value.queueMutationUncertain)
        assertEquals("Keep draft and queue", restored.state.value.draft)
        restored.removeQueued(original.id); runCurrent()
        assertEquals(listOf("send_now", "remove"), api.mutations.map { it.action })
        assertEquals(listOf(neighbor), api.rows); assertEquals("Keep draft and queue", restored.state.value.draft); restored.background()
    }
    @Test fun provenQueueStorageRefusalKeepsTheOriginalAndAllowsANewIntentAcrossRecreation() = runTest {
        val api = object : QueueApi() {
            var storageUnavailable = true
            val refusals = mutableMapOf<String, ApiFailure>()
            init { rows = rows.map { it.copy(canSendNow = true, editable = true) } }
            override suspend fun queue(token: String, id: String, revision: String?) = Reply(page(id).copy(source = "codex"))
            override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
                if (mutation.action != "send_now") return super.changeQueue(token, id, mutation)
                mutations += mutation
                refusals[mutation.operationId]?.let { throw it }
                if (storageUnavailable) {
                    val refusal = ApiFailure(503, "Synthetic queue storage refusal before any native claim", true, "queue_storage_unavailable")
                    refusals[mutation.operationId] = refusal; throw refusal
                }
                val item = rows.single { it.id == mutation.itemId }
                sent += item.message; rows = rows.filterNot { it.id == item.id }; revision++
                return page(id).copy(source = "codex")
            }
        }
        val original = api.rows.first(); val neighbor = api.rows.last()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep the independent draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.sendQueuedNow(original.id); runCurrent()
        assertFalse("A proven unsent storage refusal must not retain an unretryable cached queue intent", c.state.value.pendingQueueMutation)
        assertFalse(c.state.value.queueMutationUncertain); assertTrue(store.value.pendingQueueMutations.isEmpty())
        assertTrue(c.state.value.queueCurrent); assertEquals(listOf(original, neighbor), c.state.value.queue!!.items)
        assertEquals("Keep the independent draft", c.state.value.draft); assertTrue(api.sent.isEmpty())
        c.retryQueueMutation(); advanceTimeBy(5001); runCurrent(); assertEquals(1, api.mutations.size)
        c.background(); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent()
        assertEquals(1, api.mutations.size); assertFalse(restored.state.value.pendingQueueMutation)
        assertEquals(listOf(original, neighbor), restored.state.value.queue!!.items)
        api.storageUnavailable = false; restored.sendQueuedNow(original.id); runCurrent()
        assertEquals(2, api.mutations.size); assertNotEquals(api.mutations[0].operationId, api.mutations[1].operationId)
        assertEquals(listOf(original.message), api.sent); assertEquals(listOf(neighbor), restored.state.value.queue!!.items)
        assertFalse(restored.state.value.pendingQueueMutation); assertEquals("Keep the independent draft", restored.state.value.draft)
        restored.background()
    }
    @Test fun unavailableQueuePreservesDraftUntilExplicitImmediateSend() = runTest {
        val api = object : ComposerApi() { override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(messageQueue = false)) }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.draft("Wait for queue support"); c.send(); runCurrent()
        assertTrue(api.sent.isEmpty()); assertEquals("Wait for queue support", c.state.value.draft); assertNotNull(c.state.value.composerError)
        c.sendNow(); runCurrent(); assertEquals("now", api.sent.single().delivery); c.background()
    }
    @Test fun skippedQuestionStaysHiddenAfterRefreshRestoreAndIsScopedToItsTurnAndAccount() = runTest {
        val api = object : QuestionsApi() {
            var turn = "turn-one"
            override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
                val page = super.questions(token, id, revision).body!!
                return Reply(page.copy(questions = page.questions.map { it.copy(turnId = turn) }))
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Main draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val question = c.state.value.questions!!.questions.single(); c.skipQuestion(question.id); c.refreshQuestions(); runCurrent()
        assertTrue(question.id in c.state.value.skippedQuestionIds); assertEquals("Main draft", c.state.value.draft); assertTrue(api.answers.isEmpty())
        c.background(); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent()
        assertTrue(question.id in restored.state.value.skippedQuestionIds)
        api.turn = "turn-new"; restored.refreshQuestions(); runCurrent(); assertFalse(question.id in restored.state.value.skippedQuestionIds)
        restored.logout(); runCurrent(); assertTrue(store.value.skippedQuestions.isEmpty()); assertTrue(restored.state.value.skippedQuestionIds.isEmpty())
    }
    @Test fun explicitHistoryTapReopensOnlyTheExactSkippedQuestionWithoutSending() = runTest {
        val api = QuestionsApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Main draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val question = c.state.value.questions!!.questions.single()
        c.questionDraft(question.id, "Keep this answer"); c.skipQuestion(question.id)
        c.openHistoryQuestion(question.id, "another-turn"); assertNull(c.state.value.requestedQuestionId)
        c.openHistoryQuestion(question.id, question.turnId)
        assertEquals(question.id, c.state.value.requestedQuestionId); assertFalse(question.id in c.state.value.skippedQuestionIds)
        assertEquals("Keep this answer", c.state.value.questionDrafts[question.id]); assertEquals("Main draft", c.state.value.draft)
        c.closeQuestion(); assertNull(c.state.value.requestedQuestionId)
        api.removed = true; c.refreshQuestions(); runCurrent(); c.openHistoryQuestion(question.id, question.turnId)
        assertNull(c.state.value.requestedQuestionId); assertTrue(api.answers.isEmpty()); assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun questionDictationAppendsToTheSelectedAnswerWithoutSendingOrChangingMainDraft() = runTest {
        val api = QuestionsApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Main draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val question = c.state.value.questions!!.questions.single(); c.questionDraft(question.id, "First\n\nExisting answer")
        c.questionDictating(question.id, true); c.questionDictationPreview(question.id, "partial")
        assertEquals(question.id, c.state.value.questionDictatingId); assertEquals("partial", c.state.value.questionDictationPreview)
        assertEquals("First\n\nExisting answer", c.state.value.questionDrafts[question.id])
        c.networkAvailable(); runCurrent(); c.questionDictating(question.id, false); c.appendQuestionDictation(question.id, "recognized answer")
        assertEquals("First\n\nExisting answer recognized answer", c.state.value.questionDrafts[question.id])
        assertEquals("Main draft", c.state.value.draft); assertTrue(api.answers.isEmpty()); assertTrue(api.sent.isEmpty()); assertNull(c.state.value.questionDictatingId)
        advanceTimeBy(150); runCurrent(); assertEquals(c.state.value.questionDrafts[question.id], store.value.questionDrafts["chat-01"]!![question.id]); c.background()
    }
    @Test fun canceledSkippedAnsweredAndBackgroundQuestionDictationRejectsLateTranscripts() = runTest {
        val api = QuestionsApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); val question = c.state.value.questions!!.questions.single()
        c.questionDraft(question.id, "Kept"); c.questionDictating(question.id, true); c.cancelQuestionDictation(question.id); c.appendQuestionDictation(question.id, "late cancel")
        assertEquals("Kept", c.state.value.questionDrafts[question.id]); assertNull(c.state.value.questionDictatingId)
        c.questionDictating(question.id, true); c.background(); c.appendQuestionDictation(question.id, "late background"); assertEquals("Kept", c.state.value.questionDrafts[question.id])
        c.foreground(); runCurrent(); c.questionDictating(question.id, true); c.select("chat-02"); runCurrent(); c.select("chat-01"); runCurrent(); c.appendQuestionDictation(question.id, "late navigation")
        assertEquals("Kept", c.state.value.questionDrafts[question.id])
        c.questionDictating(question.id, true); api.removed = true; c.refreshQuestions(); runCurrent(); c.appendQuestionDictation(question.id, "late source removal")
        assertEquals("Kept", c.state.value.questionDrafts[question.id]); assertNull(c.state.value.questionDictatingId)
        api.removed = false; c.refreshQuestions(); runCurrent(); c.questionDictating(question.id, true); c.skipQuestion(question.id); c.appendQuestionDictation(question.id, "late skip")
        assertEquals("Kept", c.state.value.questionDrafts[question.id]); assertTrue(question.id in c.state.value.skippedQuestionIds); c.background()
    }
    @Test fun liveParticipantsOpenActualChildWithoutOpeningBrowserOrPrefetchingOtherChildren() = runTest {
        val api = LiveActivityApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.draft("Parent work"); assertTrue(api.agentReads.isEmpty()); assertEquals(0, api.childReads)
        assertEquals("Inspecting the published result", c.state.value.activity!!.progress!!.text)
        api.headline = "Checking the next result"; advanceTimeBy(5001); runCurrent(); assertEquals(api.headline, c.state.value.activity!!.progress!!.text)
        c.openChild("chat-01-child-1"); runCurrent(); assertEquals("chat-01-child-1", c.state.value.selectedId); assertEquals("chat-01", c.state.value.parentChat!!.id)
        assertTrue(c.state.value.isSubagent); assertEquals(1, api.childReads); assertTrue(api.agentReads.isEmpty())
        c.backToParent(); runCurrent(); assertEquals("Parent work", c.state.value.draft); assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun invalidParticipantCannotCrossParentAndActivityFailureKeepsHonestLastObservedProgress() = runTest {
        val api = object : LiveActivityApi() {
            var invalid = false
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                val page = super.activity(token, id, revision).body!!
                return Reply(if (invalid) page.copy(participants = page.participants.map { it.copy(agent = it.agent.copy(parentThreadId = "unrelated")) }) else page)
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); val original = c.state.value.activity
        api.invalid = true; c.refreshActivity(); runCurrent(); assertEquals(original, c.state.value.activity); assertFalse(c.state.value.activityCurrent); assertNotNull(c.state.value.activityError)
        api.invalid = false; api.failActivity = true; c.refreshActivity(); runCurrent(); assertEquals(original, c.state.value.activity); assertFalse(c.state.value.activityCurrent)
        c.select("chat-02"); runCurrent(); c.openChild("chat-01-child-1"); assertEquals("chat-02", c.state.value.selectedId); c.background()
    }
    @Test fun replacingAnInFlightPositionSaveIsCancellationNotStorageFailure() = runTest {
        val store = object : PrivateStore {
            var value = SavedState(selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep draft"))
            var writes = 0
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { writes++; delay(80); this.value = value }
        }
        val c = MobileController({ FakeApi() }, store, backgroundScope) { 1000 }; runCurrent()
        c.rememberHistoryPosition("chat-01", 1, 10, false); advanceTimeBy(130); runCurrent(); assertEquals(1, store.writes)
        c.rememberHistoryPosition("chat-01", 2, 20, false); runCurrent(); assertNull(c.state.value.historyError)
        advanceTimeBy(250); runCurrent(); assertEquals(HistoryPosition(2, 20, false), store.value.historyPositions["chat-01"])
        assertEquals("Keep draft", store.value.drafts["chat-01"]); assertNull(c.state.value.historyError)
    }
    @Test fun realStorageFailureRemainsVisibleUntilAReplacementSaveSucceeds() = runTest {
        val store = object : PrivateStore {
            var value = SavedState(selectedId = "chat-01")
            var failing = true
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { if (failing) throw java.io.IOException("Synthetic write failure"); this.value = value }
        }
        val c = MobileController({ FakeApi() }, store, backgroundScope) { 1000 }; runCurrent()
        c.draft("First draft"); advanceTimeBy(150); runCurrent(); assertEquals("Could not save local state.", c.state.value.historyError)
        store.failing = false; c.draft("Latest draft"); advanceTimeBy(150); runCurrent()
        assertEquals("Latest draft", store.value.drafts["chat-01"]); assertNull(c.state.value.historyError)
    }
    @Test fun restoredScrollPositionIncludesSeparateLiveActivityAndOlderRows() = runTest {
        val history = sampleHistory()
        val activity = ActivityPage(1, "chat-01", "new-turn", "running", listOf(ActivityItem("tool", "tool", "Running", "", "running")), revision = "live", observedAt = 1000)
        val store = MemoryStore(SavedState(selectedId = "chat-01", snapshots = mapOf("chat-01" to Snapshot(history, 1000)), activities = mapOf("chat-01" to ActivitySnapshot(activity, 1000)),
            historyPositions = mapOf("chat-01" to HistoryPosition(11, 42, false))))
        val c = MobileController({ FakeApi() }, store, backgroundScope) { 1000 }; runCurrent()
        assertEquals(HistoryPosition(11, 42, false), c.state.value.historyPosition)
    }
    @Test fun automaticAgentRefreshRetainsLoadedPagesUntilExplicitRefresh() = runTest {
        val api = SubagentsApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.openSubagents(); runCurrent(); c.moreSubagents(); runCurrent()
        assertEquals(21, c.state.value.subagents!!.agents.size); advanceTimeBy(5001); runCurrent()
        assertEquals(21, c.state.value.subagents!!.agents.size); assertNull(c.state.value.subagents!!.nextCursor)
        assertTrue(c.state.value.subagentsCurrent); c.refreshSubagents(); runCurrent()
        assertEquals(20, c.state.value.subagents!!.agents.size); assertEquals("next-agents", c.state.value.subagents!!.nextCursor); c.background()
    }
    @Test fun revokedAgentDiscoveryClearsPrivateNavigationAndParentDraft() = runTest {
        val api = object : SubagentsApi() {
            var revoked = false
            override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> {
                if (revoked) throw ApiFailure(401, "Device revoked", code = "device_revoked")
                return super.subagents(token, id, cursor, revision)
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Private draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.openSubagents(); runCurrent(); c.openChild("chat-01-child-1"); runCurrent()
        api.revoked = true; c.openSubagents(); advanceTimeBy(30); runCurrent()
        assertNull(c.state.value.session); assertNull(c.state.value.parentChat); assertFalse(c.state.value.isSubagent)
        assertTrue(store.value.parentChats.isEmpty()); assertTrue(store.value.drafts.isEmpty()); assertNull(store.value.selectedSubagent)
    }
    @Test fun encryptedNavigationMetadataIsAdditiveBoundedAndRequiresActualParentChain() {
        val legacy = WireJson.decodeFromString<SavedState>("{\"schemaVersion\":1,\"selectedId\":\"chat-01\"}")
        assertTrue(legacy.parentChats.isEmpty()); assertNull(legacy.selectedSubagent); assertTrue(legacy.historyPositions.isEmpty())
        val agent = SubagentSummary("child", "parent", "Child", phase = "unknown", updatedAt = 1)
        val valid = boundSavedState(SavedState(selectedId = "child", selectedSubagent = agent,
            parentChats = listOf(ParentChat(Chat("unrelated", "Wrong", 1, "idle")), ParentChat(Chat("parent", "Parent", 1, "idle"))),
            historyPositions = (1..30).associate { "chat-$it" to HistoryPosition(-1, Int.MAX_VALUE, false) }), 1000)
        assertEquals(listOf("parent"), valid.parentChats.map { it.chat.id }); assertTrue(valid.selectedSubagent!!.readOnly)
        assertEquals(20, valid.historyPositions.size); assertTrue(valid.historyPositions.values.all { it.index == 0 && it.offset == 1000000 })
        assertTrue(boundSavedState(valid.copy(selectedId = "another"), 1000).parentChats.isEmpty())
    }
    @Test fun agentListLoadsOnlyWhenOpenedPagesAndPreservesStaleRowsForRetry() = runTest {
        assertFalse(WireJson.decodeFromString<Capabilities>("{}").subagents)
        val api = SubagentsApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); advanceTimeBy(10_000); runCurrent(); assertTrue(api.agentReads.isEmpty())
        c.openSubagents(); c.openSubagents(); runCurrent(); assertEquals(1, api.agentReads.size); assertEquals(20, c.state.value.subagents!!.agents.size)
        c.moreSubagents(); runCurrent(); assertEquals(21, c.state.value.subagents!!.agents.size); assertNull(c.state.value.subagents!!.nextCursor)
        api.agentsFail = true; c.refreshSubagents(); runCurrent(); assertEquals(21, c.state.value.subagents!!.agents.size)
        assertFalse(c.state.value.subagentsCurrent); assertNotNull(c.state.value.subagentsError)
        api.agentsFail = false; c.refreshSubagents(); runCurrent(); assertTrue(c.state.value.subagentsCurrent); assertNull(c.state.value.subagentsError)
        c.closeSubagents(); val count = api.agentReads.size; advanceTimeBy(10_000); runCurrent(); assertEquals(count, api.agentReads.size); c.background()
    }
    @Test fun childBackRestoresPagedParentDraftPositionAndSelectionWithoutCommands() = runTest {
        val api = SubagentsApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.draft("Parent draft"); c.model("model-b"); c.older(); advanceTimeBy(35); runCurrent()
        c.rememberHistoryPosition("chat-01", 14, 127, false); val parentTurns = c.state.value.history!!.turns
        c.openSubagents(); runCurrent(); c.openChild("chat-01-child-1"); runCurrent()
        assertEquals("chat-01-child-1", c.state.value.selectedId); assertEquals("chat-01", c.state.value.parentChat!!.id)
        assertTrue(c.state.value.isSubagent); assertFalse(c.state.value.composer?.canSend ?: false)
        c.draft("Should not edit agent"); c.send(); c.stop(); c.answerQuestion("made-up", "answer"); runCurrent()
        assertTrue(api.sent.isEmpty()); assertEquals("", c.state.value.draft)
        c.backToParent(); runCurrent(); assertEquals("chat-01", c.state.value.selectedId); assertFalse(c.state.value.isSubagent)
        assertEquals("Parent draft", c.state.value.draft); assertEquals("model-b", c.state.value.selectedModel)
        assertEquals(parentTurns, c.state.value.history!!.turns); assertEquals(HistoryPosition(14, 127, false), c.state.value.historyPosition)
        assertNull(c.state.value.parentChat); assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun childNavigationMetadataSurvivesRestoreAndUnavailableChildKeepsParentBack() = runTest {
        val api = SubagentsApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Saved parent")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.openSubagents(); runCurrent(); c.openChild("chat-01-child-1"); runCurrent()
        c.background(); advanceTimeBy(150); runCurrent(); assertEquals(1, store.value.parentChats.size)
        api.missingChild = true
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent()
        assertEquals("chat-01-child-1", restored.state.value.selectedId); assertTrue(restored.state.value.isSubagent)
        assertEquals("chat-01", restored.state.value.parentChat!!.id); assertNotNull(restored.state.value.historyError)
        val reads = api.childReads; advanceTimeBy(10_001); runCurrent(); assertEquals(reads, api.childReads)
        restored.backToParent(); runCurrent(); assertEquals("Saved parent", restored.state.value.draft); assertEquals("chat-01", restored.state.value.selectedId); restored.background()
    }
    @Test fun delayedAgentListCannotCrossSelectionBackgroundOrAccountBoundary() = runTest {
        val api = object : SubagentsApi() {
            override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> {
                withContext(NonCancellable) { delay(120) }; return super.subagents(token, id, cursor, revision)
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.openSubagents(); runCurrent(); c.select("chat-02"); runCurrent(); advanceTimeBy(150); runCurrent()
        assertEquals(1, api.agentReads.size)
        assertNull(c.state.value.subagents); assertFalse(c.state.value.subagentsVisible)
        c.openSubagents(); runCurrent(); c.background(); advanceTimeBy(150); runCurrent(); assertNull(c.state.value.subagents); assertFalse(c.state.value.subagentsBusy)
        c.foreground(); runCurrent(); c.openSubagents(); runCurrent(); c.logout(); runCurrent(); advanceTimeBy(150); runCurrent()
        assertNull(c.state.value.subagents); assertNull(c.state.value.session); assertNull(c.state.value.parentChat)
    }
    @Test fun unsupportedAgentListAndUnlistedChildNeverNavigateOrRead() = runTest {
        val api = object : SubagentsApi() { override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities) }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.openSubagents(); runCurrent(); c.openChild("unrelated")
        assertTrue(api.agentReads.isEmpty()); assertNotNull(c.state.value.subagentsError); assertEquals("chat-01", c.state.value.selectedId); c.background()
    }
    @Test fun nestedAgentNavigationBoundsDepthAndReturnsThroughActualParents() = runTest {
        val api = SubagentsApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        repeat(4) { c.openSubagents(); runCurrent(); c.openChild("${c.state.value.selectedId}-child-1"); runCurrent() }
        val deepest = c.state.value.selectedId; c.openSubagents(); runCurrent(); c.openChild("$deepest-child-1"); runCurrent()
        assertEquals(deepest, c.state.value.selectedId); assertNotNull(c.state.value.subagentsError)
        repeat(4) { c.backToParent(); runCurrent() }; assertEquals("chat-01", c.state.value.selectedId); assertNull(c.state.value.parentChat); c.background()
    }
    @Test fun commandDetailsFetchOnlyWhenOpenedAndRevalidateWithoutSavingOutputs() = runTest {
        assertFalse(WireJson.decodeFromString<Capabilities>("{}").activityDetails)
        val api = DetailApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); advanceTimeBy(10_000); runCurrent()
        assertTrue(api.detailReads.isEmpty()); c.openActivityDetail("chat-01-35", "source-tool"); runCurrent()
        assertEquals(1, api.detailReads.size); assertEquals("Synthetic command output source-tool", c.state.value.activityDetail!!.output)
        assertTrue(c.state.value.activityDetailCurrent); c.retryActivityDetail(); runCurrent()
        assertEquals("detail-v1", api.detailReads.last().second); assertTrue(c.state.value.activityDetailCurrent)
        assertFalse(WireJson.encodeToString(store.value).contains("Synthetic command output")); c.closeActivityDetail()
        assertNull(c.state.value.activityDetail); assertNull(c.state.value.activityDetailTarget); c.background()
    }
    @Test fun lateCommandDetailCannotReplaceAnotherItemOrCrossChatAndBackground() = runTest {
        val api = object : DetailApi() {
            override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
                if (itemId == "source-tool") withContext(NonCancellable) { delay(150) }
                return super.activityDetail(token, id, turnId, itemId, revision)
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.openActivityDetail("chat-01-35", "source-tool"); runCurrent(); c.openActivityDetail("chat-01-35", "source-tool"); runCurrent(); c.openActivityDetail("chat-01-35", "second-tool"); runCurrent()
        advanceTimeBy(200); runCurrent(); assertEquals("second-tool", c.state.value.activityDetail!!.itemId); assertEquals(1, api.detailReads.count { it.first.itemId == "source-tool" })
        c.openActivityDetail("chat-01-35", "source-tool"); runCurrent(); c.select("chat-02"); runCurrent(); advanceTimeBy(200); runCurrent()
        assertNull(c.state.value.activityDetail); assertNull(c.state.value.activityDetailTarget)
        c.openActivityDetail("chat-02-35", "source-tool"); runCurrent(); c.background(); advanceTimeBy(200); runCurrent()
        assertNull(c.state.value.activityDetail); assertFalse(c.state.value.activityDetailBusy)
    }
    @Test fun commandDetailFailureRetainsOnlyItsOwnPreviewAndUnsupportedBackendDoesNotRead() = runTest {
        val api = DetailApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.openActivityDetail("chat-01-35", "source-tool"); runCurrent()
        api.detailFail = true; c.retryActivityDetail(); runCurrent(); assertFalse(c.state.value.activityDetailCurrent)
        assertNotNull(c.state.value.activityDetailError); assertEquals("source-tool", c.state.value.activityDetail!!.itemId)
        api.detailFail = false; c.retryActivityDetail(); runCurrent(); assertNull(c.state.value.activityDetailError); assertTrue(c.state.value.activityDetailCurrent); c.background()
        val old = object : DetailApi() { override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", composerCapabilities.copy(activity = true)) }
        val unsupported = MobileController({ old }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); unsupported.foreground(); runCurrent(); unsupported.openActivityDetail("chat-01-35", "source-tool"); runCurrent()
        assertTrue(old.detailReads.isEmpty()); assertEquals("source-tool", unsupported.state.value.activityDetailTarget!!.itemId)
        assertTrue(unsupported.state.value.activityDetailError!!.contains("Update")); unsupported.background()
    }
    @Test fun commandDetailRejectsMismatchedIdentityAndOversizedPayloads() = runTest {
        val api = object : DetailApi() {
            var mismatched = true
            override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
                val detail = super.activityDetail(token, id, turnId, itemId, null).body!!
                return Reply(if (mismatched) detail.copy(threadId = "another-private-chat") else detail.copy(output = "x".repeat(70_000)))
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.openActivityDetail("chat-01-35", "source-tool"); runCurrent()
        assertNull(c.state.value.activityDetail); assertNotNull(c.state.value.activityDetailError)
        api.mismatched = false; c.retryActivityDetail(); runCurrent(); assertNull(c.state.value.activityDetail); assertNotNull(c.state.value.activityDetailError); c.background()
    }
    @Test fun revokedCommandDetailAuthorizationClearsItsOwnJobAndPrivateView() = runTest {
        val api = object : DetailApi() {
            override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> = throw ApiFailure(401, "Revoked", code = "device_revoked")
            override suspend fun refresh(token: String, operationId: String): Session = throw ApiFailure(401, "Revoked", code = "device_revoked")
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Private draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.openActivityDetail("chat-01-35", "source-tool"); runCurrent()
        assertNull(c.state.value.session); assertNull(c.state.value.activityDetailTarget); assertNull(c.state.value.activityDetail); assertFalse(c.state.value.activityDetailBusy)
        assertNull(store.value.session); assertTrue(store.value.drafts.isEmpty()); c.background()
    }
    @Test fun questionReadAndExplicitFreeformAnswerPreserveTheChatDraft() = runTest {
        assertFalse(WireJson.decodeFromString<Capabilities>("{}").questions)
        val api = QuestionsApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Chat draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        assertTrue(c.state.value.questionsCurrent); val question = c.state.value.questions!!.questions.single()
        assertTrue(api.answers.isEmpty()); c.questionDraft(question.id, "A third direction"); advanceTimeBy(150); runCurrent()
        assertEquals("A third direction", store.value.questionDrafts["chat-01"]!![question.id])
        c.answerQuestion(question.id, c.state.value.questionDrafts.getValue(question.id)); runCurrent()
        assertEquals("A third direction", api.answers.single().answer); assertEquals(question.turnId, api.answers.single().turnId)
        assertFalse(c.state.value.pendingAnswer); assertTrue(store.value.pendingAnswers.isEmpty()); assertEquals("Chat draft", c.state.value.draft); assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun visibleChatAttachesOneExactNativeQuestionAndRefreshesBeforeOfferingItsChoices() = runTest {
        val api = object : RecordedApi() {
            val questionId = "native-choice"
            val turnId = "native-waiting-turn"
            val questionRevisions = mutableListOf<String?>()
            val attachments = mutableListOf<Pair<String, String>>()
            override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
                questionRevisions += revision
                val attached = attachments.isNotEmpty() && !removed
                return Reply(QuestionPage(1, id, if (attached) listOf(Question(questionId, turnId, "Choose", listOf("First", "Second"), choicesOnly = true)) else emptyList(),
                    revision = if (attached) "attached" else "waiting", observedAt = 1000, canAnswer = attached,
                    pendingNativeTurnId = turnId.takeUnless { removed }))
            }
            override suspend fun observeQuestions(token: String, id: String, turnId: String) { attachments += id to turnId }
        }
        val capture = FakePcmCapture()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            drafts = mapOf("chat-01" to "Keep main draft")))
        val c = MobileController({ api }, store, backgroundScope, captureFactory = { capture }) { 1000 + testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent()
            assertEquals("native-waiting-turn", c.state.value.questions?.pendingNativeTurnId)
            assertTrue(api.attachments.isEmpty())
            assertTrue(c.state.value.questions!!.questions.isEmpty())

            c.questionConversationVisible("wrong-chat", true); runCurrent()
            assertTrue(api.attachments.isEmpty())
            c.questionConversationVisible("chat-01", true); runCurrent()
            assertEquals(listOf("chat-01" to api.turnId), api.attachments)
            assertNull(api.questionRevisions.last())
            val question = c.state.value.questions!!.questions.single()
            assertTrue(question.choicesOnly)
            assertTrue(c.state.value.questions!!.canAnswer)
            advanceTimeBy(15000); runCurrent()
            assertEquals(1, api.attachments.size)

            c.questionDraft(question.id, "Second\n\nEdited choice")
            c.startQuestionDictation(question.id, question.turnId)
            c.answerQuestion(question.id, "Second\n\nEdited choice"); runCurrent()
            assertNull(c.state.value.questionDrafts[question.id])
            assertEquals(0, capture.starts)
            assertTrue(api.answers.isEmpty())
            c.questionDraft(question.id, "Second"); c.answerQuestion(question.id, "Second"); runCurrent()
            assertEquals("Second", api.answers.single().answer)
            assertEquals(api.turnId, api.answers.single().turnId)
            assertEquals("Keep main draft", c.state.value.draft)
        } finally { c.background(); runCurrent() }
    }
    @Test fun retiredNativeQuestionRefreshesWithoutARepeatedAttachOrModalError() = runTest {
        val api = object : QuestionsApi() {
            val questionRevisions = mutableListOf<String?>()
            var pending: String? = "retired-turn"
            var attaches = 0
            override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
                questionRevisions += revision
                return Reply(QuestionPage(1, id, emptyList(), revision = pending ?: "finished", observedAt = 1000, pendingNativeTurnId = pending))
            }
            override suspend fun observeQuestions(token: String, id: String, turnId: String) {
                attaches++
                pending = null
                throw ApiFailure(409, "This question changed.", code = "question_changed")
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 + testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent()
            c.questionConversationVisible("chat-01", true); runCurrent()
            assertEquals(1, api.attaches)
            assertNull(api.questionRevisions.last())
            assertTrue(c.state.value.questionsCurrent)
            assertNull(c.state.value.questions?.pendingNativeTurnId)
            assertNull(c.state.value.questionsError)
            advanceTimeBy(10000); runCurrent()
            assertEquals(1, api.attaches)
        } finally { c.background(); runCurrent() }
    }

    @Test fun freshExactQuestionAllowsAnswerWhileComposerAvailabilityIsStale() = runTest {
        val api = object : QuestionsApi() {
            var queueOnly = true
            var canAnswer = false
            override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(queueOnly = queueOnly)
            override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
                val page = requireNotNull(super.questions(token, id, revision).body)
                return Reply(page.copy(canAnswer = canAnswer))
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep main draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent()
            val actions = c.questionsUiActions
            val question = c.state.value.questions!!.questions.single()
            assertTrue(c.state.value.composer!!.queueOnly)
            assertTrue(c.state.value.questionsCurrent)
            assertFalse(c.state.value.questions!!.canAnswer)
            actions.answerQuestion(question.id, "Read-only answer"); runCurrent()
            assertTrue(api.answers.isEmpty())
            assertTrue(store.value.pendingAnswers.isEmpty())

            api.queueOnly = false
            api.canAnswer = true
            actions.refreshQuestions(); runCurrent()
            assertTrue(c.state.value.composer!!.queueOnly)
            assertTrue(c.state.value.questionsCurrent)
            assertTrue(c.state.value.questions!!.canAnswer)
            assertEquals("chat-01", c.state.value.questions!!.threadId)
            assertEquals(question, c.state.value.questions!!.questions.single())
            actions.answerQuestion(question.id, "Exact live answer"); runCurrent()

            assertEquals(1, api.answers.size)
            val answer = api.answers.single()
            assertEquals(question.id, answer.questionId)
            assertEquals(question.turnId, answer.turnId)
            assertEquals("Exact live answer", answer.answer)
            assertTrue(store.value.pendingAnswers.isEmpty())
            assertEquals("Keep main draft", c.state.value.draft)
            assertTrue(api.sent.isEmpty())
        } finally { c.background(); runCurrent() }
    }

    @Test fun questionDictationUsesTheFreshExactTargetWhileComposerIsQueueOnly() = runTest {
        val api = object : RecordedApi() {
            var canAnswer = false
            override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(queueOnly = true)
            override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
                val page = requireNotNull(super.questions(token, id, revision).body)
                return Reply(page.copy(canAnswer = canAnswer))
            }
        }
        val capture = FakePcmCapture()
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep main draft")))
        val c = MobileController({ api }, store, backgroundScope, captureFactory = { capture }) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent()
            val question = c.state.value.questions!!.questions.single()
            val actions = c.questionsUiActions.dictationUiActions
            assertTrue(c.state.value.composer!!.queueOnly)
            c.startQuestionDictation(question.id, question.turnId); runCurrent()
            assertEquals(0, capture.starts)

            api.canAnswer = true
            c.refreshQuestions(); runCurrent()
            api.questionsFail = true
            c.refreshQuestions(); runCurrent()
            assertFalse(c.state.value.questionsCurrent)
            assertTrue(c.state.value.questions!!.canAnswer)
            c.startQuestionDictation(question.id, question.turnId); runCurrent()
            assertEquals(0, capture.starts)

            api.questionsFail = false
            c.refreshQuestions(); runCurrent()
            assertTrue(c.state.value.questionsCurrent)
            c.startQuestionDictation(question.id, "different-turn"); runCurrent()
            assertEquals(0, capture.starts)
            assertTrue(c.skipQuestion(question.id))
            c.startQuestionDictation(question.id, question.turnId); runCurrent()
            assertEquals(0, capture.starts)

            c.openHistoryQuestion(question.id, question.turnId)
            actions.startQuestionDictation(question.id, question.turnId); runCurrent()
            assertEquals(1, capture.starts)
            assertEquals(DictationTarget("chat-01", question.id, question.turnId), c.state.value.recordedDictation?.target)
            c.finishRecordedDictation(); runCurrent()
            assertEquals("Recorded words", c.state.value.questionDrafts[question.id])
            assertEquals("Keep main draft", c.state.value.draft)
            assertTrue(api.answers.isEmpty())
            assertTrue(api.sent.isEmpty())
        } finally { c.background(); runCurrent() }
    }

    @Test fun acceptedAnswerCannotBecomeUncertainWhenItsFollowupHistoryReadFails() = runTest {
        val api = QuestionsApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val question = c.state.value.questions!!.questions.single(); api.fail = true
        c.answerQuestion(question.id, "Confirmed answer"); runCurrent()
        assertFalse(c.state.value.pendingAnswer); assertFalse(c.state.value.answerUncertain); assertNull(c.state.value.answerError)
        assertEquals("Confirmed answer", store.value.acknowledgedAnswers["chat-01"]!!.single().answer)
        assertTrue(store.value.pendingAnswers.isEmpty()); c.retryAnswer(); runCurrent(); assertEquals(1, api.answers.size); c.background()
    }
    @Test fun lostAnswerReceiptReplaysTheSamePayloadAfterRestoreEvenWhenQuestionDisappears() = runTest {
        val api = object : QuestionsApi() {
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
                answers += body; removed = true
                if (answers.size == 1) throw ApiFailure(0, "Timed out", true)
                return CommandResult(body.operationId, "accepted", "answer")
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.answerQuestion(c.state.value.questions!!.questions.single().id, "First"); runCurrent(); assertTrue(c.state.value.pendingAnswer)
        val pending = store.value.pendingAnswers.getValue("chat-01"); c.background()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent()
        assertTrue(restored.state.value.questions!!.questions.isEmpty()); restored.retryAnswer(); runCurrent()
        assertEquals(pending.request, api.answers[1]); assertFalse(restored.state.value.pendingAnswer); assertTrue(store.value.pendingAnswers.isEmpty()); restored.background()
    }
    @Test fun acknowledgedAnswerStaysAnsweredWhileSourceProjectionLagsAcrossRestore() = runTest {
        val api = object : QuestionsApi() {
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
                answers += body; return CommandResult(body.operationId, "accepted", "answer")
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val question = c.state.value.questions!!.questions.single(); c.answerQuestion(question.id, "First"); runCurrent()
        c.refreshQuestions(); runCurrent(); assertEquals("First", c.state.value.questions!!.questions.single().answer)
        c.background(); val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent()
        assertEquals("First", restored.state.value.questions!!.questions.single().answer)
        restored.answerQuestion(question.id, "Second"); runCurrent(); assertEquals(1, api.answers.size); restored.background()
    }
    @Test fun uncertainAnswerRequiresReviewAndKnownQuestionRefusalUnlocksOnlyTheAnswer() = runTest {
        val api = object : QuestionsApi() {
            var reject = false
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
                answers += body
                if (reject) throw ApiFailure(409, "Question changed", code = "question_changed")
                return CommandResult(body.operationId, "uncertain", "answer")
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Chat draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val question = c.state.value.questions!!.questions.single(); c.questionDraft(question.id, "First"); c.answerQuestion(question.id, "First"); runCurrent()
        assertTrue(c.state.value.answerUncertain); c.retryAnswer(); runCurrent(); assertEquals(1, api.answers.size)
        c.confirmAnswerReviewed(); api.reject = true; c.answerQuestion(question.id, "First"); runCurrent()
        assertEquals(2, api.answers.size); assertNotEquals(api.answers[0].operationId, api.answers[1].operationId)
        assertFalse(c.state.value.pendingAnswer); assertFalse(c.state.value.answerUncertain); assertEquals("First", c.state.value.questionDrafts[question.id]); assertEquals("Chat draft", c.state.value.draft); c.background()
    }
    @Test fun staleQuestionsCannotBeAnsweredAndBackgroundStopsTheirPolling() = runTest {
        val api = QuestionsApi(); val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); val question = c.state.value.questions!!.questions.single(); api.questionsFail = true
        c.refreshQuestions(); runCurrent(); assertFalse(c.state.value.questionsCurrent); assertEquals(question, c.state.value.questions!!.questions.single())
        c.answerQuestion(question.id, "First"); runCurrent(); assertTrue(api.answers.isEmpty())
        c.background(); val reads = api.questionReads; advanceTimeBy(20_000); runCurrent(); assertEquals(reads, api.questionReads)
    }
    @Test fun lateQuestionReadCannotCrossChatOrAccountBoundaries() = runTest {
        val api = object : QuestionsApi() {
            override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
                if (id == "chat-01") withContext(NonCancellable) { delay(150) }
                return super.questions(token, id, revision)
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.select("chat-02"); runCurrent()
        advanceTimeBy(200); runCurrent(); assertEquals("chat-02", c.state.value.questions!!.threadId)
        c.select("chat-01"); runCurrent(); c.logout(); runCurrent(); advanceTimeBy(200); runCurrent()
        assertNull(c.state.value.questions); assertNull(c.state.value.session); assertTrue(store.value.questionDrafts.isEmpty()); c.background()
    }
    @Test fun revokedAnswerAuthorizationWipesQuestionDraftsAndReceipts() = runTest {
        val api = object : QuestionsApi() {
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult = throw ApiFailure(401, "Revoked", code = "device_revoked")
            override suspend fun refresh(token: String, operationId: String): Session = throw ApiFailure(401, "Revoked", code = "device_revoked")
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val question = c.state.value.questions!!.questions.single(); c.questionDraft(question.id, "Private answer"); c.answerQuestion(question.id, "Private answer"); runCurrent()
        assertNull(c.state.value.session); assertFalse(c.state.value.pendingAnswer); assertTrue(store.value.pendingAnswers.isEmpty()); assertTrue(store.value.questionDrafts.isEmpty()); c.background()
    }
    @Test fun transportErrorsDistinguishTimeoutDnsAndTlsWithoutExposingDetails() {
        val timeout = transportFailure(java.net.SocketTimeoutException("private-address"))
        assertTrue(timeout.message.contains("timed out")); assertTrue(timeout.retryable)
        assertTrue(transportFailure(java.net.UnknownHostException("private-address")).message.contains("address"))
        assertTrue(transportFailure(javax.net.ssl.SSLHandshakeException("private-certificate")).message.contains("secure"))
        assertFalse(timeout.message.contains("private-address")); assertEquals(0, timeout.status)
    }
    @Test fun recorderStartupFailureKeepsDraftAndCanBeDiscardedWithoutAnUpload() = runTest {
        val api = RecordedApi()
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Original"))), backgroundScope,
            captureFactory = { throw IllegalStateException("Microphone initialization failed") }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent()
        assertEquals("error", c.state.value.recordedDictation?.phase); assertFalse(c.state.value.recordedDictation!!.canRetry); assertTrue(api.transcriptions.isEmpty())
        c.cancelRecordedDictation(); assertNull(c.state.value.recordedDictation); assertFalse(c.state.value.dictating); assertEquals("Original", c.state.value.draft); c.background()
    }
    @Test fun malformedTranscriptionCannotInsertTextIntoTheDraft() = runTest {
        val api = object : RecordedApi() { override suspend fun transcribe(token: String, operationId: String, wav: ByteArray) = DictationResult("different-operation", "Wrong text") }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Original"))), backgroundScope, captureFactory = { FakePcmCapture(atLimit = true) }) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent(); c.finishRecordedDictation(); runCurrent()
        assertEquals("Original", c.state.value.draft); assertEquals("error", c.state.value.recordedDictation?.phase); assertFalse(c.state.value.recordedDictation!!.canRetry); c.background()
    }
    @Test fun successfulComposerRetryClearsOnlyItsOwnLoadError() = runTest {
        val api = object : ComposerApi() {
            var unavailable = true
            override suspend fun composer(token: String, id: String): ComposerOptions {
                if (unavailable) throw ApiFailure(0, "Connection unavailable. Your saved view is still here.", true)
                return super.composer(token, id)
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Preserved")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        assertNotNull(c.state.value.composerError); assertTrue(c.state.value.composerErrorIsLoad); api.unavailable = false; c.refreshComposer(); runCurrent()
        assertNotNull(c.state.value.composer); assertNull(c.state.value.composerError); assertFalse(c.state.value.composerErrorIsLoad); assertEquals("Preserved", c.state.value.draft)
        c.composerError("The microphone is unavailable."); c.refreshComposer(); runCurrent()
        assertEquals("The microphone is unavailable.", c.state.value.composerError); assertFalse(c.state.value.composerErrorIsLoad)
        val reads = api.composerReads; c.composerError(null); runCurrent(); assertEquals(reads, api.composerReads); assertNull(c.state.value.composerError); assertTrue(api.sent.isEmpty()); c.background()
    }
    @Test fun composerFailureCannotReplaceAnUncertainCommandReview() = runTest {
        val api = object : ComposerApi() {
            var unavailable = false
            override suspend fun composer(token: String, id: String): ComposerOptions {
                if (unavailable) throw ApiFailure(0, "Transport timed out", true)
                return super.composer(token, id)
            }
            override suspend fun send(token: String, id: String, body: MessageRequest) = CommandResult(body.operationId, "uncertain", "send")
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Preserved"))), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.send(); runCurrent(); val review = c.state.value.composerError
        assertTrue(c.state.value.commandUncertain); api.unavailable = true; c.refreshComposer(); runCurrent()
        assertEquals(review, c.state.value.composerError); assertFalse(c.state.value.composerErrorIsLoad); api.unavailable = false; c.refreshComposer(); runCurrent()
        assertEquals(review, c.state.value.composerError); assertTrue(c.state.value.commandUncertain); c.background()
    }
    @Test fun cacheRestoreAndForegroundRevalidationPreserveDraft() = runTest {
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Private draft"), snapshots = mapOf("chat-01" to Snapshot(sampleHistory(), 1000))))
        val api = FakeApi(); val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); assertEquals("Private draft", controller.state.value.draft); assertEquals(10, controller.state.value.history!!.turns.size); assertEquals("Saved snapshot", controller.state.value.freshness)
        controller.foreground(); runCurrent(); assertEquals("Up to date", controller.state.value.freshness); assertEquals(1, api.reads)
        controller.background(); controller.draft("Saved after background"); advanceTimeBy(150); runCurrent()
        val restarted = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); assertEquals("Saved after background", restarted.state.value.draft)
    }
    @Test fun lateAtoBtoAResponsesCannotReplaceCurrentGeneration() = runTest {
        val api = object : FakeApi() {
            var a = 0
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                val version = if (id == "chat-01") ++a else 0
                withContext(NonCancellable) { delay(if (version == 1) 300 else 10) }
                return Reply(sampleHistory(id, "response-$version"))
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session()))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.select("chat-01"); runCurrent(); c.select("chat-02"); runCurrent(); c.select("chat-01"); runCurrent()
        advanceTimeBy(400); runCurrent(); assertEquals("chat-01", c.state.value.selectedId); assertEquals("response-2", c.state.value.history!!.revision)
        c.background()
    }
    @Test fun repeatedOlderTapDeduplicatesAndPreservesExistingTurns() = runTest {
        val api = FakeApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.older(); c.older(); advanceTimeBy(40); runCurrent(); assertEquals(1, api.olderReads); assertEquals(20, c.state.value.history!!.turns.size); assertEquals(20, c.state.value.history!!.turns.map { it.id }.toSet().size)
        assertEquals(10, store.value.snapshots["chat-01"]!!.page.turns.size); c.background()
    }
    @Test fun networkFailureKeepsMessagesAndStopsAutomaticRetries() = runTest {
        val api = FakeApi(); api.fail = true
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", snapshots = mapOf("chat-01" to Snapshot(sampleHistory(), 1000))))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); advanceTimeBy(60_000); runCurrent()
        assertEquals(10, c.state.value.history!!.turns.size); assertEquals(6, api.reads); assertNotNull(c.state.value.historyError)
        api.fail = false; advanceTimeBy(1001); runCurrent(); assertEquals("Up to date", c.state.value.freshness)
        c.background(); val stopped = api.reads; advanceTimeBy(60000); runCurrent(); assertEquals(stopped, api.reads)
    }
    @Test fun concurrentUnauthorizedReadsPerformOneRefresh() = runTest {
        val api = object : FakeApi() {
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> { delay(5); return super.chats(token, cursor, revision) }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> { delay(5); return super.history(token, id, cursor, revision) }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        api.rejectOld = true; api.serverToken = "expired-on-server"
        advanceTimeBy(5100); runCurrent(); assertEquals(1, api.refreshes); assertNotNull(c.state.value.session); c.background()
    }
    @Test fun failedRefreshKeepsPermanentKeyDraftAndOperationAcrossProcessRecreation() = runTest {
        var failing = true
        val operations = mutableListOf<String>()
        val api = object : FakeApi() {
            override suspend fun refresh(token: String, operationId: String): Session {
                assertEquals("refresh", token); operations += operationId
                if (failing) throw ApiFailure(401, "Upstream authorization unavailable")
                return session()
            }
        }
        val original = session().copy(accessExpiresAt = 1)
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = original, selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep my draft"), snapshots = mapOf("chat-01" to Snapshot(sampleHistory(), 1000))))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); advanceTimeBy(10000); runCurrent()
        assertEquals(original, store.value.session); assertEquals("Keep my draft", c.state.value.draft)
        assertEquals(10, c.state.value.history!!.turns.size); assertNotNull(store.value.pendingRefreshId)
        assertEquals(4, operations.size); assertEquals(1, operations.distinct().size)
        c.background(); advanceTimeBy(150); runCurrent(); failing = false
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent()
        assertEquals("refresh", restored.state.value.session!!.refreshToken); assertEquals("Keep my draft", restored.state.value.draft)
        assertEquals("Up to date", restored.state.value.freshness); assertEquals(1, operations.distinct().size)
        assertNull(store.value.pendingRefreshId); restored.background()
    }
    @Test fun cancelledRefreshReservationIsPersistedAgainBeforeAnyNetworkRetry() = runTest {
        val firstSaveEntered = CompletableDeferred<Unit>()
        var firstPendingWrite = true
        var disk = SavedState(serverUrl = "https://example.com", session = session().copy(accessExpiresAt = 1), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep my draft"))
        val store = object : PrivateStore {
            override suspend fun load() = disk
            override suspend fun save(value: SavedState) {
                if (firstPendingWrite && value.pendingRefreshId != null) {
                    firstPendingWrite = false
                    firstSaveEntered.complete(Unit)
                    CompletableDeferred<Unit>().await()
                }
                disk = value
            }
        }
        val operations = mutableListOf<String>()
        val persistedAtDispatch = mutableListOf<String?>()
        val api = object : FakeApi() {
            override suspend fun refresh(token: String, operationId: String): Session {
                operations += operationId; persistedAtDispatch += disk.pendingRefreshId
                return session().copy(accessToken = "recovered-access")
            }
        }
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertTrue(firstSaveEntered.isCompleted); assertTrue(operations.isEmpty()); assertNull(disk.pendingRefreshId)
        // A repeated lifecycle/connectivity observation cancels the first poll
        // while its private-state write has not committed.
        c.foreground(); runCurrent()
        assertEquals(1, operations.size)
        assertEquals("The reused refresh operation must be durable before dispatch", operations.single(), persistedAtDispatch.single())
        assertEquals("refresh", disk.session!!.refreshToken); assertEquals("Keep my draft", c.state.value.draft)
        assertNull(disk.pendingRefreshId); c.background()
    }
    @Test fun genericUnauthorizedResourceAfterRefreshDoesNotErasePairing() = runTest {
        val api = object : FakeApi() {
            override suspend fun identity(token: String): Identity = throw ApiFailure(401, "Temporary gateway response")
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); advanceTimeBy(10000); runCurrent()
        assertNotNull(store.value.session); assertEquals("Keep", c.state.value.draft)
        assertNotNull(c.state.value.historyError); assertNull(c.state.value.pairError); c.background()
    }
    @Test fun logoutClearsPrivateIdentitySnapshotsAndDrafts() = runTest {
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "private"), snapshots = mapOf("chat-01" to Snapshot(sampleHistory(), 1000)), keepAwake = false))
        val c = MobileController({ FakeApi() }, store, backgroundScope) { 1000 }; runCurrent(); c.logout(); runCurrent()
        assertNull(c.state.value.session); assertNull(c.state.value.history); assertTrue(store.value.snapshots.isEmpty()); assertTrue(store.value.drafts.isEmpty()); assertEquals("", store.value.serverUrl); assertFalse(store.value.keepAwake)
    }
    @Test fun networkReplacementKeepsTheOpenPanelForTheSameSelection() = runTest {
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val detail = DetailApi()
        val c = MobileController({ detail }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.openActivityDetail("chat-01-35", "source-tool"); runCurrent()
        val target = c.state.value.activityDetailTarget
        assertNotNull(target)
        c.networkAvailable(); runCurrent()
        assertEquals(target, c.state.value.activityDetailTarget)
        assertEquals("Synthetic command output source-tool", c.state.value.activityDetail!!.output)
        c.background()

        val agents = SubagentsApi()
        val other = MobileController({ agents }, MemoryStore(store.value), backgroundScope) { 1000 }
        runCurrent(); other.foreground(); runCurrent(); other.openSubagents(); runCurrent()
        assertTrue(other.state.value.subagentsVisible)
        other.networkAvailable(); runCurrent()
        assertTrue(other.state.value.subagentsVisible)
        other.background()
    }
    @Test fun networkReplacementRevalidatesCurrentTailOnlyWhileVisible() = runTest {
        val api = FakeApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.older(); advanceTimeBy(40); runCurrent(); assertEquals(20, c.state.value.history!!.turns.size)
        val before = c.state.value.history!!.turns.map { it.id }
        val previousReads = api.reads
        c.networkAvailable(); runCurrent()
        assertTrue(api.reads > previousReads)
        assertEquals(before, c.state.value.history!!.turns.map { it.id })
        assertEquals(1, api.olderReads)
        c.background(); val reads = api.reads; c.networkAvailable(); runCurrent(); assertEquals(reads, api.reads)
    }
    @Test fun schemaTtlAndBoundsAreEnforced() {
        val old = SavedState(schemaVersion = 999, session = session(), keepAwake = false)
        assertNull(boundSavedState(old, 1000).session); assertFalse(boundSavedState(old, 1000).keepAwake)
        val snapshots = (1..30).associate { "chat-$it" to Snapshot(sampleHistory("chat-$it"), 1000 + it.toLong()) }
        assertEquals(20, boundSavedState(SavedState(snapshots = snapshots), 2000).snapshots.size)
        assertTrue(boundSavedState(SavedState(snapshots = snapshots), 90_000_000).snapshots.isEmpty())
    }
    @Test fun releaseRejectsCleartextAndCredentialBearingOrigins() {
        assertThrows(IllegalArgumentException::class.java) { validateServerUrl("http://10.0.2.2:8787", false) }
        assertThrows(IllegalArgumentException::class.java) { validateServerUrl("https://user:password@example.com", true) }
        assertThrows(IllegalArgumentException::class.java) { validateServerUrl("http://example.com", true) }
        assertEquals("https://example.com", validateServerUrl("https://example.com/", false))
    }
    @Test fun realBffContractFixturesDecodeAndRetainTurnBoundaries() {
        val history = WireJson.decodeFromString<HistoryPage>(javaClass.classLoader!!.getResource("history.json")!!.readText())
        val chats = WireJson.decodeFromString<ChatPage>(javaClass.classLoader!!.getResource("threads.json")!!.readText())
        assertEquals(10, history.turns.size); assertEquals("chat-01-turn-26", history.turns.first().id); assertEquals(2, history.turns.first().messages.size)
        assertEquals(10, chats.recent.size); assertEquals(2, chats.priority.size)
    }
    @Test fun themeDefaultsDarkAndSurvivesUpgradeRestoreAndLogout() = runTest {
        val legacy = WireJson.decodeFromString<SavedState>("""{"schemaVersion":1,"keepAwake":false}""")
        assertEquals("dark", legacy.theme)
        val store = MemoryStore(legacy.copy(serverUrl = "https://example.com", session = session()))
        val c = MobileController({ FakeApi() }, store, backgroundScope) { 1000 }; runCurrent()
        c.theme("light"); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ FakeApi() }, store, backgroundScope) { 1000 }; runCurrent(); assertEquals("light", restored.state.value.theme)
        restored.logout(); runCurrent(); assertEquals("light", store.value.theme); assertNull(store.value.session)
        assertEquals("dark", boundSavedState(SavedState(theme = "unrecognized"), 1000).theme)
    }
    @Test fun newBackendCapabilitiesRefreshWithoutRePairingAndOptionsStayValid() = runTest {
        val api = ComposerApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        assertTrue(c.state.value.session!!.capabilities.composer); assertEquals(1, api.composerReads)
        c.model("model-b"); c.effort("high"); c.mode("plan"); c.togglePlugin("plugin-a"); c.togglePlugin("unknown")
        assertEquals("model-b", c.state.value.selectedModel); assertEquals("low", c.state.value.selectedEffort); assertEquals("plan", c.state.value.selectedMode)
        assertEquals(listOf("plugin-a"), c.state.value.selectedPluginIds)
        advanceTimeBy(150); runCurrent(); c.background()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent()
        assertEquals("model-b", restored.state.value.selectedModel); assertEquals("plan", restored.state.value.selectedMode); restored.background()
    }
    @Test fun dictationOnlyAppendsReviewedTranscriptToItsOriginalDraft() = runTest {
        val api = ComposerApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Existing")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        c.dictating(true); c.dictationPreview("provisional"); assertEquals("Existing", c.state.value.draft)
        c.dictating(false); c.appendDictation("recognized words"); assertEquals("Existing recognized words", c.state.value.draft); assertTrue(api.sent.isEmpty())
        c.dictating(true); c.select("chat-02"); c.appendDictation("late result"); assertEquals("", c.state.value.draft)
        c.select("chat-01"); c.dictating(true); c.background(); c.appendDictation("background result"); assertEquals("Existing recognized words", c.state.value.draft)
    }
    @Test fun networkReplacementDuringDictationKeepsTheReviewedTranscript() = runTest {
        val api = ComposerApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Existing")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.dictating(true); c.dictationPreview("provisional")
        c.networkAvailable(); runCurrent()
        assertTrue(c.state.value.dictating); assertEquals("Existing", c.state.value.draft)
        c.dictating(false); c.appendDictation("recognized after network change")
        assertEquals("Existing recognized after network change", c.state.value.draft)
        assertTrue(api.sent.isEmpty()); assertTrue(store.value.pendingCommands.isEmpty()); c.background()
    }
    @Test fun lostCommandAcknowledgementReusesPersistedOperationAfterProcessRestore() = runTest {
        val api = object : ComposerApi() {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sent += body
                if (sent.size == 1) throw ApiFailure(0, "Connection unavailable", true)
                return CommandResult(body.operationId, "accepted", "send")
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Reviewed draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.send(); c.send(); runCurrent(); assertEquals(1, api.sent.size); assertEquals("Reviewed draft", c.state.value.draft); assertTrue(c.state.value.pendingSend)
        c.draft("Changed payload"); assertEquals("Reviewed draft", c.state.value.draft); c.background()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent(); restored.send(); runCurrent()
        assertEquals(2, api.sent.size); assertEquals(api.sent[0], api.sent[1]); assertEquals("", restored.state.value.draft); assertTrue(store.value.pendingCommands.isEmpty()); restored.background()
    }
    @Test fun uncertainDeliveryRequiresExplicitReviewBeforeAnotherOperation() = runTest {
        val api = object : ComposerApi() {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sent += body; return CommandResult(body.operationId, "uncertain", "send") }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Check delivery")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.send(); runCurrent()
        assertTrue(c.state.value.commandUncertain); c.send(); c.stop(); c.draft("Another request"); runCurrent()
        assertEquals(1, api.sent.size); assertEquals("Check delivery", c.state.value.draft)
        c.confirmDeliveryReviewed(); c.draft("After checking the chat"); c.send(); runCurrent()
        assertEquals(2, api.sent.size); assertNotEquals(api.sent[0].operationId, api.sent[1].operationId); c.background()
    }
    @Test fun attachmentAdmissionRefusalRetainsRichDraftAndAllowsOnlyANewExplicitIntentAfterRecreation() = runTest {
        var blocked = true
        val attempts = mutableListOf<MessageRequest>()
        val api = object : ComposerApi() {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                attempts += body
                if (blocked) throw ApiFailure(503, "The original attachment could not be reserved before dispatch", true, "attachment_admission_failed")
                sent += body
                return CommandResult(body.operationId, "accepted", "send")
            }
        }
        val file = Attachment("synthetic-attachment", "original.txt", "text/plain", 31, Long.MAX_VALUE)
        val selection = ComposerSelection("model-a", "high", pluginIds = listOf("plugin-a"))
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Original attachment draft"), attachments = mapOf("chat-01" to listOf(file)), composerSelections = mapOf("chat-01" to selection)))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.send(); runCurrent()
        assertFalse(c.state.value.pendingSend); assertFalse(c.state.value.commandUncertain); assertTrue(store.value.pendingCommands.isEmpty())
        assertEquals("Original attachment draft", c.state.value.draft)
        assertEquals(listOf(file), store.value.attachments["chat-01"])
        assertEquals(selection, store.value.composerSelections["chat-01"])
        assertEquals(1, attempts.size); assertTrue(api.sent.isEmpty()); c.background()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); restored.foreground(); runCurrent()
        assertFalse(restored.state.value.pendingSend); assertEquals(1, attempts.size)
        blocked = false; restored.send(); runCurrent()
        assertEquals(2, attempts.size); assertEquals(1, api.sent.size)
        assertNotEquals(attempts.first().operationId, attempts.last().operationId)
        assertEquals(attempts.first().copy(operationId = attempts.last().operationId), attempts.last())
        assertEquals("", restored.state.value.draft); assertTrue(store.value.attachments["chat-01"].isNullOrEmpty())
        restored.background()
    }
    @Test fun knownOwnerRefusalUnlocksDraftWithoutResending() = runTest {
        val api = object : ComposerApi() {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sent += body; throw ApiFailure(409, "Open this chat on the PC", code = "desktop_owner_unavailable") }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Original draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.send(); runCurrent()
        assertFalse(c.state.value.pendingSend); assertFalse(c.state.value.commandUncertain); assertTrue(store.value.pendingCommands.isEmpty())
        c.draft("Can edit after refusal"); assertEquals("Can edit after refusal", c.state.value.draft); assertEquals(1, api.sent.size); c.background()
    }
    @Test fun commandFinishingAfterChatSwitchCannotClearAnotherDraft() = runTest {
        val api = object : ComposerApi() {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sent += body; withContext(NonCancellable) { delay(100) }; return CommandResult(body.operationId, "accepted", "send") }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "First draft", "chat-02" to "Second draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.send(); runCurrent(); c.select("chat-02"); runCurrent()
        advanceTimeBy(120); runCurrent(); assertEquals("chat-02", c.state.value.selectedId); assertEquals("Second draft", c.state.value.draft); assertEquals(null, store.value.drafts["chat-01"]); c.background()
    }
    @Test fun revokedAuthorizationDuringSendWipesPrivatePendingState() = runTest {
        val api = object : ComposerApi() {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult = throw ApiFailure(401, "Revoked", code = "device_revoked")
            override suspend fun refresh(token: String, operationId: String): Session = throw ApiFailure(401, "Revoked", code = "device_revoked")
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Private draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.send(); runCurrent()
        assertNull(c.state.value.session); assertNull(store.value.session); assertTrue(store.value.pendingCommands.isEmpty()); assertTrue(store.value.drafts.isEmpty()); c.background()
    }
    @Test fun largerUploadRetryPreservesOperationDraftAndExplicitSend() = runTest {
        val operations = mutableListOf<String>()
        val api = object : ComposerApi() {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                operations += operationId; assertEquals(3 * 1024 * 1024L, source.size)
                progress(512 * 1024L)
                if (operations.size == 1) throw ApiFailure(503, "Synthetic interrupted upload", true)
                return Attachment("large-file", source.name, source.mimeType, source.size!!, Long.MAX_VALUE)
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep this draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.attach(AttachmentSource("large.bin", "application/octet-stream", 3 * 1024 * 1024L) { error("Controller must delegate streaming, not buffer the document") }); runCurrent()
        val failed = c.state.value.attachments.single(); assertNotNull(failed.error); assertEquals(512 * 1024L, failed.uploadedBytes)
        c.send(); runCurrent(); assertTrue(api.sent.isEmpty()); assertEquals("Keep this draft", c.state.value.draft)
        c.retryAttachment(failed.id); runCurrent()
        assertEquals(2, operations.size); assertEquals(operations[0], operations[1]); assertNull(c.state.value.attachments.single().error)
        assertEquals(3 * 1024 * 1024L, store.value.attachments["chat-01"]!!.single().size); assertTrue(api.sent.isEmpty())
        c.send(); runCurrent(); assertEquals(listOf("large-file"), api.sent.single().attachmentIds); c.background()
    }
    @Test fun statusIsReadOnlyAndAnErrorNeverReusesOldCapacityAsCurrent() = runTest {
        var fail = false
        val api = object : ComposerApi() {
            override suspend fun sessionStatus(token: String, id: String): SessionStatusPage {
                if (fail) throw ApiFailure(503, "Synthetic usage outage", true)
                return SessionStatusPage(threadId = id, context = ContextUsage(50000, 200000, 150000, 25.0), observedAt = 1000)
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Keep status draft")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.openSessionStatus(); runCurrent(); assertEquals(25.0, c.state.value.sessionStatus!!.context.usedPercent!!, 0.0)
        fail = true; c.refreshSessionStatus(); runCurrent(); assertNull(c.state.value.sessionStatus); assertNotNull(c.state.value.sessionStatusError)
        fail = false; c.refreshSessionStatus(); runCurrent(); assertNotNull(c.state.value.sessionStatus)
        assertTrue(api.sent.isEmpty()); assertEquals("Keep status draft", c.state.value.draft)
        c.background(); assertNull(c.state.value.sessionStatus); assertFalse(c.state.value.sessionStatusVisible)
    }
    @Test fun aLateStatusReplyCannotPopulateAnotherChatOrReopenItsSheet() = runTest {
        val gate = CompletableDeferred<Unit>()
        val api = object : ComposerApi() {
            override suspend fun sessionStatus(token: String, id: String): SessionStatusPage {
                if (id == "chat-01") withContext(NonCancellable) { gate.await() }
                return SessionStatusPage(threadId = id, context = if (id == "chat-01") ContextUsage(50000, 200000, 150000, 25.0) else ContextUsage(160000, 200000, 40000, 80.0), observedAt = 1000)
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.openSessionStatus(); runCurrent(); assertTrue(c.state.value.sessionStatusBusy)
        c.select("chat-02"); runCurrent(); assertFalse(c.state.value.sessionStatusVisible); assertNull(c.state.value.sessionStatus)
        c.openSessionStatus(); runCurrent(); gate.complete(Unit); runCurrent()
        assertEquals("chat-02", c.state.value.sessionStatus?.threadId); assertEquals(80.0, c.state.value.sessionStatus!!.context.usedPercent!!, 0.0)
        c.background()
    }

    @Test fun workingDirectoryCopyDropsALateReplyEvenAfterReturningToTheSameChat() = runTest {
        val gate = CompletableDeferred<Unit>()
        val requested = CompletableDeferred<String>()
        val api = object : FakeApi() {
            override suspend fun workingDirectory(token: String, id: String): String {
                requested.complete(id)
                gate.await()
                return if (id == "chat-01") "/work/first" else "/work/second"
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent()
        val pending = async { runCatching { controller.readSelectedWorkingDirectory("chat-01") } }
        runCurrent()
        assertEquals("chat-01", requested.await())
        controller.select("chat-02")
        runCurrent()
        controller.select("chat-01")
        runCurrent()
        gate.complete(Unit)
        assertTrue(pending.await().exceptionOrNull() is CancellationException)
        assertEquals("/work/first", controller.readSelectedWorkingDirectory("chat-01"))
        controller.background()
    }
    @Test fun pendingDeliveryPayloadsTakeStoragePriorityOverDisposableSnapshots() {
        val text = "\u0000".repeat(16_000)
        val drafts = (1..20).associate { "chat-$it" to text }
        val pending = drafts.mapValues { (id, value) -> PendingCommand(id, "send", MessageRequest(id, value)) }
        val snapshots = drafts.mapValues { (id, _) -> Snapshot(sampleHistory(id).copy(turns = listOf(Turn("turn", "completed", null, listOf(Message("message", "assistant", "x".repeat(120_000)))))), 1000) }
        val bounded = boundSavedState(SavedState(drafts = drafts, pendingCommands = pending, snapshots = snapshots), 1000)
        assertEquals(pending, bounded.pendingCommands); assertEquals(drafts, bounded.drafts)
        assertTrue(bounded.snapshots.size < snapshots.size); assertTrue(WireJson.encodeToString(bounded).toByteArray().size < 5 * 1024 * 1024)
    }
    @Test fun expiredAttachmentNeverSilentlyDisappearsFromARequestOrRestoredDraft() = runTest {
        var clock = 1000L
        val attachment = Attachment("file-one", "example.txt", "text/plain", 5, 1500)
        val api = ComposerApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Use this file"), attachments = mapOf("chat-01" to listOf(attachment))))
        val c = MobileController({ api }, store, backgroundScope) { clock }; runCurrent(); c.foreground(); runCurrent()
        assertNull(c.state.value.attachments.single().error); clock = 2000
        c.send(); runCurrent(); assertTrue(api.sent.isEmpty()); assertNotNull(c.state.value.attachments.single().error); assertEquals("Use this file", c.state.value.draft)
        c.background(); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope) { clock }; runCurrent(); restored.foreground(); runCurrent()
        assertEquals("example.txt", restored.state.value.attachments.single().name); assertNotNull(restored.state.value.attachments.single().error)
        restored.send(); runCurrent(); assertTrue(api.sent.isEmpty())
        restored.removeAttachment("file-one"); restored.send(); runCurrent(); assertEquals(1, api.sent.size); assertTrue(api.sent.single().attachmentIds.isEmpty()); restored.background()
    }
    @Test fun pluginOutagePreservesSelectionAndModelsUntilExplicitRemoval() = runTest {
        var unavailable = true
        val api = object : ComposerApi() {
            override suspend fun composer(token: String, id: String): ComposerOptions {
                val normal = super.composer(token, id)
                if (!unavailable) return normal
                return normal.copy(plugins = emptyList(), pluginsAvailable = false, pluginsUnavailableReason = "Plugins temporarily unavailable")
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01",
            drafts = mapOf("chat-01" to "Keep my draft"), composerSelections = mapOf("chat-01" to ComposerSelection("model-a", "high", pluginIds = listOf("plugin-a")))))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        assertEquals(listOf("plugin-a"), c.state.value.selectedPluginIds)
        assertEquals(2, c.state.value.composer!!.models.size)
        c.model("model-b"); assertEquals("low", c.state.value.selectedEffort)
        c.send(); runCurrent(); assertTrue(api.sent.isEmpty()); assertFalse(c.state.value.pendingSend)
        assertEquals("Keep my draft", c.state.value.draft); assertTrue(c.state.value.composerError!!.contains("Plugins"))
        c.togglePlugin("plugin-a"); assertTrue(c.state.value.selectedPluginIds.isEmpty())
        c.send(); runCurrent(); assertEquals("model-b", api.sent.single().model); assertEquals("low", api.sent.single().effort)
        assertTrue(api.sent.single().pluginIds.isEmpty()); assertEquals("queue", api.sent.single().delivery)
        unavailable = false; c.refreshComposer(); runCurrent(); c.togglePlugin("plugin-a")
        assertEquals(listOf("plugin-a"), c.state.value.selectedPluginIds); c.background()
    }
    @Test fun pluginCatalogPredispatchRefusalDoesNotCreateAnUncertainCommand() = runTest {
        var refusalCode = "plugin_catalog_unavailable"
        val api = object : ComposerApi() {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                throw ApiFailure(if (refusalCode == "composer_settings_conflict") 409 else 503, "Settings temporarily unavailable", true, refusalCode)
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Retain request")))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        c.send(); runCurrent(); assertFalse(c.state.value.pendingSend); assertFalse(c.state.value.commandUncertain)
        assertEquals("Retain request", c.state.value.draft); assertTrue(store.value.pendingCommands.isEmpty())
        refusalCode = "composer_settings_conflict"; c.send(); runCurrent()
        assertFalse(c.state.value.pendingSend); assertFalse(c.state.value.commandUncertain)
        assertEquals("Retain request", c.state.value.draft); assertTrue(store.value.pendingCommands.isEmpty()); c.background()
    }
    @Test fun pluginSelectionRejectsNinthChoiceWithoutLosingExistingChoices() = runTest {
        val api = object : ComposerApi() {
            override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(plugins = (1..9).map { ComposerPlugin("plugin-$it", "Plugin $it") })
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        (1..9).forEach { c.togglePlugin("plugin-$it") }
        assertEquals((1..8).map { "plugin-$it" }, c.state.value.selectedPluginIds); assertNotNull(c.state.value.composerError)
        c.togglePlugin("plugin-1"); c.togglePlugin("plugin-9")
        assertEquals((2..9).map { "plugin-$it" }, c.state.value.selectedPluginIds); assertNull(c.state.value.composerError); c.background()
    }
    @Test fun newMessagesOmitModeWhileOldPendingPayloadsKeepTheirExactMode() = runTest {
        val legacyPayload = """{"operationId":"old-operation","text":"Old draft","model":null,"effort":null,"mode":"plan","pluginIds":[],"attachmentIds":[]}"""
        val old = WireJson.decodeFromString<MessageRequest>(legacyPayload)
        assertEquals(legacyPayload, WireJson.encodeToString(old))
        val api = ComposerApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "New draft"), composerSelections = mapOf("chat-01" to ComposerSelection(mode = "plan"))))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent(); c.send(); runCurrent()
        assertFalse("New sends inherit the PC mode, including after restoring an old Plan selection", WireJson.encodeToString(api.sent.single()).contains("\"mode\""))
        c.background()
        val legacyStore = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to old.text),
            pendingCommands = mapOf("chat-01" to PendingCommand(old.operationId, "send", old))))
        val restored = MobileController({ api }, legacyStore, backgroundScope) { 1000 }; runCurrent(); restored.foreground(); runCurrent(); restored.send(); runCurrent()
        assertEquals(legacyPayload, WireJson.encodeToString(api.sent.last())); restored.background()
    }
    @Test fun projectSearchIsDebouncedPagedAndDoesNotReplaceTheSavedUnfilteredCatalog() = runTest {
        val queries = mutableListOf<Pair<String?, String?>>()
        val api = object : ProjectActivityApi() {
            override suspend fun projects(token: String, cursor: String?, revision: String?, query: String?): Reply<ProjectPage> {
                queries += query to cursor
                if (query == null) return super.projects(token, cursor, revision, query)
                if (query == "missing") return Reply(ProjectPage(1, emptyList(), revision = query, observedAt = 1000))
                return Reply(ProjectPage(1, listOf(Project(if (cursor == null) "gamma" else "gamma-2", "Later project $query")),
                    if (cursor == null) "search-next" else null, "search-$query-$cursor", 1000))
            }
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        val unfiltered = store.value.projects
        c.searchProjects("g"); advanceTimeBy(100); c.searchProjects("ga"); advanceTimeBy(100); c.searchProjects("gamma")
        advanceTimeBy(300); runCurrent()
        assertEquals(listOf("gamma"), queries.mapNotNull { it.first }); assertEquals("gamma", c.state.value.projects!!.projects.single().id)
        c.moreProjects(); runCurrent(); assertEquals(2, c.state.value.projects!!.projects.size)
        assertEquals("gamma" to "search-next", queries.last()); assertEquals(unfiltered, store.value.projects)
        c.selectProject("gamma"); runCurrent(); assertEquals("chat-01", c.state.value.selectedId)
        c.selectProject(null); c.searchProjects("missing"); advanceTimeBy(300); runCurrent(); assertTrue(c.state.value.projects!!.projects.isEmpty())
        c.searchProjects(""); advanceTimeBy(300); runCurrent(); assertEquals(listOf("alpha", "beta"), c.state.value.projects!!.projects.map { it.id })
        c.background()
    }
    @Test fun lateProjectSearchCannotReplaceANewerQueryAndDebounceStopsInBackground() = runTest {
        val queries = mutableListOf<String?>()
        val api = object : ProjectActivityApi() {
            override suspend fun projects(token: String, cursor: String?, revision: String?, query: String?): Reply<ProjectPage> {
                queries += query
                if (query == null) return super.projects(token, cursor, revision, query)
                withContext(NonCancellable) { delay(if (query == "old") 1000 else 10) }
                return Reply(ProjectPage(1, listOf(Project(query, query)), revision = query, observedAt = 1000))
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session())), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.searchProjects("old"); advanceTimeBy(300); runCurrent()
        c.searchProjects("new"); advanceTimeBy(320); runCurrent()
        assertEquals("new", c.state.value.projects!!.projects.single().id)
        advanceTimeBy(1000); runCurrent()
        assertEquals("new", c.state.value.projects!!.projects.single().id); assertFalse(c.state.value.projectsBusy)
        c.searchProjects("background"); c.background(); advanceTimeBy(500); runCurrent()
        assertFalse(queries.contains("background"))
        c.foreground(); runCurrent(); advanceTimeBy(20); runCurrent()
        assertEquals("background", c.state.value.projects!!.projects.single().id)
        c.searchProjects("logout"); c.logout(); runCurrent(); advanceTimeBy(500); runCurrent()
        assertFalse(queries.contains("logout")); assertNull(c.state.value.projects)
    }
    @Test fun projectCatalogAndFilteredPaginationStayIndependentFromTheOpenChat() = runTest {
        val api = ProjectActivityApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        assertEquals(listOf("alpha", "beta"), c.state.value.projects!!.projects.map { it.id })
        c.moreProjects(); runCurrent(); assertEquals(listOf("alpha", "beta", "gamma"), c.state.value.projects!!.projects.map { it.id })
        val global = c.state.value.catalog
        c.selectProject("alpha"); runCurrent()
        assertEquals(Triple("alpha", false, null), api.projectRequests.last()); assertEquals(10, c.state.value.projectChats!!.recent.size)
        assertEquals("chat-01", c.state.value.selectedId); assertEquals(global, c.state.value.catalog)
        c.moreProjectChats(); c.moreProjectChats(); advanceTimeBy(40); runCurrent()
        assertEquals(11, c.state.value.projectChats!!.recent.size); assertEquals(1, api.projectRequests.count { it.third == "alpha-next" })
        c.select("alpha-11"); runCurrent(); c.selectProject(PROJECTLESS_FILTER); runCurrent()
        assertEquals(Triple(null, true, null), api.projectRequests.last()); assertEquals("free-chat", c.state.value.projectChats!!.recent.single().id)
        assertEquals("alpha-11", c.state.value.selectedId); assertEquals("Alpha 11", c.state.value.selectedChat!!.title)
        c.selectProject(null); runCurrent(); assertNull(c.state.value.projectChats); assertEquals(global, c.state.value.catalog); c.background()
    }
    @Test fun lateProjectResponsesCannotReplaceTheCurrentFilterOrReappearAfterLogout() = runTest {
        val api = object : ProjectActivityApi() {
            var alpha = 0
            override suspend fun projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String?, revision: String?): Reply<ChatPage> {
                val version = if (projectId == "alpha") ++alpha else 0
                withContext(NonCancellable) { delay(if (version == 1) 300 else 10) }
                return Reply(ChatPage(1, emptyList(), listOf(Chat("$projectId-$version", "Result $version", 1, "idle", projectId = projectId)), revision = "result-$version", observedAt = 1000, activityCoverage = "complete"))
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session())), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.selectProject("alpha"); runCurrent(); c.selectProject("beta"); runCurrent(); c.selectProject("alpha"); runCurrent()
        advanceTimeBy(400); runCurrent(); assertEquals("alpha", c.state.value.selectedProjectId); assertEquals("alpha-2", c.state.value.projectChats!!.recent.single().id)
        c.selectProject("beta"); runCurrent(); c.logout(); runCurrent(); advanceTimeBy(20); runCurrent()
        assertNull(c.state.value.session); assertNull(c.state.value.projects); assertNull(c.state.value.projectChats)
    }
    @Test fun realActivityUpdatesAndRetainsAStaleSnapshotOnFailureAndProcessRestore() = runTest {
        val api = ProjectActivityApi(); val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); runCurrent()
        assertTrue(c.state.value.activityCurrent); assertEquals("source-tool", c.state.value.activity!!.items.single().id)
        api.activityFail = true; c.refreshActivity(); runCurrent()
        assertFalse(c.state.value.activityCurrent); assertNotNull(c.state.value.activityError); assertEquals("running", c.state.value.activity!!.items.single().status)
        assertEquals("Up to date", c.state.value.freshness)
        api.activityFail = false; api.activityPhase = "idle"; c.refreshActivity(); runCurrent()
        assertEquals("completed", c.state.value.activity!!.items.single().status); assertNull(c.state.value.activityError)
        c.background(); advanceTimeBy(150); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent()
        assertEquals("completed", restored.state.value.activity!!.items.single().status); assertFalse(restored.state.value.activityCurrent); assertTrue(api.sent.isEmpty())
    }
    @Test fun lateActivityFromAnEarlierVisitCannotReplaceAReopenedChat() = runTest {
        val api = object : ProjectActivityApi() {
            var a = 0
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                val version = if (id == "chat-01") ++a else 0
                withContext(NonCancellable) { delay(if (version == 1) 300 else 10) }
                return Reply(ActivityPage(1, id, phase = "running", items = listOf(ActivityItem("item-$version", "plan", "Plan", "Step $version", "running")), revision = "v$version", observedAt = 1000))
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.select("chat-02"); runCurrent(); c.select("chat-01"); runCurrent(); advanceTimeBy(400); runCurrent()
        assertEquals("chat-01", c.state.value.activity!!.threadId); assertEquals("v2", c.state.value.activity!!.revision); c.background()
    }
    @Test fun revokedActivityAuthorizationClearsItsOwnJobAndAllPrivateCaches() = runTest {
        val api = object : ProjectActivityApi() {
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> = throw ApiFailure(401, "Revoked", code = "device_revoked")
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Private draft"), theme = "light"))
        val c = MobileController({ api }, store, backgroundScope) { 1000 }; runCurrent(); c.foreground(); advanceTimeBy(50); runCurrent()
        assertNull(c.state.value.session); assertNull(store.value.session); assertNull(store.value.projects); assertTrue(store.value.activities.isEmpty()); assertTrue(store.value.projectCatalogs.isEmpty()); assertTrue(store.value.drafts.isEmpty()); assertEquals("light", store.value.theme)
    }
    @Test fun unavailableProjectsAndActivityDoNotStartReads() = runTest {
        val capabilities = Capabilities(projects = false, activity = false)
        val api = object : FakeApi() {
            var unavailableReads = 0
            override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", capabilities)
            override suspend fun projects(token: String, cursor: String?, revision: String?, query: String?): Reply<ProjectPage> {
                unavailableReads++
                throw ApiFailure(501, "Projects unavailable")
            }
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                unavailableReads++
                throw ApiFailure(501, "Activity unavailable")
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session().copy(capabilities = capabilities), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); c.refreshProjects(); c.refreshActivity(); runCurrent()
        assertEquals(0, api.unavailableReads); assertNotNull(c.state.value.history)
        assertNull(c.state.value.projects); assertNull(c.state.value.activity); assertNull(c.state.value.projectsError); assertNull(c.state.value.activityError); c.background()
    }
    @Test fun newReadCachesShareTheExistingPrivateDiskBudgetAndExpiry() {
        val time = 90_000_000L
        val drafts = (1..20).associate { "chat-$it" to "界".repeat(16_000) }
        val pending = drafts.mapValues { (id, text) -> PendingCommand(id, "send", MessageRequest(id, text, mode = "plan")) }
        val activities = (1..50).associate { n -> "chat-$n" to ActivitySnapshot(ActivityPage(1, "chat-$n", phase = "running",
            items = (1..10).map { ActivityItem("item-$it", "tool", "Read file", "界".repeat(2048), "running") }, revision = "r$n", observedAt = time), time) }
        val expired = ActivitySnapshot(ActivityPage(1, "expired", phase = "idle", items = emptyList(), revision = "old", observedAt = 0), 0)
        val catalogs = (1..50).associate { "project-$it" to CatalogSnapshot(ChatPage(1, emptyList(), listOf(Chat("chat-$it", "Title", time, "idle", projectId = "project-$it")), revision = "r$it", observedAt = time, activityCoverage = "complete"), time) }
        val bounded = boundSavedState(SavedState(drafts = drafts, pendingCommands = pending, activities = activities + ("expired" to expired), projectCatalogs = catalogs), time)
        assertEquals(pending, bounded.pendingCommands); assertEquals(drafts, bounded.drafts)
        assertTrue(bounded.activities.size <= 20); assertTrue(bounded.projectCatalogs.size <= 20); assertFalse(bounded.activities.containsKey("expired"))
        assertTrue(WireJson.encodeToString(bounded).toByteArray(Charsets.UTF_8).size < 5 * 1024 * 1024)
        val legacy = WireJson.decodeFromString<SavedState>("""{"schemaVersion":1,"drafts":{"chat-01":"Preserved"}}""")
        assertEquals("Preserved", legacy.drafts["chat-01"]); assertNull(legacy.projects); assertTrue(legacy.activities.isEmpty())
    }
    @Test fun activityRetriesAreBoundedWhileHistoryRemainsAvailable() = runTest {
        val api = ProjectActivityApi().apply { activityFail = true }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 + testScheduler.currentTime }
        runCurrent(); c.foreground(); advanceTimeBy(60_000); runCurrent()
        assertEquals(6, api.activityReads); assertEquals("Up to date", c.state.value.freshness); assertNotNull(c.state.value.activityError)
        api.activityFail = false; advanceTimeBy(15001); runCurrent()
        assertEquals(7, api.activityReads); assertTrue(c.state.value.activityCurrent); c.background()
    }
    @Test fun activityKeepsRefreshingAfterHistoryExhaustsItsRetries() = runTest {
        val api = ProjectActivityApi().apply { fail = true }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); advanceTimeBy(4000); runCurrent()
        assertEquals(3, api.reads); assertNotNull(c.state.value.historyError); assertEquals("running", c.state.value.activity!!.phase)
        api.activityPhase = "idle"; advanceTimeBy(6000); runCurrent()
        assertEquals("idle", c.state.value.activity!!.phase); assertTrue(c.state.value.activityCurrent)
        assertEquals("completed", c.state.value.activity!!.items.single().status); assertEquals(4, api.reads)
        c.background(); val activityReads = api.activityReads; advanceTimeBy(15_000); runCurrent()
        assertEquals(activityReads, api.activityReads); assertFalse(c.state.value.activityCurrent); assertTrue(api.sent.isEmpty())
    }
    @Test fun independentActivityPollingHonorsRateLimitBackoff() = runTest {
        val api = object : ProjectActivityApi() {
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
                activityReads++; throw ApiFailure(429, "Please wait", true)
            }
        }
        val c = MobileController({ api }, MemoryStore(SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01")), backgroundScope) { 1000 + testScheduler.currentTime }
        runCurrent(); c.foreground(); runCurrent(); assertEquals(1, api.activityReads)
        advanceTimeBy(59_999); runCurrent(); assertEquals(1, api.activityReads)
        advanceTimeBy(2); runCurrent(); assertEquals(2, api.activityReads); assertFalse(c.state.value.activityCurrent); c.background()
    }
    @Test fun currentSendsInheritModeAndSavedCommandsReplayExactly() = runTest {
        val api = object : ComposerApi() {
            var canSend = false
            override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(canSend = canSend, unavailableReason = if (canSend) null else "Synthetic unavailable composer")
        }
        val base = SavedState(serverUrl = "https://example.com", session = session(), selectedId = "chat-01", drafts = mapOf("chat-01" to "Draft"))
        val store = MemoryStore(base); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent(); assertFalse(c.state.value.composer!!.canSend)
        c.send(); runCurrent()
        assertEquals("Synthetic unavailable composer", c.state.value.composerError)
        assertTrue(api.sent.isEmpty()); assertEquals("Draft", c.state.value.draft); assertTrue(store.value.pendingCommands.isEmpty())
        api.canSend = true; c.refreshComposer(); runCurrent(); c.send(); runCurrent()
        assertNull(api.sent.single().mode); assertEquals("queue", api.sent.single().delivery); c.background()
        val oldMessage = MessageRequest("legacy-operation", "Draft", mode = "plan")
        val legacyStore = MemoryStore(base.copy(pendingCommands = mapOf("chat-01" to PendingCommand(oldMessage.operationId, "send", oldMessage))))
        val legacy = MobileController({ api }, legacyStore, backgroundScope) { 1000 }; runCurrent(); legacy.foreground(); runCurrent(); legacy.send(); runCurrent()
        assertEquals(2, api.sent.size); assertEquals(WireJson.encodeToString(oldMessage), WireJson.encodeToString(api.sent.last()))
        assertTrue(legacyStore.value.pendingCommands.isEmpty()); legacy.background()
    }
    @Test fun serializedCSharpNativeChatContractAllowsAndroidComposerAndInheritedSend() = runTest {
        val fixture = WireJson.decodeFromString<CSharpChatWireCase>(javaClass.classLoader!!.getResource("csharp-chat.json")!!.readText())
        assertTrue(fixture.capabilities.commands)
        assertTrue(fixture.capabilities.messageQueue); assertTrue(fixture.composer.canSend)
        val api = object : ComposerApi() {
            override suspend fun identity(token: String) = Identity(1, "test-server", "account-a", fixture.capabilities)
            override suspend fun composer(token: String, id: String) = fixture.composer
        }
        val store = MemoryStore(SavedState(serverUrl = "https://example.com", session = session().copy(capabilities = fixture.capabilities), selectedId = "chat-01", drafts = mapOf("chat-01" to "C# contract draft")))
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent(); assertTrue(controller.state.value.composer!!.canSend)
        controller.send(); runCurrent(); assertEquals("C# contract draft", api.sent.single().text); assertNull(api.sent.single().mode)
        assertTrue(store.value.pendingCommands.isEmpty()); assertEquals("", controller.state.value.draft); controller.background()
    }
}
