package dev.codex.mobile

import android.content.ContextWrapper
import android.graphics.Bitmap
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.io.IOException
import java.io.ByteArrayOutputStream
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
    private inner class Peer(name: String, private val held: Boolean = false, canCreate: Boolean = false) : MobileApi by ComposerReferenceApi() {
        val session = Session(1, "$name-server", "$name-account", capabilities.copy(createThreads = canCreate), "$name-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val uploads = CopyOnWriteArrayList<String>(); val cancellations = CopyOnWriteArrayList<String>(); val jobs = CopyOnWriteArrayList<Job>()
        val uploadedContents = java.util.concurrent.ConcurrentHashMap<String, ByteArray>()
        val release = CompletableDeferred<Unit>(); var uploaded: () -> Unit = {}
        val historyJob = AtomicReference<Job?>(); var beforeHistory: suspend () -> Unit = {}
        override suspend fun pair(secret: String, operationId: String) = session
        override suspend fun refresh(token: String, operationId: String) = session
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("shared-chat", "Synthetic attachment work", 1, "idle")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
            historyJob.compareAndSet(null, currentCoroutineContext().job); beforeHistory()
            return Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
        }
        override suspend fun composer(token: String, id: String) = ComposerOptions(models = listOf(ComposerModel("model-a", "Synthetic model", efforts = listOf("low"), defaultEffort = "low")), selectedModel = "model-a", selectedEffort = "low", canSend = true, fileUpload = FileUploadPolicy("chunks-v1", 65536))
        override suspend fun newComposer(token: String) = composer(token, "new-chat")
        override suspend fun queue(token: String, id: String, revision: String?) = Reply(QueuePage(1, id, emptyList(), "queue", 1000, source = "codex"))
        override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
            jobs += currentCoroutineContext().job; uploads += operationId; progress(65536)
            if (source.mimeType in setOf("image/png", "text/plain")) uploadedContents[operationId] = source.open().use { it.readBytes() }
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
    @Test fun draftAttachmentPreviewKeepsExactFilesAndDraft() = runBlocking<Unit> {
        val api = Peer("preview")
        val disk = store("preview", api)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val c = MobileController({ api }, disk, scope)
        val png = Bitmap.createBitmap(200, 200, Bitmap.Config.ARGB_8888).let { bitmap ->
            try {
                for (y in 0 until 200) for (x in 0 until 200) bitmap.setPixel(x, y,
                    if (x < 100) { if (y < 100) android.graphics.Color.RED else android.graphics.Color.BLUE }
                    else { if (y < 100) android.graphics.Color.GREEN else android.graphics.Color.YELLOW })
                ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
            } finally { bitmap.recycle() }
        }
        try {
            show(c)
            compose.runOnIdle { c.attach(AttachmentSource("preview.png", "image/png", png.size.toLong()) { png.inputStream() }) }
            compose.waitUntil(5000) { c.state.value.attachments.singleOrNull()?.expiresAt != null }
            val id = c.state.value.attachments.single().id
            assertArrayEquals(png, api.uploadedContents[id])
            compose.onNodeWithTag("preview-attachment-$id", useUnmergedTree = true).assertIsDisplayed().assertIsEnabled().performTouchInput { click(center) }
            compose.waitUntil(5000) { compose.onAllNodesWithTag("message-media-image").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("message-media-preview").assertIsDisplayed()
            val image = compose.onNodeWithTag("message-media-image")
            val pixels = image.captureToImage().toPixelMap()
            val distance = minOf(pixels.width, pixels.height) / 8
            assertEquals(Color.Red, pixels[pixels.width / 2 - distance, pixels.height / 2 - distance])
            assertEquals(Color.Yellow, pixels[pixels.width / 2 + distance, pixels.height / 2 + distance])
            val fitted = image.fetchSemanticsNode().config[SemanticsProperties.StateDescription]
            image.performTouchInput { doubleClick(center) }
            assertNotEquals(fitted, image.fetchSemanticsNode().config[SemanticsProperties.StateDescription])
            compose.onNodeWithTag("message-media-close").assertIsEnabled().performTouchInput { click(center) }
            compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent draft")
            compose.onNodeWithTag("send-message").assertIsEnabled()
            assertEquals(listOf(id), disk.load().attachments["shared-chat"].orEmpty().map { it.id })
            assertTrue(disk.load().pendingCommands.isEmpty())
            assertEquals(listOf(id), api.uploads)
            val text = "Second attachment remains.".toByteArray()
            compose.runOnIdle { c.attach(AttachmentSource("preview.txt", "text/plain", text.size.toLong()) { text.inputStream() }) }
            compose.waitUntil(5000) { c.state.value.attachments.let { it.size == 2 && it.all { file -> file.expiresAt != null } } }
            val secondId = c.state.value.attachments.single { it.id != id }.id
            fun assertPage(attachmentId: String, position: Int) {
                compose.waitForIdle()
                compose.onNodeWithTag("draft-attachment-gallery").assertIsDisplayed()
                compose.onNodeWithTag("draft-attachment-page-$attachmentId", useUnmergedTree = true).assertIsDisplayed()
                compose.onNode(hasTestTag("draft-attachment-position") and hasText("$position / 2"), useUnmergedTree = true).assertIsDisplayed()
            }
            fun awaitImage() {
                compose.waitUntil(5000) { compose.onAllNodesWithTag("message-media-image").fetchSemanticsNodes().isNotEmpty() }
            }
            fun assertSecondText() {
                compose.waitUntil(5000) { compose.onAllNodesWithTag("message-file-text").fetchSemanticsNodes().isNotEmpty() }
                compose.onNodeWithTag("message-file-text").assertTextEquals("Second attachment remains.")
            }
            compose.onNodeWithTag("preview-attachment-$id", useUnmergedTree = true).assertIsDisplayed().assertIsEnabled().performTouchInput { click(center) }
            awaitImage()
            assertPage(id, 1)
            image.performTouchInput {
                pinch(Offset(centerX - width * .1f, centerY), Offset(centerX + width * .1f, centerY),
                    Offset(centerX - width * .25f, centerY), Offset(centerX + width * .25f, centerY))
            }
            assertNotEquals(fitted, image.fetchSemanticsNode().config[SemanticsProperties.StateDescription])
            val beforePan = image.captureToImage().toPixelMap()
            image.performTouchInput { swipe(Offset(width * .8f, centerY), Offset(width * .2f, centerY), 400) }
            assertPage(id, 1)
            val afterPan = image.captureToImage().toPixelMap()
            assertTrue("Dragging a zoomed image must pan its content without paging", (1..9).any { x -> (1..9).any { y ->
                val px = beforePan.width * x / 10; val py = beforePan.height * y / 10
                beforePan[px, py] != afterPan[px, py]
            } })
            image.performTouchInput { doubleClick(center) }
            assertEquals(fitted, image.fetchSemanticsNode().config[SemanticsProperties.StateDescription])
            image.performTouchInput { swipe(Offset(width * .85f, centerY), Offset(width * .15f, centerY), 400) }
            assertPage(secondId, 2)
            assertSecondText()
            compose.onNodeWithTag("draft-attachment-page-$secondId", useUnmergedTree = true).performTouchInput {
                swipe(Offset(width * .15f, centerY), Offset(width * .85f, centerY), 400)
            }
            assertPage(id, 1)
            awaitImage()
            val returned = image.captureToImage().toPixelMap()
            val returnedDistance = minOf(returned.width, returned.height) / 8
            assertEquals(Color.Red, returned[returned.width / 2 - returnedDistance, returned.height / 2 - returnedDistance])
            assertEquals(Color.Yellow, returned[returned.width / 2 + returnedDistance, returned.height / 2 + returnedDistance])
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
            compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
            compose.onNodeWithTag("preview-attachment-$secondId", useUnmergedTree = true).performScrollTo().assertIsEnabled().performTouchInput { click(center) }
            assertPage(secondId, 2)
            assertSecondText()
            compose.onNodeWithTag("draft-attachment-page-$secondId", useUnmergedTree = true).performTouchInput {
                swipe(Offset(width * .15f, centerY), Offset(width * .85f, centerY), 400)
            }
            assertPage(id, 1)
            awaitImage()
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
            compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent draft")
            compose.onNodeWithTag("send-message").assertIsEnabled()
            assertEquals(listOf(id, secondId), disk.load().attachments["shared-chat"].orEmpty().map { it.id })
            assertTrue(disk.load().pendingCommands.isEmpty())
            assertEquals(listOf(id, secondId), api.uploads)
            compose.onNodeWithTag("remove-attachment-$id").performScrollTo().assertIsEnabled().performTouchInput { click(center) }
            compose.waitUntil(5000) { c.state.value.attachments.singleOrNull()?.id == secondId }
            compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
            compose.onNodeWithTag("preview-attachment-$secondId", useUnmergedTree = true).assertIsEnabled().performTouchInput { click(center) }
            compose.waitUntil(5000) { compose.onAllNodesWithTag("message-file-text").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("message-file-text").assertTextEquals("Second attachment remains.")
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
            compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent draft")
            assertArrayEquals(text, api.uploadedContents[secondId])
            compose.waitUntil(5000) { runBlocking { disk.load().attachments["shared-chat"].orEmpty().map { it.id } == listOf(secondId) } }
            assertEquals(listOf(id, secondId), api.uploads)
        } catch (failure: Throwable) { runCatching { capture("preview", c) }; throw failure }
        finally { compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
    @Test fun newChatAttachmentPreviewUsesStagedFileWithoutCreatingAThread() = runBlocking<Unit> {
        val api = Peer("new-preview", canCreate = true)
        val disk = store("new-preview", api)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val now = System::currentTimeMillis
        val directory = File(InstrumentationRegistry.getInstrumentation().targetContext.noBackupFilesDir,
            "new-chat-preview-${java.util.UUID.randomUUID()}")
        val local = NewChatFiles(directory, Dispatchers.IO)
        val c = MobileController(scope, Dispatchers.Default, { error("No audio in this fixture") }, now,
            MobileSessionOwner({ api }, disk, now, Dispatchers.Default), newChatFiles = local)
        try {
            show(c)
            compose.runOnIdle { c.startNewChatDraft(projectFilter = PROJECTLESS_FILTER) }
            compose.waitUntil(5000) { c.newChatDrafts.value.options?.fileUpload?.protocol == "chunks-v1" }
            compose.onNodeWithTag("new-chat-draft").assertIsDisplayed()
            val text = "Staged attachment before the first send.".toByteArray()
            compose.runOnIdle {
                c.newChatCoordinator.updateText("Independent new chat draft")
                c.newChatCoordinator.stage(listOf(AttachmentSource("staged.txt", "text/plain", text.size.toLong()) { text.inputStream() }))
            }
            compose.waitUntil(5000) { c.newChatDrafts.value.let { !it.busy && it.active?.files?.size == 1 } }
            val original = requireNotNull(c.newChatDrafts.value.active)
            val id = original.files.single().id
            compose.onNodeWithTag("preview-attachment-$id", useUnmergedTree = true).assertIsEnabled().performTouchInput { click(center) }
            compose.waitUntil(5000) { compose.onAllNodesWithTag("message-file-text").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("message-file-text").assertTextEquals("Staged attachment before the first send.")
            compose.onNodeWithTag("message-media-close").assertIsEnabled().performTouchInput { click(center) }
            compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent new chat draft")
            assertEquals(original, requireNotNull(c.newChatDrafts.value.active))
            assertEquals(original, disk.load().newChatDrafts[original.id])
            assertNull(original.thread)
            assertNull(original.creation)
            assertTrue(api.uploads.isEmpty())
            val secondText = "Another staged attachment.".toByteArray()
            compose.runOnIdle {
                c.newChatCoordinator.stage(listOf(AttachmentSource("another.txt", "text/plain", secondText.size.toLong()) { secondText.inputStream() }))
            }
            compose.waitUntil(5000) { c.newChatDrafts.value.let { !it.busy && it.active?.files?.size == 2 } }
            val both = requireNotNull(c.newChatDrafts.value.active)
            val secondId = both.files.single { it.id != id }.id
            assertEquals(original.id, both.id)
            assertEquals(original.files.single(), both.files.first())
            assertArrayEquals(text, File(directory, id).readBytes())
            assertArrayEquals(secondText, File(directory, secondId).readBytes())
            fun assertTextPage(attachmentId: String, position: Int, expected: String) {
                compose.waitForIdle()
                val pageTag = hasTestTag("draft-attachment-page-$attachmentId")
                val pageText = hasTestTag("message-file-text") and hasAnyAncestor(pageTag)
                compose.onNodeWithTag("draft-attachment-gallery").assertIsDisplayed()
                compose.onNode(pageTag, useUnmergedTree = true).assertIsDisplayed()
                compose.onNode(hasTestTag("draft-attachment-position") and hasText("$position / 2"), useUnmergedTree = true).assertIsDisplayed()
                compose.waitUntil(5000) { compose.onAllNodes(pageText, useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty() }
                compose.onNode(pageText, useUnmergedTree = true).assertIsDisplayed().assertTextEquals(expected)
            }
            compose.onNodeWithTag("preview-attachment-$id", useUnmergedTree = true).assertIsEnabled().performTouchInput { click(center) }
            assertTextPage(id, 1, "Staged attachment before the first send.")
            compose.onNodeWithTag("draft-attachment-page-$id", useUnmergedTree = true).performTouchInput {
                swipe(Offset(width * .85f, centerY), Offset(width * .15f, centerY), 400)
            }
            assertTextPage(secondId, 2, "Another staged attachment.")
            compose.onNodeWithTag("draft-attachment-page-$secondId", useUnmergedTree = true).performTouchInput {
                swipe(Offset(width * .15f, centerY), Offset(width * .85f, centerY), 400)
            }
            assertTextPage(id, 1, "Staged attachment before the first send.")
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
            compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent new chat draft")
            assertEquals(both, requireNotNull(c.newChatDrafts.value.active))
            assertEquals(both, disk.load().newChatDrafts[original.id])
            assertNull(both.thread)
            assertNull(both.creation)
            assertTrue(api.uploads.isEmpty())
            compose.onNodeWithTag("remove-attachment-$id").assertIsEnabled().performTouchInput { click(center) }
            compose.waitUntil(5000) { c.newChatDrafts.value.let { !it.busy && it.active?.files?.singleOrNull()?.id == secondId } }
            assertTrue(!File(directory, id).exists())
            assertArrayEquals(secondText, File(directory, secondId).readBytes())
            assertEquals(requireNotNull(c.newChatDrafts.value.active), disk.load().newChatDrafts[original.id])
            compose.onNodeWithTag("remove-attachment-$secondId").assertIsEnabled().performTouchInput { click(center) }
            compose.waitUntil(5000) { c.newChatDrafts.value.let { !it.busy && it.active?.files?.isEmpty() == true } }
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent new chat draft")
            assertTrue(directory.listFiles().orEmpty().isEmpty())
            assertEquals(original.id, c.newChatDrafts.value.active?.id)
            assertNull(c.newChatDrafts.value.active?.thread)
            assertNull(c.newChatDrafts.value.active?.creation)
            assertTrue(api.uploads.isEmpty())
        } catch (failure: Throwable) { runCatching { capture("new-preview", c) }; throw failure }
        finally {
            compose.runOnIdle { c.background() }
            scope.coroutineContext.job.cancelAndJoin()
            directory.deleteRecursively()
        }
    }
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
