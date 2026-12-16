package dev.codex.mobile

import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import java.io.IOException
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
        val sends = AtomicInteger()
        val peer = object : MobileApi by reference {
            override suspend fun identity(token: String) = reference.identity(token).copy(capabilities = session.capabilities)
            override suspend fun newComposer(token: String) = reference.composer(token, thread.id)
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
            compose.onNodeWithTag("send-message").assertIsNotEnabled()
            retry.assertDoesNotExist()

            releaseCreation.complete(Unit)
            compose.waitUntil(5000) { sendStarted.isCompleted }
            val pending = requireNotNull(controller.newChatDrafts.value.active?.message)
            assertTrue(controller.newChatDrafts.value.busy)
            compose.onNodeWithTag("send-message").assertIsNotEnabled()
            retry.assertDoesNotExist()

            loseSendReply.complete(Unit)
            compose.waitUntil(5000) { !controller.newChatDrafts.value.busy }
            retry.assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { receiptRequested.get() != null }
            assertEquals(pending, receiptRequested.get())
            retry.assertDoesNotExist()
            releaseReceipt.complete(Unit)
            compose.waitUntil(5000) { controller.newChatDrafts.value.active == null }
            assertEquals(1, sends.get())
        } finally {
            compose.runOnIdle { controller.background() }
            scope.cancel()
        }
    }
}
