package dev.codex.mobile

import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Real capture and native recovery controls with a controlled in-process API failure. */
class DictationRecoveryScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private fun waitTag(tag: String) = compose.waitUntil(15000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun finishRecording() {
        compose.onNodeWithTag("voice-input").performClick()
        compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("voice-duration").fetchSemanticsNode().config[SemanticsProperties.StateDescription].substringBefore(' ').toLong() >= 300 }.getOrDefault(false) }
        compose.onNodeWithTag("voice-stop").performClick()
    }

    @Test fun retryRetainsExactRecordingAndDiscardNeverInsertsOrSends() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val api = RecoveryApi()
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://synthetic.invalid", session = api.session, selectedId = "recovery-chat", drafts = mapOf("recovery-chat" to "Keep this draft"))
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val controller = MobileController({ api }, store, scope, captureFactory = { AndroidPcmCapture(context) })
        try {
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { if (state.ready) ChatComposer(state, controller) }
            }
            compose.runOnIdle { controller.foreground() }
            waitTag("voice-input")
            finishRecording()
            waitTag("voice-error")
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this draft")
            compose.onNodeWithTag("voice-retry").assertIsDisplayed().performClick()
            waitTag("voice-transcribing")
            compose.onNodeWithTag("draft-input").assertDoesNotExist()
            compose.onNodeWithTag("send-message").assertDoesNotExist()
            compose.runOnIdle {
                assertEquals("Keep this draft", controller.state.value.draft)
                assertTrue(store.value.pendingCommands.isEmpty())
                assertEquals(2, api.calls.size)
                assertEquals("Retry must keep the original operation ID", api.calls[0].first, api.calls[1].first)
                assertArrayEquals("Retry must keep the original WAV bytes", api.calls[0].second, api.calls[1].second)
                api.complete.complete(Unit)
            }
            compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals("Keep this draft Recovered dictated text.") }.isSuccess }
            compose.onNodeWithTag("voice-transcribing").assertDoesNotExist()

            finishRecording()
            waitTag("voice-error")
            compose.onNodeWithTag("voice-discard").assertIsDisplayed().performClick()
            compose.onNodeWithTag("voice-error").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals("Keep this draft Recovered dictated text.")
            compose.runOnIdle {
                assertEquals("Discard must not initiate another transcription", 3, api.calls.size)
                assertTrue(store.value.pendingCommands.isEmpty())
            }

            val fullDraft = "a".repeat(15990)
            compose.onNodeWithTag("draft-input").performTextReplacement(fullDraft)
            finishRecording()
            waitTag("voice-error")
            compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals(fullDraft)
            compose.onNodeWithTag("voice-input").assertIsNotEnabled()
            compose.onNodeWithTag("send-message").assertIsNotEnabled()
            compose.onNodeWithTag("draft-input").performTextReplacement("Short draft")
            compose.onNodeWithTag("voice-retry").assertTextEquals("Insert transcript").performClick()
            compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals("Short draft Recovered dictated text.") }.isSuccess }
            compose.runOnIdle { assertEquals("Inserting retained text must not transcribe again", 4, api.calls.size) }
        } finally {
            compose.runOnIdle { controller.background() }
            scope.cancel()
            api.calls.forEach { it.second.fill(0) }
        }
    }

    @Test fun explicitRecordingArrowUsesTheOrdinarySendPath() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val api = RecoveryApi(emptySet()).apply { complete.complete(Unit) }
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://synthetic.invalid", session = api.session, selectedId = "recovery-chat", drafts = mapOf("recovery-chat" to "Keep this draft"))
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val controller = MobileController({ api }, store, scope, captureFactory = { AndroidPcmCapture(context) })
        try {
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { if (state.ready) ChatComposer(state, controller) }
            }
            compose.runOnIdle { controller.foreground() }
            waitTag("voice-input")
            compose.onNodeWithTag("voice-input").performClick()
            compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("voice-duration").fetchSemanticsNode().config[SemanticsProperties.StateDescription].substringBefore(' ').toLong() >= 300 }.getOrDefault(false) }
            compose.onNodeWithTag("voice-finish").assertContentDescriptionEquals("Send recording").performClick()
            compose.waitUntil(15000) { api.sent.size == 1 && controller.state.value.draft.isEmpty() }
            compose.runOnIdle {
                assertEquals(1, api.calls.size)
                assertEquals("Keep this draft Recovered dictated text.", api.sent.single().text)
                assertEquals("queue", api.sent.single().delivery)
                assertTrue(store.value.pendingCommands.isEmpty())
            }
        } finally { compose.runOnIdle { controller.background() }; scope.cancel(); api.calls.forEach { it.second.fill(0) } }
    }

    private class RecoveryApi(private val failingCalls: Set<Int> = setOf(1, 3)) : MobileApi {
        private val capability = Capabilities(dictation = true, composer = true, commands = true, messageQueue = true)
        val session = Session(1, "synthetic-server", "synthetic-account", capability, "synthetic-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val calls = mutableListOf<Pair<String, ByteArray>>()
        val complete = CompletableDeferred<Unit>()
        val sent = mutableListOf<MessageRequest>()
        override suspend fun pair(secret: String, operationId: String) = session
        override suspend fun refresh(token: String, operationId: String) = session
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capability)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("recovery-chat", "Dictation recovery", 0, "idle")), revision = "recovery", observedAt = System.currentTimeMillis(), activityCoverage = "observed"))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "recovery", observedAt = System.currentTimeMillis()))
        override suspend fun composer(token: String, id: String) = ComposerOptions(canSend = true)
        override suspend fun logout(token: String) {}
        override suspend fun queue(token: String, id: String, revision: String?) = Reply(QueuePage(1, id, emptyList(), "empty", System.currentTimeMillis()))
        override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sent += body; return CommandResult(body.operationId, "accepted", "send") }
        override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
            calls += operationId to wav.copyOf()
            if (calls.size in failingCalls) throw ApiFailure(503, "Synthetic transcription unavailable. Your draft has been kept.", retryable = true)
            complete.await()
            return DictationResult(operationId, "Recovered dictated text.")
        }
    }
}
