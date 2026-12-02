package dev.codex.mobile

import android.app.Activity
import android.app.Application
import android.os.Bundle
import android.os.SystemClock
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertIsEnabled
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
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Synthetic source; the real system picker and destination bytes are exercised. */
class MessageDownloadRecoveryScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val device get() = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())

    private inner class Fixture {
        val name = "download-recreation-${UUID.randomUUID()}.bin"
        val path = "/sdcard/Download/$name"
        val bytes = ByteArray(512 * 1024) { (it xor (it ushr 5) xor 0x53).toByte() }
        val target = MessageMediaTarget("recreation-chat", "turn", "answer", "file")
        private val link = "C:/workspace/$name"
        private val attachment = MessageAttachment(target.attachmentId, "original-source-item", name, "file",
            canOpen = true, size = bytes.size.toLong(), linkTarget = link)
        private val message = Message(target.messageId, "assistant", "[Recovery fixture](<$link>)", attachments = listOf(attachment))
        val metadata = AttachmentDownloadMetadata(name, bytes.size.toLong(), attachment.itemId, target)
        @Volatile var owner = MessageMediaUiOwner(UiConnection("https://recreation.invalid", "server", "account"),
            target.threadId, null, true, "device", 7)
        val saves = AtomicInteger()
        @Volatile var actions: MessageMediaUiActions = newActions()
        // Use the exact same root lambda after recreation so Compose saved-state
        // keys are stable rather than depending on two different test call sites.
        val content: @Composable () -> Unit = { Content() }

        fun newActions() = object : MessageMediaUiActions {
            override fun currentMessageMediaOwner() = owner
            override suspend fun readMessageDownloadMetadata(owner: MessageMediaUiOwner, target: MessageMediaTarget): AttachmentDownloadMetadata {
                assertEquals(this@Fixture.owner, owner); assertEquals(this@Fixture.target, target)
                return metadata
            }
            override suspend fun saveMessageDownload(owner: MessageMediaUiOwner, target: MessageMediaTarget,
                metadata: AttachmentDownloadMetadata, openOutput: () -> OutputStream) {
                assertEquals("Restored requests must retain the original owner", this@Fixture.owner, owner)
                assertEquals(this@Fixture.target, target)
                assertEquals("Source identity is not a serializable wire metadata field", this@Fixture.metadata, metadata)
                withContext(Dispatchers.IO) { openOutput().use { it.write(bytes) } }
                saves.incrementAndGet()
            }
            override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) = error("Download must not open a preview")
            override fun closeMessagePreview() = Unit
        }

        @Composable fun Content() {
            ChatTheme("dark") {
                Surface(Modifier.fillMaxSize()) {
                    ProvideMessageMediaDownload(actions) {
                        Box(Modifier.safeDrawingPadding()) { MessageMarkdown(message, target.turnId, actions) }
                    }
                }
            }
        }
    }

    @Test fun confirmedPickerRequestSurvivesActivityRecreationAndWritesExactBytes() {
        val fixture = Fixture()
        val original = compose.activity
        try {
            compose.setFixtureContent(fixture.content)
            openPicker(fixture)
            recreateBehindPicker(original, fixture)
            finishPicker()
            assertSaved(fixture)
        } finally { clean(fixture) }
    }

    private fun recreateBehindPicker(original: MainActivity, fixture: Fixture) {
        // Capture the original while resumed. ActivityScenario.recreate() first
        // forces RESUMED, which is impossible behind a foreground document picker.
        val app = original.application
        val replacement = AtomicReference<MainActivity>()
        val recreated = CountDownLatch(1)
        val callback = object : Application.ActivityLifecycleCallbacks {
            override fun onActivityPostCreated(activity: Activity, savedInstanceState: Bundle?) {
                if (activity is MainActivity && activity !== original) {
                    activity.setContent(content = fixture.content)
                    replacement.set(activity)
                    recreated.countDown()
                }
            }
            override fun onActivityCreated(activity: Activity, state: Bundle?) = Unit
            override fun onActivityStarted(activity: Activity) = Unit
            override fun onActivityResumed(activity: Activity) = Unit
            override fun onActivityPaused(activity: Activity) = Unit
            override fun onActivityStopped(activity: Activity) = Unit
            override fun onActivitySaveInstanceState(activity: Activity, state: Bundle) = Unit
            override fun onActivityDestroyed(activity: Activity) = Unit
        }
        app.registerActivityLifecycleCallbacks(callback)
        try {
            InstrumentationRegistry.getInstrumentation().runOnMainSync { original.recreate() }
            assertTrue("The stopped host must recreate while DocumentsUI stays foreground", recreated.await(10, TimeUnit.SECONDS))
            assertNotSame("A new host instance must receive the restored result", original, replacement.get())
            assertTrue("Recreation must leave the system picker open", device.wait(Until.hasObject(By.res("android:id/button1")), 5000))
        } finally { app.unregisterActivityLifecycleCallbacks(callback) }
    }

    @Test fun confirmedPickerRequestSurvivesSavedStateRestorationWithNewActions() {
        val fixture = Fixture()
        val original = compose.activity
        try {
            compose.setFixtureContent(fixture.content)
            openPicker(fixture)
            // New actions model a reconstructed controller. Actual Activity saved
            // state restores the request; the original remembered request is gone.
            fixture.actions = fixture.newActions()
            recreateBehindPicker(original, fixture)
            finishPicker()
            assertSaved(fixture)
        } finally { clean(fixture) }
    }

    @Test fun restoredPickerRequestRefusesRetiredOwnerWithoutOpeningTheDestination() {
        val fixture = Fixture()
        val original = compose.activity
        try {
            compose.setFixtureContent(fixture.content)
            openPicker(fixture)
            fixture.owner = fixture.owner.copy(downloadSelection = fixture.owner.downloadSelection + 1)
            fixture.actions = fixture.newActions()
            recreateBehindPicker(original, fixture)
            finishPicker()
            compose.waitForIdle()
            assertEquals("A stale owner must never dispatch a stream", 0, fixture.saves.get())
            assertEquals("The picker may create an empty file, but app bytes must not be written", 0L, fileSize(fixture.path))
        } finally { clean(fixture) }
    }

    private fun openPicker(fixture: Fixture) {
        assertNull("The synthetic destination must not already exist", fileSize(fixture.path))
        compose.onNodeWithText("Recovery fixture").performTouchInput { click(center) }
        compose.onNodeWithTag("file-link-save").assertIsEnabled().performClick()
        compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("file-download-confirm").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("file-download-confirm").performClick()
        assertTrue(device.wait(Until.hasObject(By.res("android:id/button1")), 10000))
        assertTrue(device.wait(Until.hasObject(By.text(fixture.name)), 5000))
    }

    private fun finishPicker() {
        clickPickerItem(By.desc("Show roots"))
        clickPickerItem(By.res("android:id/title").text("Downloads"))
        clickPickerItem(By.res("android:id/button1").enabled(true))
        assertTrue("The native picker must return", device.wait(Until.gone(By.res("android:id/button1")), 5000))
    }

    private fun assertSaved(fixture: Fixture) {
        compose.waitUntil(15000) { fixture.saves.get() == 1 && fileSize(fixture.path) == fixture.bytes.size.toLong() }
        val expected = MessageDigest.getInstance("SHA-256").digest(fixture.bytes).joinToString("") { "%02x".format(it) }
        val actual = device.executeShellCommand("sha256sum ${fixture.path}").trim().substringBefore(' ')
        assertEquals("Recreation must preserve the complete source bytes", expected, actual)
        assertEquals("The recovered picker result must stream once", 1, fixture.saves.get())
    }

    private fun fileSize(path: String) = device.executeShellCommand("stat -c %s $path").trim().toLongOrNull()
    private fun clean(fixture: Fixture) { device.executeShellCommand("rm -f -- ${fixture.path}") }
    private fun clickPickerItem(selector: BySelector) {
        val deadline = SystemClock.uptimeMillis() + 10000
        while (SystemClock.uptimeMillis() < deadline) {
            val item = device.wait(Until.findObject(selector), 1000) ?: continue
            try { item.click(); return } catch (_: StaleObjectException) { }
        }
        val directory = InstrumentationRegistry.getInstrumentation().targetContext.getExternalFilesDir(null)
        device.takeScreenshot(File(directory, "download-recovery-picker-failure.png"))
        device.dumpWindowHierarchy(File(directory, "download-recovery-picker-failure.xml"))
        error("The enabled picker item did not appear: $selector")
    }
}
