package dev.codex.mobile

import android.content.ContextWrapper
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.io.IOException
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class AttachmentOwnershipScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val capabilities = Capabilities(commands = true, composer = true, messageQueue = true, attachments = true)
    private inner class Peer(name: String, private val held: Boolean = false) : MobileApi by ComposerReferenceApi() {
        val session = Session(1, "$name-server", "$name-account", capabilities, "$name-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val uploads = CopyOnWriteArrayList<String>(); val cancellations = CopyOnWriteArrayList<String>(); val jobs = CopyOnWriteArrayList<Job>()
        val release = CompletableDeferred<Unit>(); var uploaded: () -> Unit = {}
        val historyJob = AtomicReference<Job?>(); var beforeHistory: suspend () -> Unit = {}
        override suspend fun pair(secret: String, operationId: String) = session
        override suspend fun refresh(token: String, operationId: String) = session
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("shared-chat", "Synthetic attachment work", 1, "idle")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
            historyJob.compareAndSet(null, currentCoroutineContext().job); beforeHistory()
            return Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
        }
        override suspend fun composer(token: String, id: String) = ComposerOptions(models = listOf(ComposerModel("model-a", "Synthetic model", efforts = listOf("low"), defaultEffort = "low")), selectedModel = "model-a", selectedEffort = "low", canSend = true, fileUpload = FileUploadPolicy("chunks-v1", 65536))
        override suspend fun queue(token: String, id: String, revision: String?) = Reply(QueuePage(1, id, emptyList(), "queue", 1000, source = "codex"))
        override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
            jobs += currentCoroutineContext().job; uploads += operationId; progress(65536)
            if (held) withContext(NonCancellable) { release.await() }
            uploaded(); return Attachment(operationId, source.name, source.mimeType, source.size!!, Long.MAX_VALUE)
        }
        override suspend fun cancelUpload(token: String, operationId: String) { cancellations += operationId }
        override suspend fun logout(token: String) {}
    }
    private fun source(name: String) = AttachmentSource(name, "application/octet-stream", 3 * 1024 * 1024L) { error("The feature must delegate streaming") }
    private suspend fun store(name: String, peer: Peer): EncryptedStore {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) { override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "attachment-owner-$name").apply { mkdirs() } }
        return EncryptedStore(isolated).also { it.save(SavedState(serverUrl = "https://old.example.invalid", session = peer.session, selectedId = "shared-chat", drafts = mapOf("shared-chat" to "Independent draft"))) }
    }
    private fun show(controller: MobileController) {
        compose.waitUntil(5000) { controller.state.value.ready }
        compose.setFixtureContent { val state by controller.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, controller) } }
        compose.openRetainedChat()
        compose.waitUntil(5000) { controller.state.value.composer?.canSend == true }
    }
    private fun capture(name: String, controller: MobileController) {
        val instrumentation = InstrumentationRegistry.getInstrumentation(); val state = controller.state.value
        val directory = instrumentation.targetContext.getExternalFilesDir(null)
        File(directory, "attachment-owner-$name-failure.txt").writeText("paired=${state.session != null}\nfiles=${state.attachments.size}\nuploading=${state.attachments.count { it.uploading }}\nfailed=${state.attachments.count { it.error != null }}\npendingSend=${state.pendingSend}\nhistoryError=${state.historyError != null}\ncatalogError=${state.listError != null}\nqueueError=${state.queueError != null}\noffline=${state.freshness.startsWith("Offline")}\n")
        UiDevice.getInstance(instrumentation).takeScreenshot(File(directory, "attachment-owner-$name-failure.png"))
    }
    private fun captureSaveFrame(name: String) {
        compose.waitForIdle()
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        UiDevice.getInstance(instrumentation).waitForIdle()
        val bounds = listOf(
            compose.onNodeWithText("Synthetic attachment work", useUnmergedTree = true),
            compose.onNodeWithText("original.bin", useUnmergedTree = true),
            compose.onNodeWithTag("draft-input")
        ).map { it.assertIsDisplayed().fetchSemanticsNode().boundsInWindow }
        var bitmap: android.graphics.Bitmap? = null
        var diagnostic = ""
        try {
            // Semantics can be current while the saved compositor frame is partial.
            // Admit the same bounded real-window glyph evidence used by history.
            compose.waitUntil(2000) {
                bitmap?.recycle()
                val frame = requireNotNull(instrumentation.uiAutomation.takeScreenshot()).also { bitmap = it }
                val counts = bounds.map { rectangle ->
                    var glyphs = 0
                    for (y in rectangle.top.toInt().coerceAtLeast(0) until rectangle.bottom.toInt().coerceAtMost(frame.height))
                        for (x in rectangle.left.toInt().coerceAtLeast(0) until rectangle.right.toInt().coerceAtMost(frame.width)) {
                            val pixel = frame.getPixel(x, y)
                            if (android.graphics.Color.red(pixel) > 140 && android.graphics.Color.green(pixel) > 140 && android.graphics.Color.blue(pixel) > 140) glyphs++
                        }
                    glyphs
                }
                diagnostic = "frame=${frame.width}x${frame.height}; bounds=$bounds; glyphs=$counts"
                counts.zip(bounds).all { (glyphs, rectangle) -> glyphs > 40 && glyphs < rectangle.width * rectangle.height * .45f }
            }
        } finally {
            println("attachmentWindow $name $diagnostic")
            val directory = instrumentation.targetContext.getExternalFilesDir(null)
            File(directory, "attachment-owner-save-$name-frame.txt").writeText(diagnostic)
            bitmap?.let { frame ->
                File(directory, "attachment-owner-save-$name.png").outputStream().use { assertTrue(frame.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it)) }
                frame.recycle()
            }
        }
    }
    private suspend fun crossOwner(two: Boolean) {
        val name = if (two) "slots" else "cancel"; val old = Peer("old", true); val fresh = Peer("new")
        val disk = store(name, old); val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val c = MobileController({ if (it.contains("new")) fresh else old }, disk, scope)
        try {
            show(c); compose.runOnIdle { c.attach(source("old-one.bin")); if (two) c.attach(source("old-two.bin")) }
            compose.waitUntil(5000) { old.uploads.size == if (two) 2 else 1 }
            if (!two) compose.onNodeWithTag("remove-attachment-${old.uploads.single()}").assertIsEnabled().performClick()
            compose.runOnIdle { c.logout() }
            compose.waitUntil(5000) { c.state.value.let { it.session == null && !it.privateClearBusy && !it.privateClearPending } }
            compose.runOnIdle { c.pair("https://new.example.invalid", "synthetic-enrollment") }
            compose.waitUntil(5000) { c.state.value.session?.serverId == fresh.session.serverId }
            compose.runOnIdle { c.select("shared-chat") }; compose.waitUntil(5000) { c.state.value.composer?.canSend == true }
            compose.openRetainedChat()
            compose.onNodeWithTag("draft-input").performTextReplacement("New independent draft")
            if (two) {
                compose.runOnIdle { c.attach(source("new.bin")) }
                compose.waitUntil(5000) { fresh.uploads.size == 1 && c.state.value.attachments.singleOrNull()?.expiresAt != null }
            }
            old.release.complete(Unit); compose.waitUntil(5000) { old.jobs.size == (if (two) 2 else 1) && old.jobs.all { it.isCompleted } }
            assertTrue(fresh.cancellations.isEmpty()); assertEquals("New independent draft", c.state.value.draft)
            assertEquals(if (two) listOf("new.bin") else emptyList<String>(), c.state.value.attachments.map { it.name })
            val saved = disk.load(); assertEquals(fresh.session, saved.session)
            assertEquals(if (two) listOf("new.bin") else emptyList<String>(), saved.attachments["shared-chat"].orEmpty().map { it.name })
        } catch (failure: Throwable) { runCatching { capture(name, c) }; throw failure }
        finally { old.release.complete(Unit); compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
    @Test fun retiredRemovalCannotUseTheNewHostsCredentials() = runBlocking<Unit> { crossOwner(false) }
    @Test fun retiredTransfersCannotBlockOrReplaceTheNewHostsFile() = runBlocking<Unit> { crossOwner(true) }
    @Test fun metadataSaveRetryKeepsTheFileAndIndependentDraftWithoutUploadingAgain() = runBlocking<Unit> {
        val api = Peer("old"); val disk = store("save", api); val refusing = AtomicBoolean()
        val historyRelease = CompletableDeferred<Unit>(); api.beforeHistory = { historyRelease.await() }
        val store = object : PrivateStore {
            override suspend fun load() = disk.load()
            override suspend fun save(value: SavedState) { if (refusing.get()) throw IOException("Synthetic metadata refusal"); disk.save(value) }
        }
        api.uploaded = { refusing.set(true) }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate); val c = MobileController({ api }, store, scope)
        try {
            show(c); compose.runOnIdle { c.attach(source("original.bin")) }
            compose.waitUntil(5000) { c.state.value.attachments.singleOrNull()?.error != null }
            historyRelease.complete(Unit)
            compose.waitUntil(5000) { api.historyJob.get()?.isCompleted == true }
            val id = c.state.value.attachments.single().id
            compose.runOnIdle { c.draft("Independent draft") }
            compose.waitUntil(5000) { c.state.value.historyError == "Could not save local state." }
            compose.onNodeWithTag("retry-attachment-$id").assertIsEnabled(); compose.onNodeWithTag("send-message").assertIsNotEnabled()
            assertTrue(disk.load().attachments["shared-chat"].isNullOrEmpty()); assertEquals(1, api.uploads.size)
            captureSaveFrame("error")
            refusing.set(false); compose.onNodeWithTag("retry-attachment-$id").performClick()
            compose.waitUntil(5000) { c.state.value.attachments.singleOrNull()?.expiresAt != null && c.state.value.attachments.singleOrNull()?.error == null }
            assertNull(c.state.value.historyError); compose.onNodeWithTag("conversation-retry").assertDoesNotExist()
            assertFalse("Repairing local storage must not leave a false offline fallback", c.state.value.freshness.startsWith("Offline"))
            assertTrue(conversationReadFailures(c.state.value).isEmpty())
            assertEquals(1, api.uploads.size); assertEquals(api.uploads.single(), disk.load().attachments["shared-chat"]?.single()?.id)
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent draft"); compose.onNodeWithTag("send-message").assertIsEnabled()
            captureSaveFrame("ready")
        } catch (failure: Throwable) { runCatching { capture("save", c) }; throw failure }
        finally { refusing.set(false); historyRelease.complete(Unit); compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
}
