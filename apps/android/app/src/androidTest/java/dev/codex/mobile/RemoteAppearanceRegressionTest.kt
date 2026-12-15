package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Direct phone-reference regressions for the current APK. */
class RemoteAppearanceRegressionTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    @Test fun darkConversationHasBlackCanvasAndCompactIdleComposer() {
        compose.waitUntil(20000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        clearKnownLauncherDialog(compose.activity, device, "remote-appearance")
        compose.waitForIdle(); device.waitForIdle()
        val file = File(compose.activity.getExternalFilesDir(null), "remote-compact.png")
        assertTrue(device.takeScreenshot(file))
        val pixels = requireNotNull(android.graphics.BitmapFactory.decodeFile(file.path))
        try {
            assertEquals("Regression: Remote dark conversation canvas must be black", android.graphics.Color.BLACK, pixels.getPixel(pixels.width - 2, pixels.height / 2))
        } finally { pixels.recycle() }
        compose.onNodeWithTag("remote-header").assertIsDisplayed()
        compose.onNodeWithTag("chat-switcher").assertIsDisplayed()
        compose.onNodeWithTag("header-overflow").assertIsDisplayed()
        val compactHeight = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot.height / compose.activity.resources.displayMetrics.density
        assertTrue("Unfocused composer must have only one row", compactHeight <= 60f)
        compose.onNodeWithTag("model-picker").assertDoesNotExist()
        compose.onNodeWithTag("draft-input").performClick()
        compose.waitUntil(5000) { compose.onAllNodesWithTag("model-picker").fetchSemanticsNodes().isNotEmpty() }
        val controller = compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.composer?.models?.any { it.id == controller.state.value.selectedModel } == true }
        val state = controller.state.value
        val model = state.composer!!.models.first { it.id == state.selectedModel }
        compose.onNodeWithTag("model-picker").assertIsDisplayed().assertTextContains(model.label.removePrefix("GPT-").removePrefix("GPT‑"))
        state.selectedEffort?.let { compose.onNodeWithTag("model-picker").assertTextContains(effortLabel(it), substring = true) }
        val height = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot.height / compose.activity.resources.displayMetrics.density
        // Expanded input and a shared action/settings row; no model footer.
        assertTrue("Expanded composer must remain compact with its required controls, actual height=$height dp", height <= 112f)
    }
}
