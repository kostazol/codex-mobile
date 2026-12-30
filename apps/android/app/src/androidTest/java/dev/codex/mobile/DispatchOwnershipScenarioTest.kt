package dev.codex.mobile

import android.content.ContextWrapper
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class DispatchOwnershipScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val capabilities = Capabilities(commands = true, composer = true, messageQueue = true)
    private inner class Peer(name: String, private val retired: Boolean) : MobileApi by ComposerReferenceApi() {
        val session = Session(1, "$name-server", "$name-account", capabilities, "$name-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>(); val job = AtomicReference<Job?>()
        val sends = CopyOnWriteArrayList<MessageRequest>(); val changes = CopyOnWriteArrayList<QueueMutation>()
        var readReceipt: (suspend (MessageRequest) -> CommandResult?)? = null
        private val item = QueueItem("queued-row", MessageRequest("source-operation", "Original queued text", "model-a", "low"), emptyList(), "queued", createdAt = 1, canSendNow = true)
        var queueRows = listOf(item)
        var queueRevision = "queue"
        var sendAction = "send"
        private suspend fun hold() { job.set(currentCoroutineContext().job); entered.complete(Unit); if (retired) withContext(NonCancellable) { release.await() } else release.await() }
        override suspend fun pair(secret: String, operationId: String) = session
        override suspend fun refresh(token: String, operationId: String) = session
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("shared-chat", "Synthetic queued work", 1, "running"), Chat("other", "Other synthetic work", 1, "idle")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
        override suspend fun composer(token: String, id: String) = ComposerOptions(models = listOf(ComposerModel("model-a", "Synthetic model", efforts = listOf("low"), defaultEffort = "low")), selectedModel = "model-a", selectedEffort = "low", canSend = true)
        override suspend fun queue(token: String, id: String, revision: String?) = Reply(QueuePage(1, id, queueRows, queueRevision, 1000, source = "codex"))
        override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sends += body; hold(); return CommandResult(body.operationId, "accepted", sendAction) }
        override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? = readReceipt?.invoke(body)
        override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage { changes += mutation; hold(); return QueuePage(1, id, listOf(item), "changed", 1000, source = "codex") }
        override suspend fun logout(token: String) {}
    }
    private suspend fun store(name: String, peer: Peer): EncryptedStore {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) { override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "dispatch-owner-$name").apply { mkdirs() } }
        return EncryptedStore(isolated).also { it.save(SavedState(serverUrl = "https://old.example.invalid", session = peer.session, selectedId = "shared-chat", drafts = mapOf("shared-chat" to "Old held request"))) }
    }
    private fun captureFailure(name: String, controller: MobileController) {
        val instrumentation = InstrumentationRegistry.getInstrumentation(); val state = controller.state.value
        val directory = instrumentation.targetContext.getExternalFilesDir(null)
        File(directory, "dispatch-owner-$name-failure.txt").writeText("paired=${state.session != null}\nsending=${state.sending}\npendingSend=${state.pendingSend}\nqueueMutating=${state.queueMutating}\npendingMutation=${state.pendingQueueMutation}\nqueueCurrent=${state.queueCurrent}\n")
        UiDevice.getInstance(instrumentation).takeScreenshot(File(directory, "dispatch-owner-$name-failure.png"))
    }
    private fun edit(text: String) {
        compose.onNodeWithTag("queue-more-queued-row").assertIsEnabled().performClick()
        compose.onNodeWithTag("queue-edit-queued-row").assertIsEnabled().performClick()
        compose.onNodeWithTag("draft-input").performTextReplacement(text)
        compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
    }
    private suspend fun exercise(queue: Boolean) {
        val name = if (queue) "mutation" else "command"
        val old = Peer("old", true); val fresh = Peer("new", false); val disk = store(name, old)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ if (it.contains("new")) fresh else old }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent { val state by controller.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, controller) } }
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.composer?.canSend == true && controller.state.value.queueCurrent }
            if (queue) edit("Old held edit") else compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.waitUntil(5000) { old.entered.isCompleted }
            if (!queue) {
                val operationId = old.sends.single().operationId
                compose.onNodeWithTag("queue-outgoing-$operationId").assertIsDisplayed()
                compose.onNodeWithTag("outgoing-message").assertDoesNotExist()
                compose.onNodeWithText("Old held request").assertIsDisplayed()
                compose.onNodeWithTag("queue-outgoing-status-$operationId", useUnmergedTree = true).assertTextEquals(compose.activity.getString(R.string.message_queue_sending))
            }
            compose.runOnIdle { controller.logout() }
            compose.waitUntil(5000) { controller.state.value.let { it.session == null && !it.privateClearBusy && !it.privateClearPending } }
            compose.runOnIdle { controller.pair("https://new.example.invalid", "synthetic-enrollment") }
            compose.waitUntil(5000) { controller.state.value.session?.serverId == fresh.session.serverId }
            compose.runOnIdle { controller.select("shared-chat") }
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.composer?.canSend == true && controller.state.value.queueCurrent }
            val editor = compose.onNodeWithTag("draft-input")
            if (!queue) editor.performClick()
            editor.performTextReplacement("New independent request")
            if (queue) edit("New held edit") else {
                val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
                fun keyboardVisible() = device.executeShellCommand("dumpsys input_method").contains("mInputShown=true")
                compose.waitUntil(5000) { keyboardVisible() }
                assertTrue("The system Back action should close the keyboard", device.pressBack())
                compose.waitUntil(5000) { !keyboardVisible() }
                editor.assertTextEquals("New independent request")
                compose.onNodeWithTag("send-message").assertIsDisplayed().assertIsEnabled().performClick()
            }
            compose.waitUntil(5000) { fresh.entered.isCompleted }
            if (!queue) {
                compose.onNodeWithText("Old held request").assertDoesNotExist()
                compose.onNodeWithTag("queue-outgoing-${fresh.sends.single().operationId}").assertIsDisplayed()
                compose.onNodeWithTag("outgoing-message").assertDoesNotExist()
                compose.onNodeWithText("New independent request").assertIsDisplayed()
            }
            old.release.complete(Unit); compose.waitUntil(5000) { old.job.get()?.isCompleted == true }
            compose.runOnIdle { controller.select("other") }; compose.waitUntil(5000) { controller.state.value.selectedId == "other" }
            compose.runOnIdle { controller.select("shared-chat") }
            compose.waitUntil(5000) { controller.state.value.selectedId == "shared-chat" && controller.state.value.composer?.canSend == true }
            compose.runOnIdle { if (queue) controller.retryQueueMutation() else controller.send() }
            assertEquals(1, if (queue) fresh.changes.size else fresh.sends.size)
            assertTrue(if (queue) controller.state.value.queueMutating else controller.state.value.sending)
            assertEquals("New independent request", controller.state.value.draft)
            val saved = disk.load()
            assertEquals(fresh.session, saved.session)
            if (queue) assertEquals(fresh.changes.single(), saved.pendingQueueMutations["shared-chat"]?.request)
            else assertEquals(fresh.sends.single(), saved.pendingCommands["shared-chat"]?.message)
        } catch (failure: Throwable) { runCatching { captureFailure(name, controller) }; throw failure }
        finally { old.release.complete(Unit); fresh.release.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
    @Test fun oldSendCompletionCannotUnlockOrReplayTheNewHostsPendingRequest() = runBlocking { exercise(false) }
    @Test fun oldQueuedEditCompletionCannotUnlockOrReplayTheNewHostsPendingEdit() = runBlocking { exercise(true) }

    @Test fun acceptedImagesBecomeClickableBeforeDelayedHistoryMetadata() = runBlocking {
        val reference = ComposerReferenceApi()
        val session = reference.session.copy(capabilities = reference.session.capabilities.copy(timeline = true, attachments = true, historicalAttachments = true))
        val id = "reference-chat"
        val turnId = "new-live-turn"
        val first = Attachment("4fc2c29e-2840-4b9b-a233-bf650d36eb4f", "First photo.jpg", "image/jpeg", 4, Long.MAX_VALUE)
        val second = Attachment("c4b8e3cb-0ee7-4ee9-9291-85d5e970e8e1", "Second.jpg", "image/jpeg", 4, Long.MAX_VALUE)
        val message = Message("live-user", "user", "Please inspect both pictures", attachments = listOf(
            MessageAttachment("image-a", "live-user", "${first.id}-First_photo.jpg", "image", "image/jpeg", canOpen = true),
            MessageAttachment("image-b", "live-user", "${second.id}-Second.jpg", "image", "image/jpeg", canOpen = true)))
        val root = TimelinePage(1, id, turnId, listOf(TimelineEvent(message.id, "message", message = message)), revision = "live-root", observedAt = 1, grouped = true)
        val turn = Turn(turnId, "inProgress", messages = listOf(message), outline = root)
        val requests = CopyOnWriteArrayList<MessageRequest>()
        val entered = CompletableDeferred<Unit>(); val releaseAck = CompletableDeferred<Unit>()
        val historyEntered = CompletableDeferred<Unit>(); val releaseHistory = CompletableDeferred<Unit>()
        val rootEntered = CompletableDeferred<Unit>(); val releaseRoot = CompletableDeferred<Unit>()
        var accepted = false
        var active = false
        val bitmap = android.graphics.Bitmap.createBitmap(2, 2, android.graphics.Bitmap.Config.ARGB_8888)
        val jpeg = java.io.ByteArrayOutputStream().use { output ->
            bitmap.compress(android.graphics.Bitmap.CompressFormat.JPEG, 90, output); output.toByteArray()
        }
        bitmap.recycle()
        val peer = object : MobileApi by reference {
            override suspend fun identity(token: String) = reference.identity(token).copy(capabilities = session.capabilities)
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                requests += body; entered.complete(Unit); releaseAck.await(); accepted = true; active = true
                return CommandResult(body.operationId, "accepted", "send")
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                if (!accepted) return Reply(HistoryPage(1, id, emptyList(), revision = "before", observedAt = 1))
                historyEntered.complete(Unit); releaseHistory.await()
                return Reply(HistoryPage(1, id, listOf(turn), revision = "after", observedAt = 2))
            }
            override suspend fun activity(token: String, id: String, revision: String?) = Reply(ActivityPage(1, id,
                turnId.takeIf { active }, if (active) "running" else "idle", emptyList(), revision = "activity-$active", observedAt = 1))
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                assertEquals(root.turnId, turnId); rootEntered.complete(Unit); releaseRoot.await(); return Reply(root)
            }
            override suspend fun messageMedia(token: String, id: String, turnId: String, attachment: MessageAttachment, requireActive: () -> Unit): MessageMediaState {
                requireActive(); assertEquals(root.turnId, turnId); assertTrue(attachment in message.attachments)
                return MessageMediaState(body = MessageMediaBody(jpeg, "image/jpeg"))
            }
        }
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://reference.invalid", session = session, selectedId = id,
                drafts = mapOf(id to message.text), attachments = mapOf(id to listOf(first, second)))
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ peer }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent { val state by controller.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, controller) } }
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.let { it.history != null && it.composer?.canSend == true && it.activityCurrent && it.queueCurrent } }
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.waitUntil(5000) { entered.isCompleted }
            compose.onNodeWithTag("message-sending").assertIsDisplayed()
            assertEquals(listOf(first.id, second.id), requests.single().attachmentIds)
            releaseAck.complete(Unit)
            compose.waitUntil(12_000) { historyEntered.isCompleted && rootEntered.isCompleted && !controller.state.value.pendingSend }
            compose.onNodeWithTag("outgoing-message").assertIsDisplayed()
            compose.onNodeWithTag("outgoing-message-status").assertTextEquals(compose.activity.getString(R.string.message_sent_syncing))
            compose.onNodeWithTag("history-message-live-user").assertDoesNotExist()
            releaseRoot.complete(Unit)
            compose.waitUntil(5000) { compose.onAllNodesWithTag("history-message-live-user").fetchSemanticsNodes().isNotEmpty() }
            assertFalse(releaseHistory.isCompleted)
            compose.onNodeWithTag("outgoing-message").assertDoesNotExist()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("message-image-image-a", useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty() &&
                compose.onAllNodesWithTag("message-image-image-b", useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("message-attachment-image-a").performTouchInput { click(center) }
            compose.onNodeWithTag("message-media-preview").assertIsDisplayed()
            compose.onNodeWithTag("message-media-close").performClick()
            compose.runOnIdle { active = false; controller.refreshActivity() }
            compose.waitUntil(5000) { controller.state.value.activityCurrent && controller.state.value.activity?.phase == "idle" }
            compose.onNodeWithTag("outgoing-message").assertIsDisplayed()
            releaseHistory.complete(Unit)
            compose.waitUntil(5000) { controller.state.value.history?.turns?.any { it.id == turnId } == true && controller.outgoingMessages.state.value.isEmpty() }
            compose.onNodeWithTag("history-message-live-user").assertIsDisplayed()
            compose.onNodeWithTag("outgoing-message").assertDoesNotExist()
            assertEquals(1, requests.size)
        } finally {
            releaseAck.complete(Unit); releaseRoot.complete(Unit); releaseHistory.complete(Unit)
            compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin()
        }
    }

    @Test fun activeSubmissionAppearsInEmptyQueueUntilTheExactServerRowArrives() = runBlocking {
        val peer = Peer("outgoing-queue", false).apply { queueRows = emptyList(); sendAction = "queue" }
        val disk = store("outgoing-queue", peer)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ peer }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent { val state by controller.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, controller) } }
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.let { it.composer?.canSend == true && it.queueCurrent && it.catalogCurrent && it.queueUi().working } }
            compose.onNodeWithTag("mobile-queue").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").performTextReplacement("Follow up while the agent is working")
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.waitUntil(5000) { peer.entered.isCompleted }
            val request = peer.sends.single()
            assertEquals("queue", request.delivery)
            assertEquals(true, disk.load().pendingCommands["shared-chat"]?.expectedQueuePreview)
            val tag = "queue-outgoing-${request.operationId}"
            compose.onNodeWithTag(tag).assertIsDisplayed()
            compose.onNodeWithTag("queue-outgoing-status-${request.operationId}", useUnmergedTree = true).assertTextEquals(compose.activity.getString(R.string.message_queue_sending))
            compose.onNodeWithTag("outgoing-message").assertDoesNotExist()
            compose.onNodeWithTag("queue-more-${request.operationId}").assertDoesNotExist()
            compose.onNodeWithTag(tag).performClick()
            compose.onNodeWithTag("queue-outgoing-detail-${request.operationId}").assertIsDisplayed()
            compose.onNodeWithTag("queue-preview-close").performClick()

            peer.release.complete(Unit)
            compose.waitUntil(5000) { !controller.state.value.sending && !controller.state.value.pendingSend }
            compose.onNodeWithTag(tag).assertIsDisplayed()
            compose.onNodeWithTag("queue-outgoing-status-${request.operationId}", useUnmergedTree = true).assertTextEquals(compose.activity.getString(R.string.message_queued_syncing))
            compose.onNodeWithTag(tag).performClick()
            compose.runOnIdle {
                peer.queueRows = listOf(QueueItem("published-row", request, emptyList(), "queued", createdAt = 2))
                peer.queueRevision = "published"
                controller.refreshQueue()
            }
            compose.waitUntil(5000) { controller.state.value.queue?.items?.singleOrNull()?.message?.operationId == request.operationId }
            compose.onNodeWithTag("queue-detail-published-row").assertIsDisplayed()
            compose.onNodeWithTag("queue-preview-close").performClick()
            compose.onNodeWithTag(tag).assertDoesNotExist()
            compose.onNodeWithTag("outgoing-message").assertDoesNotExist()
            compose.onNodeWithTag("queue-item-published-row").assertIsDisplayed()
            compose.onNodeWithTag("queue-more-published-row").assertIsDisplayed()
            assertEquals(1, peer.sends.size)
        } catch (failure: Throwable) {
            runCatching { captureFailure("outgoing-queue", controller) }
            throw failure
        } finally { peer.release.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }

    private suspend fun verifyRestoredReceipt(uncertain: Boolean) {
        val peer = Peer("receipt", false)
        val disk = store("receipt-$uncertain", peer)
        val original = MessageRequest("113f6091-0e3b-466e-b3cc-16839aab701a", "Already queued", delivery = "queue")
        val pending = PendingCommand(original.operationId, "send", original, uncertain = uncertain)
        val newerDraft = "Keep the new draft"
        disk.save(disk.load().copy(
            drafts = mapOf("shared-chat" to newerDraft),
            pendingCommands = mapOf("shared-chat" to pending)
        ))
        val read = CompletableDeferred<MessageRequest>()
        val releaseReceipt = CompletableDeferred<Unit>()
        peer.readReceipt = { payload ->
            read.complete(payload)
            releaseReceipt.await()
            CommandResult(payload.operationId, "accepted", "queue")
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ peer }, disk, scope)
        var displayed by mutableStateOf<ScreenState?>(null)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(displayed ?: state, controller) }
            }
            compose.openRetainedChat()
            compose.runOnIdle { controller.foreground() }
            compose.waitUntil(5000) { read.isCompleted && controller.state.value.composer?.canSend == true }
            assertEquals(original, read.await())
            assertEquals(uncertain, controller.state.value.commandUncertain)
            val button = compose.onNodeWithTag("send-message")
            if (uncertain) {
                button.assertIsNotEnabled()
            } else {
                button.assertIsEnabled()
                compose.runOnIdle { displayed = controller.state.value }
            }
            assertEquals(pending, disk.load().pendingCommands["shared-chat"])

            releaseReceipt.complete(Unit)
            compose.waitUntil(5000) { !controller.state.value.pendingSend && !controller.state.value.commandUncertain }
            if (!uncertain) {
                // Keep the previous frame on screen until its Retry runs.
                button.performClick()
                compose.waitForIdle()
                assertFalse(controller.state.value.pendingSend)
                compose.runOnIdle { displayed = null }
            }
            compose.onNodeWithTag("draft-input").assertTextEquals(newerDraft)
            compose.onNodeWithTag("send-message").assertIsEnabled()
            val saved = disk.load()
            assertNull(saved.pendingCommands["shared-chat"])
            assertEquals(newerDraft, saved.drafts["shared-chat"])
            assertTrue(peer.sends.isEmpty())
        } catch (failure: Throwable) { runCatching { captureFailure("receipt", controller) }; throw failure }
        finally { releaseReceipt.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
    @Test fun chatRefreshSettlesTheExactSavedReceiptAndPreservesTheNewerDraft() = runBlocking { verifyRestoredReceipt(true) }
    @Test fun staleRetryControlCannotSendTheNewerDraftAfterReceipt() = runBlocking { verifyRestoredReceipt(false) }

    @Test fun reviewOfSavedSendWithoutReceiptUnlocksDraftAndFileWithoutResending() = runBlocking {
        val peer = Peer("review", false)
        val disk = store("review", peer)
        val file = Attachment("ba92a88e-4318-43b1-b7b3-743c0fef9dd7", "notes.txt", "text/plain", 5L, Long.MAX_VALUE)
        val original = MessageRequest("e8b86872-8c46-417f-b5f1-0abdece4d647", "Keep this draft",
            attachmentIds = listOf(file.id), delivery = "queue")
        val pending = PendingCommand(original.operationId, "send", original, uncertain = false)
        disk.save(disk.load().copy(
            drafts = mapOf("shared-chat" to original.text),
            attachments = mapOf("shared-chat" to listOf(file)),
            pendingCommands = mapOf("shared-chat" to pending)
        ))
        val read = CompletableDeferred<MessageRequest>()
        peer.readReceipt = { read.complete(it); null }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ peer }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent { val state by controller.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, controller) } }
            compose.openRetainedChat()
            compose.runOnIdle { controller.foreground() }
            compose.waitUntil(5000) { read.isCompleted && controller.state.value.composer?.canSend == true }
            assertEquals(original, read.await())
            val editor = compose.onNodeWithTag("draft-input")
            val review = compose.onNodeWithTag("delivery-reviewed")
            val confirm = compose.onNodeWithTag("delivery-reviewed-confirm")
            val cancel = compose.onNodeWithText(compose.activity.getString(R.string.ui_cancel))
            editor.assertIsNotEnabled()
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.onNodeWithTag("delivery-retry-confirm").assertIsDisplayed()
            cancel.assertIsEnabled().performClick()
            assertTrue(peer.sends.isEmpty())
            review.assertIsDisplayed().assertIsEnabled().performClick()
            confirm.assertIsDisplayed()
            cancel.assertIsEnabled().performClick()
            confirm.assertDoesNotExist()
            editor.assertIsNotEnabled()
            assertEquals(pending, controller.state.value.pendingCommand)
            assertEquals(pending, disk.load().pendingCommands["shared-chat"])

            review.assertIsEnabled().performClick()
            confirm.assertIsEnabled().performClick()
            compose.waitUntil(5000) { !controller.state.value.pendingSend }
            editor.assertIsEnabled().assertTextEquals(original.text)
            compose.onNodeWithTag("remove-attachment-${file.id}").assertIsEnabled()
            compose.onNodeWithTag("send-message").assertIsEnabled()
            withTimeout(5000) { while (disk.load().pendingCommands["shared-chat"] != null) delay(50) }
            val saved = disk.load()
            assertEquals(original.text, saved.drafts["shared-chat"])
            assertEquals(listOf(file), saved.attachments["shared-chat"])
            assertTrue(peer.sends.isEmpty())
            assertTrue(peer.changes.isEmpty())
        } catch (failure: Throwable) { runCatching { captureFailure("review", controller) }; throw failure }
        finally { peer.release.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
}
