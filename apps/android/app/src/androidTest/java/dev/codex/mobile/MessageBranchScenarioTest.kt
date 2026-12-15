package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import java.io.File

class MessageBranchScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private fun capture(name: String) {
        compose.waitForIdle()
        assertTrue(UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
    @Test fun branchFromEarlierResponseOpensIndependentChatAndBackKeepsDraft() {
        val controller = compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.ready && controller.state.value.session != null }
        compose.runOnIdle { controller.select("chat-03") }
        compose.waitUntil(20000) { controller.state.value.history?.threadId == "chat-03" && controller.state.value.history?.turns?.lastOrNull()?.messages?.lastOrNull()?.branchable == true }
        compose.onNodeWithTag("draft-input").performTextReplacement("Keep the source draft")
        val turn = controller.state.value.history!!.turns.last()
        val answer = turn.messages.last()
        val action = "history-branch-${answer.id}"
        compose.waitUntil(15000) { compose.onAllNodesWithTag(action).fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag(action).performScrollTo().assertIsDisplayed().assertIsEnabled()
        capture("message-branch-action.png")
        compose.onNodeWithTag(action).performClick()
        compose.waitUntil(20000) { controller.state.value.selectedId?.startsWith("chat-branch-") == true && controller.state.value.branch == null && controller.state.value.history?.threadId == controller.state.value.selectedId }
        val branchId = controller.state.value.selectedId!!
        compose.waitUntil(15000) { controller.state.value.timelines[turn.id]?.page?.events?.isNotEmpty() == true }
        assertNull(controller.state.value.historyError)
        assertTrue(controller.state.value.timelines.values.all { it.error == null })
        assertEquals(turn.id, controller.state.value.history!!.turns.last().id)
        assertFalse(controller.state.value.isSubagent); assertEquals("", controller.state.value.draft)
        capture("message-branch-result.png")
        compose.onNodeWithTag("draft-input").performTextInput("Continue only in this branch")
        compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("send-message").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("send-message").performClick()
        compose.waitUntil(20000) { controller.state.value.history?.turns?.flatMap { it.messages }?.any { it.text.contains("Continue only in this branch") } == true }
        compose.onNodeWithTag("subagent-back").performClick()
        compose.waitUntil(15000) { controller.state.value.selectedId == "chat-03" }
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep the source draft")
        assertFalse(controller.state.value.history!!.turns.flatMap { it.messages }.any { it.text.contains("Continue only in this branch") })
        assertNotEquals(branchId, controller.state.value.selectedId)
    }
}
