package dev.codex.mobile

import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Capture the reopened conversation only after real private-state restoration. */
class LaunchReadyScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    @Test fun reopenShowsTheConversationBeforeCapture() {
        compose.waitUntil(20000) {
            runCatching { compose.onNodeWithTag("history-list").fetchSemanticsNode().config[SemanticsProperties.StateDescription].endsWith("Up to date") }.getOrDefault(false)
        }
        compose.onNodeWithTag("draft-input").assertIsDisplayed()
        compose.onNodeWithText("You can continue this conversation on your PC.").assertIsDisplayed()
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle()
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "conversation.png")))
    }
}
