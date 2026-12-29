package dev.codex.mobile

import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import java.io.IOException
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class NewChatDraftFeedbackScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun activeFirstSendShowsProgressAndLostDeliveryOffersExactReceiptRecovery() {
        val reference = ComposerReferenceApi()
        val session = reference.session.copy(capabilities = reference.session.capabilities.copy(createThreads = true))
        val origin = "https://reference.invalid"
        val thread = Chat("created", "New conversation", 1, "idle")
        val creationStarted = CompletableDeferred<Unit>()
        val releaseCreation = CompletableDeferred<Unit>()
        val sendStarted = CompletableDeferred<Unit>()
        val loseSendReply = CompletableDeferred<Unit>()
        val receiptRequested = AtomicReference<MessageRequest>()
        val releaseReceipt = CompletableDeferred<Unit>()
        val releaseHistory = CompletableDeferred<Unit>()
        val sends = AtomicInteger()
        val peer = object : MobileApi by reference {
            override suspend fun identity(token: String) = reference.identity(token).copy(capabilities = session.capabilities)
            override suspend fun newComposer(token: String) = reference.composer(token, thread.id)
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                if (id != thread.id) return reference.history(token, id, cursor, revision)
                releaseHistory.await()
                val message = Message("first-user", "user", "First message")
                val turn = Turn("first-turn", "inProgress", messages = listOf(message), outline = TimelinePage(1, id,
                    "first-turn", listOf(TimelineEvent(message.id, "message", message = message)), revision = "first-outline", observedAt = 1, grouped = true))
                return Reply(HistoryPage(1, id, listOf(turn), revision = "first-history", observedAt = 1))
            }
            override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
                creationStarted.complete(Unit)
                releaseCreation.await()
                return CreateThreadResult(request.operationId, "accepted", "create", thread)
            }
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                check(id == thread.id)
                sends.incrementAndGet()
                sendStarted.complete(Unit)
                loseSendReply.await()
                throw IOException("The first message acknowledgement was lost.")
            }
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult {
                check(id == thread.id)
                receiptRequested.set(body)
                releaseReceipt.await()
                return CommandResult(body.operationId, "accepted", "send")
            }
        }
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = origin, session = session)
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ peer }, store, scope)
        val retry = compose.onNodeWithText(compose.activity.getString(R.string.new_chat_retry))
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(state, controller) }
            }
            compose.runOnIdle { controller.startNewChatDraft(projectFilter = PROJECTLESS_FILTER) }
            compose.waitUntil(5000) { controller.newChatDrafts.value.active?.modelChoice != null }
            compose.onNodeWithTag("draft-input").performTextReplacement("First message")
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()

            compose.waitUntil(5000) { creationStarted.isCompleted }
            assertNotNull(controller.newChatDrafts.value.active?.creation)
            assertTrue(controller.newChatDrafts.value.busy)
            compose.onNodeWithTag("outgoing-message").assertIsDisplayed()
            compose.onNodeWithText("First message").assertIsDisplayed()
            compose.onNodeWithTag("message-sending").assertIsDisplayed()
            compose.onNodeWithTag("send-message").assertIsNotEnabled()
            retry.assertDoesNotExist()
            val localId = requireNotNull(controller.newChatDrafts.value.activeId)
            compose.onNodeWithTag("new-chat-back").assertIsEnabled().performClick()
            compose.onNodeWithTag("new-chat-draft").assertDoesNotExist()
            compose.onNodeWithTag("resume-new-chat-$localId").assertIsDisplayed().assertIsEnabled().performClick()
            compose.onNodeWithTag("message-sending").assertIsDisplayed()

            releaseCreation.complete(Unit)
            compose.waitUntil(5000) { sendStarted.isCompleted }
            val pending = requireNotNull(controller.newChatDrafts.value.active?.message)
            assertTrue(controller.newChatDrafts.value.busy)
            compose.onNodeWithText("First message").assertIsDisplayed()
            compose.onNodeWithTag("send-message").assertIsNotEnabled()
            retry.assertDoesNotExist()

            compose.onNodeWithTag("new-chat-back").assertIsEnabled().performClick()
            compose.onNodeWithTag("resume-new-chat-$localId").assertIsDisplayed()
            loseSendReply.complete(Unit)
            compose.waitUntil(5000) { localId !in controller.newChatDrafts.value.submittingIds }
            compose.onNodeWithTag("resume-new-chat-$localId").assertTextContains(compose.activity.getString(R.string.new_chat_submission_unconfirmed), substring = true).performClick()
            compose.onNodeWithText("First message").assertIsDisplayed()
            compose.onNodeWithTag("outgoing-message-status").assertIsDisplayed()
            retry.assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { receiptRequested.get() != null }
            assertEquals(pending, receiptRequested.get())
            retry.assertDoesNotExist()
            releaseReceipt.complete(Unit)
            compose.waitUntil(5000) { controller.newChatDrafts.value.active == null }
            compose.waitUntil(5000) { controller.state.value.selectedId == thread.id }
            compose.onNodeWithText("First message").assertIsDisplayed()
            compose.onNodeWithTag("outgoing-message-status").assertIsDisplayed()
            releaseHistory.complete(Unit)
            compose.waitUntil(5000) { compose.onAllNodesWithTag("history-message-first-user").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("outgoing-message").assertDoesNotExist()
            compose.onNodeWithText("First message").assertIsDisplayed()
            assertEquals(1, sends.get())
        } finally {
            releaseHistory.complete(Unit)
            compose.runOnIdle { controller.background() }
            scope.cancel()
        }
    }

    @Test fun backgroundAcceptanceLeavesTheNavigationAndReopensTheCreatedChatFromItsLocalRow() {
        val reference = ComposerReferenceApi()
        val session = reference.session.copy(capabilities = reference.session.capabilities.copy(createThreads = true))
        val origin = "https://reference.invalid"
        val thread = Chat("created-background", "New conversation", 2, "idle")
        val creationStarted = CompletableDeferred<Unit>()
        val releaseCreation = CompletableDeferred<Unit>()
        val sendStarted = CompletableDeferred<Unit>()
        val releaseSend = CompletableDeferred<Unit>()
        val releaseHistory = CompletableDeferred<Unit>()
        val sends = AtomicInteger()
        val showCreatedInCatalog = AtomicBoolean(false)
        val peer = object : MobileApi by reference {
            override suspend fun identity(token: String) = reference.identity(token).copy(capabilities = session.capabilities)
            override suspend fun newComposer(token: String) = reference.composer(token, thread.id)
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                val page = requireNotNull(reference.chats(token, cursor, revision).body)
                return if (!showCreatedInCatalog.get()) Reply(page) else Reply(page.copy(recent = listOf(thread) + page.recent, revision = "background-catalog"))
            }
            override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
                creationStarted.complete(Unit)
                releaseCreation.await()
                return CreateThreadResult(request.operationId, "accepted", "create", thread)
            }
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                assertEquals(thread.id, id)
                sends.incrementAndGet()
                sendStarted.complete(Unit)
                releaseSend.await()
                return CommandResult(body.operationId, "accepted", "send")
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                if (id != thread.id) return reference.history(token, id, cursor, revision)
                releaseHistory.await()
                val message = Message("first-background-user", "user", "First background message")
                val turn = Turn("background-turn", "completed", messages = listOf(message), outline = TimelinePage(1, id,
                    "background-turn", listOf(TimelineEvent(message.id, "message", message = message)), revision = "background-outline", observedAt = 2, grouped = true))
                return Reply(HistoryPage(1, id, listOf(turn), revision = "background-history", observedAt = 2))
            }
        }
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = origin, session = session)
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ peer }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(state, controller) }
            }
            compose.runOnIdle { controller.startNewChatDraft(projectFilter = PROJECTLESS_FILTER) }
            compose.waitUntil(5000) { controller.newChatDrafts.value.active?.modelChoice != null }
            compose.onNodeWithTag("draft-input").performTextReplacement("First background message")
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.waitUntil(5000) { creationStarted.isCompleted }
            val id = requireNotNull(controller.newChatDrafts.value.activeId)
            compose.onNodeWithTag("new-chat-back").assertIsEnabled().performClick()
            compose.onNodeWithTag("resume-new-chat-$id").assertIsDisplayed()
            assertNull(controller.newChatDrafts.value.activeId)
            releaseCreation.complete(Unit)
            compose.waitUntil(5000) { sendStarted.isCompleted }
            compose.onNodeWithTag("resume-new-chat-$id").assertIsDisplayed()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("chat-reference-chat").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("chat-reference-chat").assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.selectedId == "reference-chat" }
            releaseSend.complete(Unit)
            compose.waitUntil(5000) { id in controller.newChatDrafts.value.shortcuts && id !in controller.newChatDrafts.value.submittingIds }
            assertNull(controller.newChatDrafts.value.activeId)
            assertEquals("reference-chat", controller.state.value.selectedId)
            compose.onNodeWithTag("chat-switcher").performClick()
            compose.onNodeWithTag("resume-new-chat-$id").assertIsDisplayed().performClick()
            compose.waitUntil(5000) { controller.state.value.selectedId == thread.id }
            compose.onNodeWithTag("outgoing-message").assertIsDisplayed()
            releaseHistory.complete(Unit)
            compose.waitUntil(5000) { compose.onAllNodesWithTag("history-message-first-background-user").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("outgoing-message").assertDoesNotExist()
            showCreatedInCatalog.set(true)
            compose.runOnIdle { controller.foreground(preserveHistory = true) }
            compose.onNodeWithTag("chat-switcher").performClick()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("chat-${thread.id}").fetchSemanticsNodes().isNotEmpty() }
            compose.waitUntil(5000) { id !in controller.newChatDrafts.value.shortcuts }
            compose.onNodeWithTag("resume-new-chat-$id").assertDoesNotExist()
            assertEquals(1, sends.get())
        } finally {
            releaseCreation.complete(Unit); releaseSend.complete(Unit); releaseHistory.complete(Unit)
            compose.runOnIdle { controller.background() }
            scope.cancel()
        }
    }
}
