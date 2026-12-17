package dev.codex.mobile

import android.content.ContextWrapper
import android.graphics.Bitmap
import android.graphics.Color
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.ByteArrayOutputStream
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ReadingOwnershipScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val capabilities = Capabilities(composer = true, commands = true, timeline = true, historicalAttachments = true)
    private val session = Session(1, "reading-server", "reading-host", capabilities, "reading-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
    private fun png(color: Int) = ByteArrayOutputStream().use { output ->
        val bitmap = Bitmap.createBitmap(1, 1, Bitmap.Config.ARGB_8888)
        bitmap.eraseColor(color); bitmap.compress(Bitmap.CompressFormat.PNG, 100, output); bitmap.recycle(); output.toByteArray()
    }
    private inner class Api(private val holdOldImage: Boolean) : MobileApi by ComposerReferenceApi() {
        val revokeRoot = AtomicBoolean(false)
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>(); var oldJob: Job? = null
        val green = png(Color.GREEN); private val red = png(Color.RED)
        override suspend fun pair(secret: String, operationId: String) = session
        override suspend fun refresh(token: String, operationId: String) = session
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("reading-old", "Old synthetic reading", 1, "idle"), Chat("reading-new", "New synthetic reading", 1, "idle")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
        private fun outline(id: String): TimelinePage {
            val image = MessageAttachment("image-one", "source-item", "synthetic.png", "image", "image/png", true, size = green.size.toLong())
            val messages = listOf(Message("source", "user", "Synthetic image", attachments = listOf(image)), Message("final", "assistant", "Synthetic reading result"))
            return TimelinePage(1, id, "reading-turn", messages.map { TimelineEvent(it.id, "message", message = it) },
                revision = "outline-$id", observedAt = 1000, grouped = true)
        }
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
            if (revokeRoot.get()) throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked")
            val page = outline(id)
            val turn = Turn(page.turnId, "completed", messages = page.events.mapNotNull { it.message }, outline = page)
            return Reply(HistoryPage(1, id, listOf(turn), revision = "history-$id", observedAt = 1000))
        }
        override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?) = Reply(outline(id))
        override suspend fun messageMedia(token: String, id: String, turnId: String, attachment: MessageAttachment,
            requireActive: () -> Unit): MessageMediaState {
            if (holdOldImage && id == "reading-old") {
                oldJob = currentCoroutineContext().job; entered.complete(Unit)
                withContext(NonCancellable) { release.await() }
                return MessageMediaState(body = MessageMediaBody(red, "image/png"))
            }
            return MessageMediaState(body = MessageMediaBody(green, "image/png"))
        }
    }
    private suspend fun store(name: String): EncryptedStore {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) { override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "reading-owner-$name").apply { mkdirs() } }
        return EncryptedStore(isolated).also { it.save(SavedState(serverUrl = "https://reading.example.invalid", session = session, selectedId = "reading-old", drafts = mapOf("reading-old" to "Old independent draft", "reading-new" to "New independent draft"))) }
    }
    private fun show(controller: MobileController) = compose.setFixtureContent {
        val state by controller.state.collectAsState()
        ChatTheme("dark") { MobileScreen(state, controller) }
    }
    private fun failure(name: String, controller: MobileController) {
        val instrumentation = InstrumentationRegistry.getInstrumentation(); val state = controller.state.value
        val directory = instrumentation.targetContext.getExternalFilesDir(null)
        File(directory, "reading-owner-$name-failure.txt").writeText("ready=${state.ready}\npaired=${state.session != null}\nhistoryBusy=${state.historyBusy}\nmedia=${state.messageMedia.size}\npreview=${state.mediaPreview != null}\n")
        UiDevice.getInstance(instrumentation).takeScreenshot(File(directory, "reading-owner-$name-failure.png"))
    }
    @Test fun rootReadRevocationClearsTheMountedChatAndEncryptedState() = runBlocking {
        val api = Api(false); val disk = store("revoke"); val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }; show(controller)
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.history?.threadId == "reading-old" }
            api.revokeRoot.set(true); compose.runOnIdle { controller.retry() }
            compose.waitUntil(5000) { controller.state.value.session == null }
            compose.onNodeWithTag("pair-mode-link").assertIsDisplayed()
            assertNull(disk.load().session); assertTrue(disk.load().drafts.isEmpty()); assertTrue(controller.state.value.messageMedia.isEmpty())
        } catch (error: Throwable) { runCatching { failure("revoke", controller) }; throw error }
        finally { api.release.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
    @Test fun oldMediaCannotReplaceTheNewChatsPreviewOrIndependentDraft() = runBlocking {
        val api = Api(true); val disk = store("media"); val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, disk, scope)
        val target = MessageMediaTarget("reading-new", "reading-turn", "source", "image-one")
        try {
            compose.waitUntil(5000) { controller.state.value.ready }; show(controller)
            compose.openRetainedChat()
            compose.waitUntil(5000) { api.entered.isCompleted }
            compose.runOnIdle { controller.select("reading-new") }
            compose.waitUntil(5000) { controller.state.value.messageMedia[target]?.body != null }
            assertArrayEquals(api.green, controller.state.value.messageMedia[target]?.body?.bytes)
            api.release.complete(Unit); compose.waitUntil(5000) { api.oldJob?.isCompleted == true }
            assertTrue(controller.state.value.messageMedia.keys.all { it.threadId == "reading-new" })
            assertArrayEquals(api.green, controller.state.value.messageMedia[target]?.body?.bytes)
            compose.onNodeWithTag("draft-input").assertTextEquals("New independent draft")
            compose.onNodeWithTag("message-attachment-image-one").assertIsEnabled().performClick()
            compose.onNodeWithTag("message-media-image").assertIsDisplayed()
            assertEquals(target, controller.state.value.mediaPreview); assertEquals(session, disk.load().session)
        } catch (error: Throwable) { runCatching { failure("media", controller) }; throw error }
        finally { api.release.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
}
