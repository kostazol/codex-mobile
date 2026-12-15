package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Run against the signed old APK and the candidate to reproduce the reported UI defect. */
class HeaderRegressionTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()

    @Test fun conversationHeaderDoesNotPermanentlyExposeDeviceSettings() {
        compose.waitUntil(15000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        assertTrue("Regression: permanent settings action is visible in conversation header",
            compose.onAllNodesWithContentDescription("Device settings").fetchSemanticsNodes().isEmpty())
        compose.onNodeWithTag("mode-picker").assertDoesNotExist()
        compose.onNodeWithTag("chat-switcher").assertIsDisplayed()
    }
}
