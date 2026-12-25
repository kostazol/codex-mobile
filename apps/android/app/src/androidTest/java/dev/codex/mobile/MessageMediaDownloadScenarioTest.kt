package dev.codex.mobile

import android.Manifest
import android.app.DownloadManager
import android.app.Notification
import android.app.NotificationManager
import android.os.Build
import android.os.SystemClock
import android.text.format.Formatter
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Surface
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.click
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTouchInput
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.BySelector
import androidx.test.uiautomator.StaleObjectException
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import java.io.File
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.security.MessageDigest
import java.text.NumberFormat
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class MessageMediaDownloadScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val device get() = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())

    @Test fun workspaceLinkDefaultDownloadUsesAndroidDownloadManager() = nativeDownload(DownloadEntry.Link)

    @Test fun previewDefaultDownloadUsesAndroidDownloadManager() = nativeDownload(DownloadEntry.Preview)

    @Test fun oversizedPreviewDefaultsToSystemDownloadAfterConfirmation() = nativeDownload(DownloadEntry.OversizedPreview)

    @Test fun olderBridgeDefaultDownloadOffersTheExistingSaveAsFlow() {
        val name = "older-bridge-fixture.txt"
        val target = MessageMediaTarget("download-chat", "turn", "displayed-answer", "legacy-file")
        val attachment = MessageAttachment(target.attachmentId, "native-answer", name, "file", canOpen = true,
            linkTarget = "C:/workspace/$name")
        val message = Message(target.messageId, "assistant", "[Legacy download](<${attachment.linkTarget}>)", attachments = listOf(attachment))
        val metadata = AttachmentDownloadMetadata(name, 37, sourceItemId = attachment.itemId, target = target)
        val owner = ScreenState(selectedId = target.threadId, serverUrl = "https://download-fixture.invalid",
            session = Session(1, "fixture-server", "fixture-account", Capabilities(historicalAttachments = true),
                "fixture-device", "fixture-access", "fixture-refresh", Long.MAX_VALUE, Long.MAX_VALUE), mediaActive = true).messageMediaUiOwner()
        val grants = AtomicInteger()
        val metadataReads = AtomicInteger()
        val actions = object : MessageMediaUiActions {
            override fun currentMessageMediaOwner() = owner
            override suspend fun enqueueMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget, sourceItemId: String,
                metadata: AttachmentDownloadMetadata?, enqueue: (SystemMessageDownloadRequest) -> Unit) {
                assertEquals(attachment.id, target.attachmentId)
                assertEquals(attachment.itemId, sourceItemId)
                assertEquals(null, metadata)
                grants.incrementAndGet()
                throw ApiFailure(501, "Synthetic older Bridge")
            }
            override suspend fun readMessageDownloadMetadata(owner: MessageMediaUiOwner, target: MessageMediaTarget): AttachmentDownloadMetadata {
                assertEquals(attachment.id, target.attachmentId)
                metadataReads.incrementAndGet()
                return metadata
            }
            override suspend fun saveMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget,
                metadata: AttachmentDownloadMetadata, openOutput: () -> OutputStream) = error("Cancelled download must not stream")
            override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun closeMessagePreview() = Unit
        }
        compose.setFixtureContent {
            ChatTheme("dark") {
                Surface(Modifier.fillMaxSize()) {
                    ProvideMessageMediaDownload(actions) { Box(Modifier.safeDrawingPadding()) { MessageMarkdown(message, target.turnId, actions) } }
                }
            }
        }
        compose.onNodeWithText("Legacy download").performTouchInput { click(center) }
        compose.onNodeWithTag("file-link-download").assertIsEnabled().performTouchInput { click(center) }
        compose.waitUntil(5000) { metadataReads.get() == 1 }
        assertConfirmation(metadata)
        compose.onNodeWithTag("file-download-system").assertDoesNotExist()
        compose.onNodeWithTag("file-download-confirm").assertIsEnabled()
        assertFalse(device.hasObject(By.res("android:id/button1")))
        compose.onNodeWithTag("file-download-cancel").performClick()
        compose.onNodeWithTag("file-download-confirm").assertDoesNotExist()
        assertEquals(1, grants.get())
        assertEquals(1, metadataReads.get())
    }

    private enum class DownloadEntry { Link, Preview, OversizedPreview }

    private fun nativeDownload(entry: DownloadEntry) {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val manager = context.getSystemService(DownloadManager::class.java)
        val name = "codex-system-fixture-${UUID.randomUUID()}.bin"
        val path = "/sdcard/Download/$name"
        val target = MessageMediaTarget("download-chat", "turn", "displayed-answer", "system-file")
        val expectedTarget = target
        val oversized = entry == DownloadEntry.OversizedPreview
        val size = if (oversized) MAX_MESSAGE_FILE_PREVIEW_BYTES + 17L else 2L * 64 * 1024 + 23
        val attachment = MessageAttachment(target.attachmentId, "native-answer", name, "file", canOpen = true,
            size = if (oversized) 19L * 1024 * 1024 else size, linkTarget = "C:/workspace/$name")
        val metadata = AttachmentDownloadMetadata(name, size, sourceItemId = attachment.itemId, target = target)
        val message = Message(target.messageId, "assistant", "[Download fixture](<${attachment.linkTarget}>)", attachments = listOf(attachment))
        val history = HistoryPage(1, target.threadId, listOf(Turn(target.turnId, "completed", messages = listOf(message))),
            revision = "system-download", observedAt = 1)
        val state = mutableStateOf(ScreenState(
            selectedId = target.threadId,
            serverUrl = "https://download-fixture.invalid",
            session = Session(1, "fixture-server", "fixture-account", Capabilities(historicalAttachments = true),
                "fixture-device", "fixture-access", "fixture-refresh", Long.MAX_VALUE, Long.MAX_VALUE),
            history = history, mediaActive = true, mediaPreview = target.takeUnless { entry == DownloadEntry.Link },
            messageMedia = if (oversized) mapOf(target to MessageMediaState(downloadRequired = metadata))
                else mapOf(target to MessageMediaState(body = MessageMediaBody(byteArrayOf(1, 2, 3), "application/octet-stream"))),
        ))
        val metadataReads = AtomicInteger()
        val saveAsStreams = AtomicInteger()
        val enqueueCalls = AtomicInteger()
        SystemDownloadFixture(size).use { fixture ->
            val actions = object : MessageMediaUiActions {
                override fun currentMessageMediaOwner() = state.value.messageMediaUiOwner()
                override suspend fun readMessageDownloadMetadata(owner: MessageMediaUiOwner, target: MessageMediaTarget): AttachmentDownloadMetadata {
                    metadataReads.incrementAndGet()
                    return metadata
                }
                override suspend fun saveMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget,
                    metadata: AttachmentDownloadMetadata, openOutput: () -> OutputStream) { saveAsStreams.incrementAndGet() }
                override suspend fun enqueueMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget, sourceItemId: String,
                    metadata: AttachmentDownloadMetadata?, enqueue: (SystemMessageDownloadRequest) -> Unit) {
                    assertTrue("System download must retain the selected owner", currentMessageMediaOwner().matchesDownload(owner, target))
                    assertEquals(expectedTarget, target)
                    assertEquals(attachment.itemId, sourceItemId)
                    assertEquals(if (oversized) size else null, metadata?.sizeBytes)
                    if (oversized) {
                        assertEquals(target, metadata?.target)
                        assertEquals(attachment.itemId, metadata?.sourceItemId)
                    }
                    enqueueCalls.incrementAndGet()
                    enqueue(SystemMessageDownloadRequest(fixture.url, fixture.ticket,
                        AttachmentDownloadMetadata(name, size, sourceItemId = sourceItemId, target = target)))
                }
                override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
                override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
                override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
                override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) =
                    error("Downloading a workspace link must not enter its preview")
                override fun closeMessagePreview() { state.value = state.value.copy(mediaPreview = null) }
            }
            compose.setFixtureContent {
                ChatTheme("dark") {
                    Surface(Modifier.fillMaxSize()) {
                        ProvideMessageMediaDownload(actions) {
                            Box(Modifier.safeDrawingPadding()) {
                                if (entry == DownloadEntry.Link) MessageMarkdown(message, target.turnId, actions)
                                else MessageAttachmentPreview(state.value.messageMediaUi(includePreview = true), actions)
                            }
                        }
                    }
                }
            }
            try {
                assertFalse("The owned destination must be absent before download", fileSize(path) != null)
                when (entry) {
                    DownloadEntry.Link -> {
                        compose.onNodeWithText("Download fixture").performTouchInput { click(center) }
                        compose.onNodeWithTag("file-link-save").assertIsEnabled()
                        compose.onNodeWithTag("file-link-download").assertIsEnabled().performTouchInput { click(center) }
                    }
                    DownloadEntry.Preview -> {
                        compose.onNodeWithTag("message-media-save").assertIsEnabled()
                        compose.onNodeWithTag("message-media-download").assertIsEnabled().performTouchInput { click(center) }
                    }
                    DownloadEntry.OversizedPreview -> {
                        assertConfirmation(metadata)
                        compose.onNodeWithTag("file-download-confirm").assertIsEnabled()
                        assertEquals("No download before oversized consent", 0, enqueueCalls.get())
                        assertTrue(fixture.requests.isEmpty())
                        compose.onNodeWithTag("file-download-system").assertIsEnabled().performTouchInput { click(center) }
                    }
                }
                compose.waitUntil(15000) { enqueueCalls.get() == 1 }
                compose.onNodeWithTag("file-download-confirm").assertDoesNotExist()
                assertFalse("Default download must bypass DocumentsUI", device.hasObject(By.res("android:id/button1")))
                compose.waitUntil(30000) {
                    systemDownloadRow(manager, fixture.url)?.status in setOf(DownloadManager.STATUS_SUCCESSFUL, DownloadManager.STATUS_FAILED)
                }
                val result = requireNotNull(systemDownloadRow(manager, fixture.url))
                assertEquals("Android system download failed, reason=${result.reason}", DownloadManager.STATUS_SUCCESSFUL, result.status)
                assertEquals(size, result.totalBytes)
                assertEquals(size, fileSize(path))
                val sha = device.executeShellCommand("sha256sum $path").trim().substringBefore(' ')
                assertEquals("Public Downloads must contain exact streamed bytes", fixture.sha256(), sha)
                assertEquals("Only the requested URL may be fetched", listOf("GET /download HTTP/1.1"), fixture.requests.map { it.line })
                assertEquals("The system service must send only its scoped secret", "Download ${fixture.ticket}", fixture.requests.single().headers["authorization"])
                assertEquals("The content must use the exact unencoded byte range", "identity", fixture.requests.single().headers["accept-encoding"])
                assertEquals(1, enqueueCalls.get())
                assertEquals("Direct and admitted oversized download skip a redundant metadata read", 0, metadataReads.get())
                assertEquals("Only Save as may write through the app picker", 0, saveAsStreams.get())
            } finally {
                systemDownloadRow(manager, fixture.url)?.let { manager.remove(it.id) }
                device.executeShellCommand("rm -f -- $path")
            }
        }
    }

    private data class SystemDownloadRow(val id: Long, val status: Int, val reason: Int, val totalBytes: Long)

    private fun systemDownloadRow(manager: DownloadManager, url: String): SystemDownloadRow? =
        manager.query(DownloadManager.Query())?.use { cursor ->
            while (cursor.moveToNext()) {
                if (cursor.getString(cursor.getColumnIndexOrThrow(DownloadManager.COLUMN_URI)) == url) {
                    return@use SystemDownloadRow(cursor.getLong(cursor.getColumnIndexOrThrow(DownloadManager.COLUMN_ID)),
                        cursor.getInt(cursor.getColumnIndexOrThrow(DownloadManager.COLUMN_STATUS)),
                        cursor.getInt(cursor.getColumnIndexOrThrow(DownloadManager.COLUMN_REASON)),
                        cursor.getLong(cursor.getColumnIndexOrThrow(DownloadManager.COLUMN_TOTAL_SIZE_BYTES)))
                }
            }
            null
        }

    private class SystemDownloadFixture(private val size: Long) : AutoCloseable {
        data class Request(val line: String, val headers: Map<String, String>)
        private val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1"))
        val url = "http://127.0.0.1:${server.localPort}/download"
        val ticket = UUID.randomUUID().toString()
        val requests = CopyOnWriteArrayList<Request>()
        private val failure = AtomicReference<Throwable?>()
        private val block = ByteArray(64 * 1024) { (it xor (it ushr 7) xor 0xa5).toByte() }
        private val worker = thread(name = "system-download-fixture", isDaemon = true) {
            try {
                while (!server.isClosed) server.accept().use { socket ->
                    socket.soTimeout = 5000
                    val reader = socket.getInputStream().bufferedReader(Charsets.US_ASCII)
                    val line = reader.readLine() ?: return@use
                    val headers = linkedMapOf<String, String>()
                    var complete = false
                    for (index in 0 until 128) {
                        val header = reader.readLine() ?: error("Incomplete HTTP request")
                        if (header.isEmpty()) { complete = true; break }
                        val separator = header.indexOf(':')
                        require(separator > 0) { "Invalid HTTP header" }
                        headers[header.substring(0, separator).lowercase()] = header.substring(separator + 1).trim()
                    }
                    require(complete) { "HTTP request has too many headers" }
                    requests += Request(line, headers)
                    val output = socket.getOutputStream()
                    if (line != "GET /download HTTP/1.1" || headers["authorization"] != "Download $ticket") {
                        output.write("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n".toByteArray())
                    } else {
                        output.write("HTTP/1.1 200 OK\r\nContent-Length: $size\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n\r\n".toByteArray())
                        blocks { count -> output.write(block, 0, count) }
                    }
                    output.flush()
                }
            } catch (error: Throwable) { if (!server.isClosed) failure.set(error) }
        }

        private fun blocks(action: (Int) -> Unit) {
            var remaining = size
            while (remaining > 0) {
                val count = minOf(remaining, block.size.toLong()).toInt()
                action(count)
                remaining -= count
            }
        }

        fun sha256(): String = MessageDigest.getInstance("SHA-256").apply { blocks { update(block, 0, it) } }
            .digest().joinToString("") { "%02x".format(it) }

        override fun close() {
            server.close()
            worker.join(5000)
            failure.get()?.let { throw AssertionError("Synthetic system download fixture failed", it) }
        }
    }

    @Test fun workspaceApkSavesExactBytesThroughTheSystemPickerAfterCancellation() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        if (Build.VERSION.SDK_INT >= 33) {
            instrumentation.uiAutomation.grantRuntimePermission(context.packageName, Manifest.permission.POST_NOTIFICATIONS)
        }
        val manager = context.getSystemService(NotificationManager::class.java)
        val continueDownload = CompletableDeferred<Unit>()
        val name = "codex-download-fixture-${UUID.randomUUID()}.apk"
        val downloadPath = "/sdcard/Download/$name"
        fun downloadNotice() = manager.activeNotifications.singleOrNull {
            it.notification.channelId == MESSAGE_DOWNLOAD_CHANNEL &&
                it.notification.extras.getCharSequence(Notification.EXTRA_TEXT)?.toString() == name
        }
        val link = "C:/workspace/$name"
        val block = ByteArray(64 * 1024) { (it xor (it ushr 7) xor 0xa5).toByte() }
        val blocks = 176
        val metadata = AttachmentDownloadMetadata(name, block.size.toLong() * blocks)
        val attachment = MessageAttachment("package", "answer", name, "file", canOpen = true, size = 9L * 1024 * 1024, linkTarget = link)
        val message = Message("answer", "assistant", "[APK fixture](<$link>)", attachments = listOf(attachment))
        val target = MessageMediaTarget("download-chat", "turn", message.id, attachment.id)
        val owner = ScreenState(
            selectedId = target.threadId,
            serverUrl = "https://download-fixture.invalid",
            session = Session(1, "fixture-server", "fixture-account", Capabilities(historicalAttachments = true),
                "fixture-device", "fixture-access", "fixture-refresh", Long.MAX_VALUE, Long.MAX_VALUE),
            mediaActive = true,
        ).messageMediaUiOwner()
        val lookups = mutableListOf<MessageMediaTarget>()
        val transfers = mutableListOf<MessageMediaTarget>()
        val actions = object : MessageMediaUiActions {
            override fun currentMessageMediaOwner() = owner
            override suspend fun readMessageDownloadMetadata(owner: MessageMediaUiOwner, target: MessageMediaTarget): AttachmentDownloadMetadata {
                assertEquals("The download must use the original selected owner", currentMessageMediaOwner(), owner)
                synchronized(lookups) { lookups += target }
                return metadata
            }
            override suspend fun saveMessageDownload(
                owner: MessageMediaUiOwner,
                target: MessageMediaTarget,
                metadata: AttachmentDownloadMetadata,
                openOutput: () -> OutputStream,
            ) {
                assertEquals("The stream must use the original selected owner", currentMessageMediaOwner(), owner)
                assertEquals(name, metadata.name)
                assertEquals(block.size.toLong() * blocks, metadata.sizeBytes)
                synchronized(transfers) { transfers += target }
                withContext(Dispatchers.IO) {
                    openOutput().use { output ->
                        repeat(blocks / 2) { output.write(block) }
                        continueDownload.await()
                        repeat(blocks / 2) { output.write(block) }
                    }
                }
            }
            override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) =
                error("Saving the file link must not open the preview")
            override fun closeMessagePreview() = Unit
        }
        compose.setFixtureContent {
            ChatTheme("dark") {
                Surface(Modifier.fillMaxSize()) {
                    ProvideMessageMediaDownload(actions) {
                        Box(Modifier.safeDrawingPadding()) { MessageMarkdown(message, target.turnId, actions) }
                    }
                }
            }
        }

        try {
            assertFalse("The synthetic destination must not already exist", fileSize(downloadPath) != null)
            openConfirmation(metadata, "APK fixture")
            assertFalse("Checking file size must not open DocumentsUI", device.hasObject(By.res("android:id/button1")))
            compose.onNodeWithTag("file-download-cancel").performClick()
            assertFalse("Cancelling the size confirmation must leave Downloads untouched", fileSize(downloadPath) != null)
            synchronized(transfers) { assertTrue("Cancelling the size confirmation must not stream the file", transfers.isEmpty()) }

            openPicker(metadata)
            if (device.executeShellCommand("dumpsys input_method").contains("mInputShown=true")) device.pressBack()
            device.pressBack()
            assertTrue("Cancelling must close the system save dialog", device.wait(Until.gone(By.res("android:id/button1")), 5000))
            assertFalse("Cancelling must leave Downloads untouched", fileSize(downloadPath) != null)
            synchronized(transfers) { assertTrue("Cancelling DocumentsUI must not stream the file", transfers.isEmpty()) }
            assertEquals("Cancelling before the transfer must not post a notification", null, downloadNotice())

            openPicker(metadata)
            clickPickerItem(By.desc("Show roots"))
            clickPickerItem(By.res("android:id/title").text("Downloads"))
            clickPickerItem(By.res("android:id/button1").enabled(true))
            assertTrue("Saving must return from the system save dialog", device.wait(Until.gone(By.res("android:id/button1")), 5000))
            compose.waitUntil(15000) { downloadNotice()?.notification?.extras?.getInt(Notification.EXTRA_PROGRESS) == 50 }
            val progress = requireNotNull(downloadNotice())
            assertEquals(100, progress.notification.extras.getInt(Notification.EXTRA_PROGRESS_MAX))
            assertTrue(progress.isOngoing)
            continueDownload.complete(Unit)
            compose.waitUntil(15000) {
                downloadNotice()?.notification?.extras?.getCharSequence(Notification.EXTRA_TITLE)?.toString() ==
                    context.getString(R.string.file_download_saved)
            }
            val saved = requireNotNull(downloadNotice())
            assertEquals("The result must replace the progress notification", progress.key, saved.key)
            assertFalse(saved.isOngoing)
            assertEquals(0, saved.notification.extras.getInt(Notification.EXTRA_PROGRESS_MAX))
            assertEquals(metadata.sizeBytes, fileSize(downloadPath))
            val expectedSha = MessageDigest.getInstance("SHA-256").apply { repeat(blocks) { update(block) } }
                .digest().joinToString("") { "%02x".format(it) }
            val savedSha = device.executeShellCommand("sha256sum $downloadPath").trim().substringBefore(' ')
            assertEquals("The system Downloads file must contain the exact source bytes", expectedSha, savedSha)
            synchronized(lookups) { assertEquals("Every confirmation must check the exact source", List(3) { target }, lookups) }
            synchronized(transfers) { assertEquals("Only the accepted destination may stream the source", listOf(target), transfers) }
        } finally {
            continueDownload.complete(Unit)
            downloadNotice()?.let { manager.cancel(it.tag, it.id) }
            device.executeShellCommand("rm -f -- $downloadPath")
        }
    }

    @Test fun workspaceLinksPastFirstEightUseTheExactPreviewAndDownload() {
        val screenshots = (1..8).map { number ->
            MessageAttachment("image-$number", "native-answer", "screen-$number.png", "file",
                canOpen = true, linkTarget = "C:/workspace/design/screen-$number.png")
        }
        val denied = MessageAttachment("outside", "native-answer", "outside.md", "file", linkTarget = "C:/other/outside.md")
        val report = MessageAttachment("report", "native-answer", "review.md", "file",
            canOpen = true, linkTarget = "C:/workspace/design/review.md")
        val prototypeName = "codex-prototype-fixture-${UUID.randomUUID()}.html"
        val downloadPath = "/sdcard/Download/$prototypeName"
        val prototype = MessageAttachment("prototype", "native-answer", prototypeName, "file",
            canOpen = true, linkTarget = "C:/workspace/design/$prototypeName")
        val links = listOf("Outside plan" to denied) + screenshots.mapIndexed { index, attachment ->
            "Screenshot ${index + 1}" to attachment
        } + listOf("Review map" to report, "Prototype" to prototype)
        val message = Message(
            "answer", "assistant", links.joinToString("\n\n") { (label, file) -> "[$label](<${file.linkTarget}>)" },
            attachments = listOf(denied) + screenshots.take(7), attachmentsTruncated = true,
            additionalWorkspaceLinks = listOf(screenshots.last(), report, prototype), additionalWorkspaceLinksTruncated = false,
        )
        val target = MessageMediaTarget("download-chat", "turn", message.id, prototype.id)
        val owner = ScreenState(
            selectedId = target.threadId, serverUrl = "https://download-fixture.invalid",
            session = Session(1, "fixture-server", "fixture-account", Capabilities(historicalAttachments = true),
                "fixture-device", "fixture-access", "fixture-refresh", Long.MAX_VALUE, Long.MAX_VALUE),
            mediaActive = true,
        )
        val bytes = "<html><body>Exact prototype bytes</body></html>".toByteArray()
        val metadata = AttachmentDownloadMetadata(prototype.name, bytes.size.toLong())
        val previews = mutableListOf<MessageMediaTarget>()
        val lookups = mutableListOf<MessageMediaTarget>()
        val transfers = mutableListOf<MessageMediaTarget>()
        val actions = object : MessageMediaUiActions {
            override fun currentMessageMediaOwner() = owner.messageMediaUiOwner()
            override suspend fun readMessageDownloadMetadata(owner: MessageMediaUiOwner, target: MessageMediaTarget): AttachmentDownloadMetadata {
                assertEquals(currentMessageMediaOwner(), owner)
                synchronized(lookups) { lookups += target }
                return metadata
            }
            override suspend fun saveMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget,
                metadata: AttachmentDownloadMetadata, openOutput: () -> OutputStream) {
                assertEquals(currentMessageMediaOwner(), owner)
                assertEquals(prototype.name, metadata.name)
                assertEquals(bytes.size.toLong(), metadata.sizeBytes)
                synchronized(transfers) { transfers += target }
                withContext(Dispatchers.IO) { openOutput().use { it.write(bytes) } }
            }
            override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) {
                previews += MessageMediaTarget(target.threadId, turnId, messageId, attachmentId)
            }
            override fun closeMessagePreview() = Unit
        }
        compose.setFixtureContent {
            ChatTheme("dark") {
                Surface(Modifier.fillMaxSize()) {
                    ProvideMessageMediaDownload(actions) {
                        Column(Modifier.safeDrawingPadding().verticalScroll(rememberScrollState())) {
                            MessageMarkdown(message, target.turnId, actions)
                            MessageAttachments(message, target.turnId, owner.messageMediaUi(), actions)
                        }
                    }
                }
            }
        }

        try {
            compose.onNodeWithText("Outside plan").performTouchInput { click(center) }
            compose.onNodeWithTag("file-link-preview").assertIsNotEnabled()
            compose.onNodeWithTag("file-link-save").assertIsNotEnabled()
            compose.onNodeWithText(compose.activity.getString(R.string.goal_close)).performClick()
            compose.onNodeWithText("Screenshot 2").performScrollTo().performTouchInput { click(center) }
            compose.onNodeWithTag("file-link-preview").assertIsEnabled().performClick()
            compose.onNodeWithText("Review map").performScrollTo().performTouchInput { click(center) }
            compose.onNodeWithTag("file-link-preview").assertIsEnabled().performClick()
            compose.onNodeWithText(compose.activity.getString(R.string.ui_more_attachments_note)).assertDoesNotExist()
            compose.runOnIdle {
                assertEquals(listOf(target.copy(attachmentId = screenshots[1].id), target.copy(attachmentId = report.id)), previews)
            }

            compose.onNodeWithText("Prototype").performScrollTo()
            openPicker(metadata, "Prototype")
            clickPickerItem(By.desc("Show roots"))
            clickPickerItem(By.res("android:id/title").text("Downloads"))
            clickPickerItem(By.res("android:id/button1").enabled(true))
            assertTrue(device.wait(Until.gone(By.res("android:id/button1")), 5000))
            compose.waitUntil(15000) { fileSize(downloadPath) == metadata.sizeBytes }
            val sha = MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
            assertEquals(sha, device.executeShellCommand("sha256sum $downloadPath").trim().substringBefore(' '))
            synchronized(lookups) { assertEquals(listOf(target), lookups) }
            synchronized(transfers) { assertEquals(listOf(target), transfers) }
        } finally {
            device.executeShellCommand("rm -f -- $downloadPath")
        }
    }

    @Test fun oversizedPreviewOpensDownloadConfirmationWithoutReadingBytes() {
        val name = "large-report.md"
        val target = MessageMediaTarget("download-chat", "turn", "displayed-answer", "large-report")
        val attachment = MessageAttachment(target.attachmentId, "native-answer", name, "file", canOpen = true,
            size = 19L * 1024 * 1024, linkTarget = "C:/workspace/$name")
        val exactSize = MAX_MESSAGE_FILE_PREVIEW_BYTES + 17L
        val metadata = AttachmentDownloadMetadata(name, exactSize, sourceItemId = attachment.itemId, target = target)
        val message = Message(target.messageId, "assistant", "", attachments = listOf(attachment))
        val history = HistoryPage(1, target.threadId, listOf(Turn(target.turnId, "completed", messages = listOf(message))),
            revision = "oversized-preview", observedAt = 1)
        val state = mutableStateOf(ScreenState(
            selectedId = target.threadId,
            serverUrl = "https://download-fixture.invalid",
            session = Session(1, "fixture-server", "fixture-account", Capabilities(historicalAttachments = true),
                "fixture-device", "fixture-access", "fixture-refresh", Long.MAX_VALUE, Long.MAX_VALUE),
            history = history,
            mediaActive = true,
            mediaPreview = target,
            messageMedia = mapOf(target to MessageMediaState(busy = true)),
        ))
        val metadataReads = AtomicInteger()
        val transfers = AtomicInteger()
        val actions = object : MessageMediaUiActions {
            override fun currentMessageMediaOwner() = state.value.messageMediaUiOwner()
            override suspend fun readMessageDownloadMetadata(owner: MessageMediaUiOwner, target: MessageMediaTarget): AttachmentDownloadMetadata {
                metadataReads.incrementAndGet()
                return metadata
            }
            override suspend fun saveMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget,
                metadata: AttachmentDownloadMetadata, openOutput: () -> OutputStream) {
                transfers.incrementAndGet()
            }
            override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun closeMessagePreview() { state.value = state.value.copy(mediaPreview = null) }
        }
        compose.setFixtureContent {
            ChatTheme("dark") {
                Surface(Modifier.fillMaxSize()) {
                    ProvideMessageMediaDownload(actions) {
                        MessageAttachmentPreview(state.value.messageMediaUi(includePreview = true), actions)
                    }
                }
            }
        }

        compose.onNodeWithTag("message-media-preview").assertIsDisplayed()
        compose.runOnIdle {
            state.value = state.value.copy(messageMedia = mapOf(target to MessageMediaState(downloadRequired = metadata)))
        }
        assertConfirmation(metadata)
        compose.onNodeWithTag("file-download-confirm").assertIsEnabled()
        compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
        assertEquals("The confirmation must reuse the admitted metadata", 0, metadataReads.get())
        assertFalse("The destination picker must wait for confirmation", device.hasObject(By.res("android:id/button1")))
        assertEquals("The attachment must only stream after consent and destination selection", 0, transfers.get())

        compose.onNodeWithTag("file-download-cancel").assertIsEnabled().performClick()
        compose.onNodeWithTag("file-download-confirm").assertDoesNotExist()
        compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
        assertEquals("Cancellation must not stream the attachment", 0, transfers.get())

        compose.runOnIdle {
            state.value = state.value.copy(mediaPreview = target, messageMedia = mapOf(target to MessageMediaState(busy = true)))
        }
        compose.onNodeWithTag("message-media-save").assertIsEnabled().performClick()
        assertConfirmation(metadata)
        compose.runOnIdle {
            state.value = state.value.copy(messageMedia = mapOf(target to MessageMediaState(downloadRequired = metadata)))
        }
        compose.onNodeWithTag("file-download-cancel").assertIsEnabled().performClick()
        compose.onNodeWithTag("file-download-confirm").assertDoesNotExist()
        assertEquals("A manual cancellation must not start a second confirmation", 1, metadataReads.get())
        assertEquals("Cancellation must not stream the attachment", 0, transfers.get())
    }

    // UiAutomation executes a command directly, so the UUID path needs no shell quoting.
    private fun fileSize(path: String) = device.executeShellCommand("stat -c %s $path").trim().toLongOrNull()

    private fun openConfirmation(metadata: AttachmentDownloadMetadata, label: String) {
        compose.onNodeWithText(label).performTouchInput { click(center) }
        compose.onNodeWithTag("file-link-save").assertIsEnabled().performClick()
        assertConfirmation(metadata)
    }

    private fun assertConfirmation(metadata: AttachmentDownloadMetadata) {
        val context = compose.activity
        val bytes = NumberFormat.getIntegerInstance(context.resources.configuration.locales[0]).format(metadata.sizeBytes)
        val size = if (metadata.sizeBytes < 1024) context.getString(R.string.file_download_size_bytes, bytes)
            else context.getString(R.string.file_download_size, Formatter.formatShortFileSize(context, metadata.sizeBytes), bytes)
        compose.onNodeWithTag("file-download-name").assertTextEquals(metadata.name)
        compose.onNodeWithTag("file-download-size").assertTextEquals(size)
    }

    private fun openPicker(metadata: AttachmentDownloadMetadata, label: String = "APK fixture") {
        openConfirmation(metadata, label)
        compose.onNodeWithTag("file-download-confirm").assertIsEnabled().performClick()
        assertTrue("DocumentsUI must show its native Save button", device.wait(Until.hasObject(By.res("android:id/button1")), 10000))
        assertTrue("The native picker must suggest the original APK filename", device.wait(Until.hasObject(By.text(metadata.name)), 5000))
    }

    private fun clickPickerItem(selector: BySelector) {
        val deadline = SystemClock.uptimeMillis() + 10000
        while (SystemClock.uptimeMillis() < deadline) {
            val item = device.wait(Until.findObject(selector), 1000) ?: continue
            try {
                item.click()
                return
            } catch (_: StaleObjectException) { }
        }
        val directory = compose.activity.getExternalFilesDir(null)
        device.takeScreenshot(File(directory, "message-download-picker-failure.png"))
        device.dumpWindowHierarchy(File(directory, "message-download-picker-failure.xml"))
        error("The expected native picker item did not become available: $selector")
    }
}
