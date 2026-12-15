package dev.codex.mobile

import android.Manifest
import android.content.pm.PackageManager
import android.view.View
import android.view.ViewGroup
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import androidx.lifecycle.ViewModelProvider
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Real AudioRecord UI without an Android RecognitionService; no acoustic claim. */
class DictationScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun waitTag(tag: String) = compose.waitUntil(15000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun recordedMilliseconds() = runCatching {
        compose.onNodeWithTag("voice-duration").fetchSemanticsNode().config[SemanticsProperties.StateDescription].substringBefore(' ').toLong()
    }.getOrDefault(0L)
    private fun keepsScreenOn(view: View): Boolean = view.keepScreenOn || (view is ViewGroup && (0 until view.childCount).any { keepsScreenOn(view.getChildAt(it)) })

    @Test fun microphoneRecordsAndCancelsWithoutRecognitionProvider() {
        assertEquals("The isolated UI runner must grant microphone permission", PackageManager.PERMISSION_GRANTED, compose.activity.checkSelfPermission(Manifest.permission.RECORD_AUDIO))
        waitTag("draft-input")
        val originalDraft = saved().drafts["chat-01"].orEmpty()
        assertEquals("Remember this private draft", originalDraft)
        val originalKeepAwake = saved().keepAwake
        compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller.keepAwake(false) }
        try {
        compose.waitUntil(5000) { !compose.runOnIdle { keepsScreenOn(compose.activity.window.decorView) } }
        compose.onNodeWithTag("draft-input").performClick()
        compose.waitUntil(5000) { compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true }
        compose.onNodeWithTag("voice-input").performClick()
        waitTag("voice-recording")
        compose.waitUntil(10000) { recordedMilliseconds() >= 300 }
        assertTrue("Original recording strip retains the already open keyboard", compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true)
        compose.onNodeWithTag("draft-input").assertDoesNotExist()
        compose.onNodeWithTag("voice-input").assertDoesNotExist()
        val recordingBounds = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInWindow
        assertTrue("Recording replaces the editor with one action row", recordingBounds.height / compose.activity.resources.displayMetrics.density <= 56f)
        assertTrue("Explicit recording must keep its screen on even when ordinary keep-awake is off", compose.runOnIdle { keepsScreenOn(compose.activity.window.decorView) })
        compose.onNodeWithTag("voice-finish").assertIsDisplayed().assertIsEnabled()
        compose.onNodeWithTag("voice-cancel").assertIsDisplayed().assertIsEnabled()
        assertEquals(originalDraft, saved().drafts["chat-01"])
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        clearKnownLauncherDialog(compose.activity, device, "dictation-recording")
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "dictation-recording.png")))
        compose.onNodeWithTag("voice-cancel").performClick()
        compose.onNodeWithTag("voice-recording").assertDoesNotExist()
        compose.onNodeWithTag("voice-transcribing").assertDoesNotExist()
        compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals(originalDraft)
        compose.waitUntil(5000) { !compose.runOnIdle { keepsScreenOn(compose.activity.window.decorView) } }
        assertTrue(saved().pendingCommands.isEmpty())

        compose.onNodeWithTag("voice-input").performClick()
        waitTag("voice-recording")
        compose.activityRule.scenario.recreate()
        waitTag("draft-input")
        compose.onNodeWithTag("voice-recording").assertDoesNotExist()
        compose.onNodeWithTag("voice-transcribing").assertDoesNotExist()
        compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals(originalDraft)
        assertEquals(originalDraft, saved().drafts["chat-01"])
        } finally {
            compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller.keepAwake(originalKeepAwake) }
        }
    }
}
