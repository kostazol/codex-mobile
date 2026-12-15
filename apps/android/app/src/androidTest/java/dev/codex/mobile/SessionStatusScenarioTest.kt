package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import java.io.File

/** Header menu and status sheet against actual authenticated BFF HTTP. */
class SessionStatusScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()); device.waitForIdle()
        android.os.SystemClock.sleep(600)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
    private fun chat(id: String) {
        compose.onNodeWithContentDescription("Back to chats").performClick()
        compose.openOverviewHistory()
        compose.onNodeWithTag("chat-$id").performClick()
        compose.waitUntil(15000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
    }
    @Test fun quotaOnlySummaryShowsTimeUntilResetAndContextStaysInDetails() {
        compose.waitUntil(20000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        chat("chat-01")
        val before = saved()
        compose.onNodeWithTag("header-overflow").performClick()
        try {
        compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("status-limits-summary", useUnmergedTree = true).assertTextContains("63", substring = true) }.isSuccess }
        } catch (error: Throwable) {
            capture("session-status-failure.png")
            val controller = compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
            val state = controller.state.value
            File(compose.activity.getExternalFilesDir(null), "session-status-diagnostic.txt").writeText("selected=${state.selectedId}; busy=${state.sessionStatusBusy}; error=${state.sessionStatusError}; page=${state.sessionStatus}\n" + compose.onRoot(useUnmergedTree = true).printToString().take(65536))
            throw error
        }
        compose.onNodeWithTag("status-limits-summary", useUnmergedTree = true).assertTextContains("63", substring = true).assertTextContains("84", substring = true)
        compose.onNodeWithTag("status-context-summary", useUnmergedTree = true).assertDoesNotExist()
        compose.onNodeWithTag("status-limits-summary", useUnmergedTree = true).assertTextEquals("63% left\n84% left")
        compose.onNodeWithTag("menu-new-chat").assertTextContains("New chat")
        compose.onNodeWithText("New chat in this project").assertDoesNotExist()
        compose.onNodeWithTag("menu-goal").assertDoesNotExist()
        val icons = listOf("status-quota-icon", "menu-new-chat-icon", "menu-rename-chat-icon", "menu-subagents-icon", "menu-refresh-icon").map { tag ->
            compose.onNodeWithTag(tag, useUnmergedTree = true).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        }
        icons.forEach { bounds ->
            assertEquals(icons.first().left, bounds.left, 1f)
            assertEquals(icons.first().width, bounds.width, 1f)
            assertEquals(icons.first().height, bounds.height, 1f)
        }
        val labels = listOf("Status and limits", "New chat", "Subagents", "Refresh current view").map {
            compose.onNodeWithText(it, useUnmergedTree = true).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        }
        labels.forEach { assertEquals(labels.first().left, it.left, 1f) }
        compose.onNodeWithTag("status-quota-icon", useUnmergedTree = true).assert(SemanticsMatcher.expectValue(
            androidx.compose.ui.semantics.SemanticsProperties.ProgressBarRangeInfo,
            androidx.compose.ui.semantics.ProgressBarRangeInfo(63f, 0f..100f)))
        capture("session-status-menu.png")
        compose.onNodeWithTag("session-status-open").performClick()
        compose.waitUntil(10000) { compose.onAllNodesWithTag("session-status-sheet").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("status-context-percent").assertTextContains("25", substring = true)
        compose.onNodeWithTag("status-context-saved").assertDoesNotExist()
        val tokens = compose.onNodeWithTag("status-context-tokens").fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsProperties.Text].joinToString("") { it.text }.filter { it.isDigit() }
        assertEquals("50000200000", tokens)
        compose.onNodeWithTag("status-bucket-codex").assertIsDisplayed()
        compose.onNodeWithTag("session-status-details").performScrollToNode(hasTestTag("status-reset-countdown"))
        compose.onAllNodesWithTag("status-reset-countdown").assertCountEquals(2)
        compose.onAllNodesWithTag("status-reset-countdown")[0].performScrollTo().assertTextContains("0 d 1 h ", substring = true).assertTextContains(" min until reset", substring = true)
        compose.onAllNodesWithTag("status-reset-countdown")[1].performScrollTo().assertTextContains("3 d 0 h ", substring = true).assertTextContains(" min until reset", substring = true)
        capture("session-status-details.png")
        compose.onNodeWithTag("session-status-refresh").performClick()
        compose.waitUntil(15000) { compose.onAllNodesWithTag("session-status-loading").fetchSemanticsNodes().isEmpty() }
        compose.onNodeWithTag("session-status-close").performClick()
        assertEquals(before.drafts, saved().drafts); assertTrue(saved().pendingCommands.isEmpty())
        chat("chat-02")
        compose.onNodeWithTag("header-overflow").performClick()
        compose.onNodeWithTag("session-status-open").performClick()
        compose.waitUntil(15000) { compose.onAllNodesWithTag("session-status-loading").fetchSemanticsNodes().isEmpty() }
        compose.onNodeWithTag("status-context-percent").assertDoesNotExist()
        compose.onNodeWithTag("status-context-tokens").assertIsDisplayed()
        capture("session-status-unknown-context.png")
        compose.onNodeWithTag("session-status-close").performClick()
        chat("chat-01")
        assertEquals(before.drafts, saved().drafts); assertTrue(saved().pendingCommands.isEmpty())
    }
}
