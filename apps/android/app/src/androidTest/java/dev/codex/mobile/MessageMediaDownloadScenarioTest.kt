package dev.codex.mobile

import android.os.SystemClock
import android.text.format.Formatter
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.Surface
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.click
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTouchInput
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.BySelector
import androidx.test.uiautomator.StaleObjectException
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import java.io.File
import java.io.OutputStream
import java.security.MessageDigest
import java.text.NumberFormat
import java.util.UUID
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

    @Test fun workspaceApkSavesExactBytesThroughTheSystemPickerAfterCancellation() {
        val name = "codex-download-fixture-${UUID.randomUUID()}.apk"
        val downloadPath = "/sdcard/Download/$name"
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
                withContext(Dispatchers.IO) { openOutput().use { output -> repeat(blocks) { output.write(block) } } }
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
            openConfirmation(metadata)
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

            openPicker(metadata)
            clickPickerItem(By.desc("Show roots"))
            clickPickerItem(By.res("android:id/title").text("Downloads"))
            clickPickerItem(By.res("android:id/button1").enabled(true))
            assertTrue("Saving must return from the system save dialog", device.wait(Until.gone(By.res("android:id/button1")), 5000))
            compose.waitUntil(15000) { fileSize(downloadPath) == metadata.sizeBytes }
            val expectedSha = MessageDigest.getInstance("SHA-256").apply { repeat(blocks) { update(block) } }
                .digest().joinToString("") { "%02x".format(it) }
            val savedSha = device.executeShellCommand("sha256sum $downloadPath").trim().substringBefore(' ')
            assertEquals("The system Downloads file must contain the exact source bytes", expectedSha, savedSha)
            synchronized(lookups) { assertEquals("Every confirmation must check the exact source", List(3) { target }, lookups) }
            synchronized(transfers) { assertEquals("Only the accepted destination may stream the source", listOf(target), transfers) }
        } finally {
            device.executeShellCommand("rm -f -- $downloadPath")
        }
    }

    // UiAutomation executes a command directly, so the UUID path needs no shell quoting.
    private fun fileSize(path: String) = device.executeShellCommand("stat -c %s $path").trim().toLongOrNull()

    private fun openConfirmation(metadata: AttachmentDownloadMetadata) {
        compose.onNodeWithText("APK fixture").performTouchInput { click(center) }
        compose.onNodeWithTag("file-link-save").assertIsEnabled().performClick()
        val context = compose.activity
        val bytes = NumberFormat.getIntegerInstance(context.resources.configuration.locales[0]).format(metadata.sizeBytes)
        val size = context.getString(R.string.file_download_size, Formatter.formatShortFileSize(context, metadata.sizeBytes), bytes)
        compose.onNodeWithTag("file-download-name").assertTextEquals(metadata.name)
        compose.onNodeWithTag("file-download-size").assertTextEquals(size)
    }

    private fun openPicker(metadata: AttachmentDownloadMetadata) {
        openConfirmation(metadata)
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
