package dev.codex.mobile

import android.content.ContextWrapper
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class DictationOwnershipScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val capabilities = Capabilities(commands = true, composer = true, messageQueue = true, dictation = true)
    private inner class Peer(name: String, private val held: Boolean = false, private val retired: Boolean = false) : MobileApi by ComposerReferenceApi() {
        val session = Session(1, "$name-server", "$name-account", capabilities, "$name-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val requests = CopyOnWriteArrayList<String>(); val sends = CopyOnWriteArrayList<MessageRequest>(); val transcription = AtomicReference<Job?>(); val reply = CompletableDeferred<Unit>()
        override suspend fun pair(secret: String, operationId: String) = session
        override suspend fun refresh(token: String, operationId: String) = session
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("shared-chat", "Synthetic voice work", 1, "idle")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
        override suspend fun composer(token: String, id: String) = ComposerOptions(models = listOf(ComposerModel("model-a", "Synthetic model", efforts = listOf("low"), defaultEffort = "low")), selectedModel = "model-a", selectedEffort = "low", canSend = true)
        override suspend fun queue(token: String, id: String, revision: String?) = Reply(QueuePage(1, id, emptyList(), "queue", 1000, source = "codex"))
        override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
            transcription.set(currentCoroutineContext().job); requests += operationId
            if (held) { if (retired) withContext(NonCancellable) { reply.await() } else reply.await() }
            return DictationResult(operationId, if (retired) "Retired words" else "Fresh words")
        }
        override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult { sends += body; return CommandResult(body.operationId, "accepted", "send") }
        override suspend fun logout(token: String) {}
    }
    private suspend fun store(name: String, peer: Peer): EncryptedStore {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val context = object : ContextWrapper(base) { override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "voice-owner-$name").apply { mkdirs() } }
        return EncryptedStore(context).also { it.save(SavedState(serverUrl = "https://old.example.invalid", session = peer.session, selectedId = "shared-chat", drafts = mapOf("shared-chat" to "Original draft"))) }
    }
    private fun ready(pcm: PcmRecording) = object : PcmCapture {
        override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording { onProgress(pcm.durationMs, .25f); return pcm }
        override fun finish() {}; override fun cancel() {}
    }
    private fun show(c: MobileController) {
        compose.waitUntil(5000) { c.state.value.ready }
        compose.setFixtureContent { val state by c.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, c) } }
        compose.openRetainedChat()
        compose.waitUntil(5000) { c.state.value.composer?.canSend == true }
    }
    private fun failure(name: String, c: MobileController) {
        val instrumentation = InstrumentationRegistry.getInstrumentation(); val state = c.state.value; val directory = instrumentation.targetContext.getExternalFilesDir(null)
        File(directory, "voice-owner-$name-failure.txt").writeText("paired=${state.session != null}\nphase=${state.recordedDictation?.phase}\nmainActive=${state.dictating}\nquestionActive=${state.questionDictatingId != null}\npendingSend=${state.pendingSend}\n")
        UiDevice.getInstance(instrumentation).takeScreenshot(File(directory, "voice-owner-$name-failure.png"))
    }
    private fun shot(name: String) {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        assertTrue(UiDevice.getInstance(instrumentation).takeScreenshot(File(instrumentation.targetContext.getExternalFilesDir(null), name)))
    }
    private fun rePair(c: MobileController, fresh: Peer) {
        compose.runOnIdle { c.logout() }
        compose.waitUntil(5000) { c.state.value.let { it.session == null && !it.privateClearBusy && !it.privateClearPending } }
        compose.runOnIdle { c.pair("https://new.example.invalid", "synthetic-enrollment") }; compose.waitUntil(5000) { c.state.value.session?.serverId == fresh.session.serverId }
        compose.runOnIdle { c.select("shared-chat") }; compose.waitUntil(5000) { c.state.value.composer?.canSend == true }
        compose.openRetainedChat()
        compose.onNodeWithTag("draft-input").performTextReplacement("New independent draft")
        // Text replacement starts a system IME animation outside Compose's idle
        // clock. Wait for the actual window and target before injecting a touch.
        var previous: androidx.compose.ui.geometry.Rect? = null
        var stableSince = android.os.SystemClock.uptimeMillis()
        compose.waitUntil(5000) {
            val insets = ViewCompat.getRootWindowInsets(compose.activity.window.decorView)
            val shown = insets?.isVisible(WindowInsetsCompat.Type.ime()) == true
            val expanded = compose.onNodeWithTag("composer-controls").fetchSemanticsNode().config[SemanticsProperties.StateDescription] == "expanded"
            val bounds = compose.onNodeWithTag("voice-input").fetchSemanticsNode().boundsInWindow
            val now = android.os.SystemClock.uptimeMillis()
            if (!shown || !expanded || bounds != previous) stableSince = now
            previous = bounds
            shown && expanded && now - stableSince >= 100
        }
        compose.onNodeWithTag("voice-input").assertIsDisplayed().assertIsEnabled()
    }
    @Test fun newConnectionWaitsForTheOldCaptureAndKeepsItsOwnPcm() = runBlocking<Unit> {
        val old = Peer("old"); val fresh = Peer("new"); val release = CompletableDeferred<Unit>(); val captureJob = AtomicReference<Job?>(); val factories = AtomicInteger()
        val oldPcm = PcmRecording.memory(ByteArray(16000)); val freshPcm = PcmRecording.memory(ByteArray(18000))
        val held = object : PcmCapture {
            override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording {
                captureJob.set(currentCoroutineContext().job); onProgress(300, .2f)
                try { return withContext(NonCancellable) { release.await(); oldPcm } } catch (error: Throwable) { oldPcm.close(); throw error }
            }
            override fun finish() {}; override fun cancel() {}
        }
        val disk = store("mic", old); val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val c = MobileController({ if (it.contains("new")) fresh else old }, disk, scope, captureFactory = { if (factories.incrementAndGet() == 1) held else ready(freshPcm) })
        try {
            show(c); compose.onNodeWithTag("voice-input").assertIsEnabled().performClick(); compose.waitUntil(5000) { c.state.value.recordedDictation?.phase == "recording" }
            rePair(c, fresh); compose.onNodeWithTag("voice-input").assertIsEnabled().performClick(); compose.waitUntil(5000) { c.state.value.recordedDictation?.phase == "starting" }
            compose.onNodeWithTag("voice-starting").assertIsDisplayed(); assertEquals(1, factories.get()); shot("voice-owner-waiting.png")
            release.complete(Unit); compose.waitUntil(5000) { captureJob.get()?.isCompleted == true && factories.get() == 2 && c.state.value.recordedDictation?.phase == "recorded" }
            assertTrue(runCatching { oldPcm.wavPart(0) }.isFailure); assertTrue(freshPcm.wavPart(0).isNotEmpty())
            compose.onNodeWithTag("voice-stop").assertIsEnabled().performClick(); compose.waitUntil(5000) { c.state.value.recordedDictation == null }
            compose.onNodeWithTag("draft-input").assertTextEquals("New independent draft Fresh words")
            assertTrue(old.requests.isEmpty()); assertEquals(1, fresh.requests.size); assertTrue(fresh.sends.isEmpty()); assertEquals(fresh.session, disk.load().session)
        } catch (error: Throwable) { runCatching { failure("mic", c) }; throw error }
        finally { release.complete(Unit); compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin(); oldPcm.close(); freshPcm.close() }
    }
    @Test fun oldTranscriptCannotCloseTheNewAudioOrReplayItsRecordingSend() = runBlocking<Unit> {
        val old = Peer("old", held = true, retired = true); val fresh = Peer("new", held = true); val factories = AtomicInteger()
        val oldPcm = PcmRecording.memory(ByteArray(16000)); val freshPcm = PcmRecording.memory(ByteArray(18000))
        val disk = store("transcript", old); val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val c = MobileController({ if (it.contains("new")) fresh else old }, disk, scope, captureFactory = { ready(if (factories.incrementAndGet() == 1) oldPcm else freshPcm) })
        try {
            show(c); compose.onNodeWithTag("voice-input").assertIsEnabled().performClick(); compose.waitUntil(5000) { c.state.value.recordedDictation?.phase == "recorded" }
            compose.onNodeWithTag("voice-finish").assertIsEnabled().performClick(); compose.waitUntil(5000) { old.requests.size == 1 }
            rePair(c, fresh); compose.onNodeWithTag("voice-input").assertIsEnabled().performClick(); compose.waitUntil(5000) { c.state.value.recordedDictation?.phase == "recorded" }
            compose.onNodeWithTag("voice-stop").assertIsEnabled().performClick(); compose.waitUntil(5000) { fresh.requests.size == 1 }
            old.reply.complete(Unit); compose.waitUntil(5000) { old.transcription.get()?.isCompleted == true }
            assertEquals("transcribing", c.state.value.recordedDictation?.phase); assertEquals("New independent draft", c.state.value.draft)
            assertTrue(freshPcm.wavPart(0).isNotEmpty()); assertTrue(runCatching { oldPcm.wavPart(0) }.isFailure); assertTrue(fresh.sends.isEmpty())
            fresh.reply.complete(Unit); compose.waitUntil(5000) { c.state.value.recordedDictation == null }
            compose.onNodeWithTag("draft-input").assertTextEquals("New independent draft Fresh words"); assertTrue(fresh.sends.isEmpty()); assertEquals(fresh.session, disk.load().session)
            shot("voice-owner-transcript-ready.png")
        } catch (error: Throwable) { runCatching { failure("transcript", c) }; throw error }
        finally { old.reply.complete(Unit); fresh.reply.complete(Unit); compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin(); oldPcm.close(); freshPcm.close() }
    }
}
