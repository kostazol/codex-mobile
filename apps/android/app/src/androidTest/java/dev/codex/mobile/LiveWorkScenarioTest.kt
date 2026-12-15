package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import kotlinx.coroutines.runBlocking
import java.io.File
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

class LiveWorkRegressionTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    @Test fun currentWorkIsVisibleWithoutOpeningActivityOrMenus() {
        compose.waitUntil(15000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        compose.waitUntil(10000) { compose.onAllNodesWithTag("activity-headline").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("activity-headline").assertTextContains("Reading table contract")
        val timeline = runBlocking { EncryptedStore(compose.activity).load() }.session?.capabilities?.timeline == true
        if (timeline) {
            compose.waitUntil(15000) { runBlocking { EncryptedStore(compose.activity).load() }.timelines["chat-01"] != null }
            compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("timeline-subagent-agent-design-started"))
            compose.onNodeWithTag("timeline-subagent-agent-design-started").assertIsDisplayed()
        } else compose.onNodeWithTag("inline-subagent-agent-design").assertIsDisplayed()
    }
}

class LiveWorkScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    @Test fun inlineParticipantOpensSeparateSessionAndReturnsWithParentDraft() {
        compose.waitUntil(15000) { saved().timelines["chat-01"] != null }
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("timeline-subagent-agent-design-started"))
        compose.onNodeWithTag("timeline-subagent-agent-design-started").assertIsDisplayed()
        compose.onNodeWithTag("activity-headline").assertTextContains("Reading table contract")
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        clearKnownLauncherDialog(compose.activity, device, "live-work")
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "live-work.png")))
        compose.onNodeWithTag("timeline-subagent-agent-design-started").performClick()
        compose.waitUntil(15000) { saved().selectedId == "agent-design" && compose.onAllNodesWithTag("subagent-back").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("subagent-read-only").assertIsDisplayed()
        compose.onNodeWithTag("subagent-back").performClick()
        compose.waitUntil(15000) { saved().selectedId == "chat-01" && compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")
    }
}
