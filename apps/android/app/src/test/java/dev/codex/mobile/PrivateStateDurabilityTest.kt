package dev.codex.mobile

import java.io.IOException
import kotlinx.coroutines.*
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

/** Uses the production retention function and a serialization round trip, unlike a lossless memory store. */
private class BoundedPrivateStore(var value: SavedState = SavedState()) : PrivateStore {
    var refuse = false
    override suspend fun load() = WireJson.decodeFromString<SavedState>(WireJson.encodeToString(value))
    override suspend fun save(value: SavedState) {
        if (refuse) throw IOException("Synthetic private storage refusal")
        val retained = privateStateForWrite(value, 1000)
        val encoded = WireJson.encodeToString(retained)
        if (encoded.toByteArray().size >= 5 * 1024 * 1024 - 64) throw PrivateStateCapacityException()
        this.value = WireJson.decodeFromString(encoded)
    }
}

@OptIn(ExperimentalCoroutinesApi::class)
class PrivateStateDurabilityTest {
    private fun history(id: String, text: String = "result") = HistoryPage(1, id,
        listOf(Turn("turn-$id", "completed", null, listOf(Message("answer", "assistant", text)))), null, "revision", 1000)

    @Test fun revisitingTheOldestOfTwentyOneDraftsPreservesEveryUnsentDraftOnReopen() = runTest {
        val drafts = (1..21).associate { "chat-$it" to "Unsent draft $it" }.toMutableMap()
        drafts["chat-1"] = "Edited selected draft"
        val disk = BoundedPrivateStore()
        val repository = PrivateStateRepository(disk, { 1000 })
        repository.value = SavedState(selectedId = "chat-1", drafts = drafts)
        repository.persist()
        val reopened = PrivateStateRepository(disk, { 1000 }).restore()
        assertEquals(drafts, reopened.drafts)
    }

    @Test fun committingAnAttachmentToAnOldChatRetainsItsMetadataAndUnrelatedDraftsOnReopen() = runTest {
        val old = Attachment("original", "original.txt", "text/plain", 3, Long.MAX_VALUE)
        val attachments = (1..21).associate { "chat-$it" to listOf(old.copy(id = "file-$it")) }
        val disk = BoundedPrivateStore()
        val repository = PrivateStateRepository(disk, { 1000 })
        repository.value = SavedState(selectedId = "chat-1", attachments = attachments, drafts = mapOf("chat-1" to "Keep draft"))
        repository.commitAttachment("chat-1", old) {}
        val reopened = PrivateStateRepository(disk, { 1000 }).restore()
        assertEquals(attachments["chat-1"]!! + old, reopened.attachments["chat-1"])
        assertEquals(attachments["chat-21"], reopened.attachments["chat-21"])
        assertEquals("Keep draft", reopened.drafts["chat-1"])
    }

    @Test fun liveReadCachesEvictOldChatsWithoutEvictingUserIntent() = runTest {
        val repository = PrivateStateRepository(BoundedPrivateStore(), { 1000 })
        repository.value = SavedState(selectedId = "chat-30", drafts = mapOf("first" to "Keep me"))
        repeat(30) { index ->
            val id = "chat-${index + 1}"
            repository.rememberHistory(id, history(id))
            repository.rememberActivity(id, ActivityPage(1, id, null, "idle", emptyList(), false, "revision", 1000))
        }
        assertTrue(repository.value.snapshots.size <= 20)
        assertTrue(repository.value.activities.size <= 20)
        assertNotNull(repository.historySnapshot("chat-30"))
        assertEquals("Keep me", repository.value.drafts["first"])
    }

    @Test fun liveReadCachesHaveACombinedByteBudgetAndExpireWithoutADiskSave() = runTest {
        var clock = 1000L
        val repository = PrivateStateRepository(BoundedPrivateStore(), { clock })
        repository.value = SavedState(selectedId = "chat-6")
        repeat(6) { index -> val id = "chat-${index + 1}"; repository.rememberHistory(id, history(id, "x".repeat(1024 * 1024))) }
        val retainedBytes = repository.value.snapshots.values.sumOf { WireJson.encodeToString(it).toByteArray().size }
        assertTrue("Live cache retained $retainedBytes bytes", retainedBytes <= 4 * 1024 * 1024)
        assertNotNull(repository.historySnapshot("chat-6"))
        clock += 86_400_001
        assertNull(repository.historySnapshot("chat-6"))
    }

    @Test fun aLossyOrOversizedPrivateWriteRefusesCapacityAndLeavesTheOriginalFileState() = runTest {
        val disk = BoundedPrivateStore(SavedState(drafts = mapOf("original" to "Keep original")))
        for (candidate in listOf(
            SavedState(drafts = mapOf("chat" to "x".repeat(16001))),
            SavedState(drafts = (1..80).associate { "chat-$it" to "\u0000".repeat(16000) }),
            SavedState(pendingCommands = (1..21).associate { "chat-$it" to PendingCommand("operation-$it", "stop") })
        )) {
            try { disk.save(candidate); fail("A lossy write was acknowledged") } catch (_: PrivateStateCapacityException) {}
            assertEquals(mapOf("original" to "Keep original"), disk.load().drafts)
        }
    }

    @Test fun retiredCacheComputationCannotRefillAReplacedPrivateIdentity() = runTest {
        val tasks = ArrayDeque<Runnable>()
        val dispatcher = object : CoroutineDispatcher() {
            override fun dispatch(context: kotlin.coroutines.CoroutineContext, block: Runnable) { tasks.addLast(block) }
        }
        val repository = PrivateStateRepository(BoundedPrivateStore(), { 1000 }, dispatcher)
        val work = backgroundScope.launch { repository.rememberHistory("old", history("old")) }
        runCurrent(); assertTrue(tasks.isNotEmpty())
        repository.value = SavedState(serverUrl = "https://replacement.invalid")
        while (tasks.isNotEmpty()) tasks.removeFirst().run()
        runCurrent(); assertTrue(work.isCompleted)
        assertTrue(repository.value.snapshots.isEmpty())
        assertEquals("https://replacement.invalid", repository.value.serverUrl)
    }

    @Test fun acceptedLastAnswerDoesNotPreventSubsequentPrivateCommits() = runTest {
        val disk = BoundedPrivateStore()
        val repository = PrivateStateRepository(disk, { 1000 })
        repository.value = SavedState(questionDrafts = mapOf("chat" to mapOf("question" to "answer")))
        repository.acceptAnswer("chat", emptyMap(), listOf(AcknowledgedAnswer("question", "turn", "answer")))
        repository.persist()
        val restored = disk.load()
        assertTrue(restored.questionDrafts["chat"].isNullOrEmpty())
        assertEquals("answer", restored.acknowledgedAnswers["chat"]!!.single().answer)
    }

    @Test fun simultaneousHistoryAndActivityAdmissionRetainsBothCurrentSnapshots() = runTest {
        val tasks = ArrayDeque<Runnable>()
        val dispatcher = object : CoroutineDispatcher() {
            override fun dispatch(context: kotlin.coroutines.CoroutineContext, block: Runnable) { tasks.addLast(block) }
        }
        val repository = PrivateStateRepository(BoundedPrivateStore(), { 1000 }, dispatcher)
        repository.value = SavedState(selectedId = "chat")
        val history = backgroundScope.launch { repository.rememberHistory("chat", history("chat")) }
        val activity = backgroundScope.launch { repository.rememberActivity("chat", ActivityPage(1, "chat", null, "idle", emptyList(), false, "activity", 1000)) }
        runCurrent()
        repeat(5) { while (tasks.isNotEmpty()) tasks.removeFirst().run(); runCurrent() }
        assertTrue(history.isCompleted && activity.isCompleted)
        assertNotNull("Parallel optional reads must not starve history caching", repository.historySnapshot("chat"))
        assertNotNull("Parallel optional reads must not starve activity caching", repository.activitySnapshot("chat"))
    }

    @Test fun logoutHidesPrivateUiAndAttemptsRevocationWhenTheLocalClearFails() = runTest {
        val session = Session(1, "server", "host", Capabilities(), "device", "access", "permanent", Long.MAX_VALUE, Long.MAX_VALUE)
        val disk = BoundedPrivateStore(SavedState(serverUrl = "https://example.com", session = session,
            selectedId = "chat", drafts = mapOf("chat" to "Private draft"), snapshots = mapOf("chat" to Snapshot(history("chat"), 1000))))
        var remoteCalls = 0
        val api = object : MobileApi {
            override suspend fun pair(secret: String, operationId: String) = session
            override suspend fun refresh(token: String, operationId: String) = session
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
            override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply<ChatPage>()
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply<HistoryPage>()
            override suspend fun logout(token: String) { remoteCalls++ }
        }
        val uncaught = mutableListOf<Throwable>()
        val owner = CoroutineScope(backgroundScope.coroutineContext + SupervisorJob(backgroundScope.coroutineContext[Job]) + CoroutineExceptionHandler { _, error -> uncaught += error })
        val controller = MobileController({ api }, disk, owner) { 1000 }
        runCurrent(); disk.refuse = true
        controller.logout(); runCurrent()
        assertNull(controller.state.value.session)
        assertNull(controller.state.value.history)
        assertEquals("", controller.state.value.draft)
        assertEquals(1, remoteCalls)
        assertTrue(uncaught.isEmpty())
        assertNotNull(controller.state.value.pairError)
        disk.refuse = false
        controller.logout(); runCurrent()
        assertNull(disk.value.session)
        owner.cancel()
    }
}
