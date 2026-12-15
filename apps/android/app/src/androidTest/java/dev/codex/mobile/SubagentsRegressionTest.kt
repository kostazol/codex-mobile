package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Run against the signed 0.4 baseline before the new signed update. */
class SubagentsRegressionTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    @Test fun parentChatOffersActualSubagentNavigation() {
        compose.waitUntil(20000) { compose.onAllNodesWithTag("header-overflow").fetchSemanticsNodes().isNotEmpty() }
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        clearKnownLauncherDialog(compose.activity, device, "subagents-regression")
        compose.onNodeWithTag("header-overflow").performClick()
        assertTrue("Regression: parent chat has no Subagents navigation action", compose.onAllNodesWithTag("subagents-open").fetchSemanticsNodes().size == 1)
        compose.onNodeWithTag("subagents-open").assertIsDisplayed()
        device.pressBack()
    }
}
