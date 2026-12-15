package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Real Compose navigation and HTTP child reads; no child command is submitted. */
class SubagentsScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private val device get() = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun waitTag(tag: String) = compose.waitUntil(15000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun parentReady() = compose.waitUntil(15000) {
        runCatching {
            compose.onNodeWithTag("history-list").fetchSemanticsNode().config[SemanticsProperties.StateDescription] == "20 turns; Up to date" &&
                compose.onNodeWithTag("answer-question").fetchSemanticsNode().config[SemanticsProperties.StateDescription].endsWith("current")
        }.getOrDefault(false)
    }
    private fun capture(name: String) {
        clearKnownLauncherDialog(compose.activity, device, name.removeSuffix(".png"))
        compose.waitForIdle(); device.waitForIdle()
        compose.onNodeWithText("Could not save local state.").assertDoesNotExist()
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
    private fun agents() {
        compose.onNodeWithTag("header-overflow").performClick()
        compose.onNodeWithTag("subagents-open").performClick()
        waitTag("subagents-list")
    }
    private fun child(id: String, title: String) {
        compose.onNodeWithTag("subagent-$id").performClick()
        compose.waitUntil(15000) { saved().selectedId == id }
        waitTag("subagent-read-only")
        compose.onNodeWithTag("chat-switcher").assertTextContains(title, substring = true)
        compose.onNodeWithTag("draft-input").assertDoesNotExist()
        compose.onNodeWithTag("voice-input").assertDoesNotExist()
        compose.onNodeWithTag("send-message").assertDoesNotExist()
        compose.onNodeWithTag("answer-question").assertDoesNotExist()
        compose.onNodeWithTag("subagent-back").assertIsDisplayed()
        compose.waitUntil(15000) {
            runCatching { compose.onNodeWithTag("history-list").fetchSemanticsNode().config[SemanticsProperties.StateDescription].endsWith("Up to date") }.getOrDefault(false)
        }
    }

    @Test fun childSessionsRemainSeparateAndReturnPreservesParentReadingAndDraft() {
        waitTag("draft-input")
        assertEquals("chat-01", saved().selectedId)
        lateinit var controller: MobileController
        compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        for (attempt in 0 until 24) {
            if (controller.state.value.timelines["chat-01-turn-20"]?.page != null) break
            compose.loadEarlierPageFromTop()
        }
        assertNotNull("The parent reading anchor must have a source event page", controller.state.value.timelines["chat-01-turn-20"]?.page)
        compose.waitUntil(10000) {
            runCatching { compose.onNodeWithTag("history-list").fetchSemanticsNode().config[SemanticsProperties.StateDescription].startsWith("20 turns;") }.getOrDefault(false)
        }
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("turn-chat-01-turn-20"))
        parentReady()
        compose.onNodeWithTag("turn-chat-01-turn-20").assertIsDisplayed()
        val anchor = compose.onNodeWithTag("turn-chat-01-turn-20").fetchSemanticsNode().boundsInRoot.top
        agents()
        waitTag("subagent-agent-design")
        compose.onNodeWithTag("subagent-agent-tests").assertIsDisplayed()
        compose.onNodeWithTag("subagent-agent-docs").assertIsDisplayed()
        compose.onNodeWithTag("subagent-chat-02").assertDoesNotExist()
        capture("subagents-list.png")
        child("agent-design", "Design review")
        compose.onNodeWithTag("turn-agent-design-turn-35").assertIsDisplayed()
        assertEquals("Remember this private draft", saved().drafts["chat-01"])
        capture("subagent-conversation.png")
        compose.onNodeWithTag("subagent-back").performClick()
        compose.waitUntil(15000) { saved().selectedId == "chat-01" && compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        parentReady()
        compose.onNodeWithTag("turn-chat-01-turn-20").assertIsDisplayed()
        val returned = compose.onNodeWithTag("turn-chat-01-turn-20").fetchSemanticsNode().boundsInRoot.top
        assertTrue("Returning from a child must preserve the parent's reading anchor", kotlin.math.abs(returned - anchor) <= 4f)
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")
        capture("subagent-parent-return.png")

        agents(); waitTag("subagent-agent-design"); child("agent-design", "Design review")
        agents(); waitTag("subagent-agent-design-review"); child("agent-design-review", "Nested design review")
        capture("subagent-nested.png")
        device.pressBack()
        compose.waitUntil(10000) { saved().selectedId == "agent-design" }
        compose.activityRule.scenario.recreate()
        waitTag("subagent-read-only")
        assertEquals("agent-design", saved().selectedId)
        compose.onNodeWithTag("chat-switcher").assertTextContains("Design review", substring = true)
        compose.onNodeWithTag("subagent-back").performClick()
        compose.waitUntil(15000) { saved().selectedId == "chat-01" && compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")
        assertTrue(saved().pendingCommands.isEmpty())
        assertTrue(saved().parentChats.isEmpty())
    }
}
