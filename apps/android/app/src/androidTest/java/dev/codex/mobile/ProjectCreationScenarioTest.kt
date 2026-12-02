package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import java.io.File

/** Both production entry points, first message and old drafts over actual BFF HTTP. */
class ProjectCreationScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun waitTag(tag: String) = compose.waitUntil(20000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()); device.waitForIdle()
        android.os.SystemClock.sleep(600)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
    private fun openProjectCatalog() {
        compose.onNodeWithContentDescription("Back to chats").performClick()
        compose.onNodeWithTag("drawer-projects").assertIsEnabled().performClick()
        compose.waitUntil(20000) { compose.onAllNodesWithTag("project-back").fetchSemanticsNodes().isNotEmpty() || compose.onAllNodesWithTag("project-none").fetchSemanticsNodes().isNotEmpty() }
        if (compose.onAllNodesWithTag("project-back").fetchSemanticsNodes().isNotEmpty()) compose.onNodeWithTag("project-back").assertIsEnabled().performClick()
        waitTag("project-none")
    }
    @Test fun projectlessFolderAndCurrentChatMenuCreateDistinctEmptyChatsWithoutProjectMembership() {
        waitTag("draft-input")
        val controller = compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        val original = saved().selectedId!!
        compose.onNodeWithTag("draft-input").performTextReplacement("Keep the project draft separate")
        openProjectCatalog()
        compose.onNodeWithTag("project-none").assertIsEnabled().performClick()
        waitTag("project-new-chat")
        compose.onNodeWithTag("project-new-chat").assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(20000) { controller.state.value.selectedId?.startsWith("chat-created-") == true && controller.state.value.chatCreation == null }
        val first = controller.state.value.selectedId!!
        compose.waitUntil(20000) { controller.state.value.history?.threadId == first && controller.state.value.composer?.canSend == true }
        assertNull(controller.state.value.selectedChat?.projectId); assertNull(controller.state.value.selectedChat?.project)
        assertEquals(PROJECTLESS_FILTER, controller.state.value.selectedProjectId)
        assertTrue(controller.state.value.history!!.turns.isEmpty())
        assertEquals("", controller.state.value.draft)
        assertEquals("Keep the project draft separate", saved().drafts[original])
        compose.onNodeWithTag("draft-input").performTextInput("An independent phone task")
        compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("send-message").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("send-message").assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(20000) { controller.state.value.history?.turns?.flatMap { it.messages }?.any { it.text.contains("An independent phone task") } == true && saved().pendingCommands.isEmpty() }
        assertNull(controller.state.value.selectedChat?.projectId); assertNull(controller.state.value.selectedChat?.project)
        compose.onNodeWithTag("draft-input").performTextReplacement("Keep the independent draft")
        compose.onNodeWithTag("header-overflow").performClick()
        waitTag("menu-new-chat")
        compose.onNodeWithTag("menu-new-chat").assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(20000) { controller.state.value.selectedId != first && controller.state.value.chatCreation == null }
        val second = controller.state.value.selectedId!!
        assertTrue(second.startsWith("chat-created-")); assertNotEquals(first, second)
        compose.waitUntil(20000) { controller.state.value.history?.threadId == second }
        assertNull(controller.state.value.selectedChat?.projectId); assertNull(controller.state.value.selectedChat?.project)
        assertEquals(PROJECTLESS_FILTER, controller.state.value.selectedProjectId)
        assertTrue(controller.state.value.history!!.turns.isEmpty()); assertEquals("", controller.state.value.draft)
        assertNull(saved().pendingCreation)
        assertEquals("Keep the independent draft", saved().drafts[first])
        assertEquals("Keep the project draft separate", saved().drafts[original])
        compose.onNodeWithContentDescription("Back to chats").performClick()
        compose.onNodeWithTag("drawer-projects").performClick()
        waitTag("project-new-chat")
        compose.waitUntil(20000) {
            val page = controller.state.value.projectChats
            page != null && (page.priority + page.recent).map { it.id }.containsAll(listOf(first, second)) && controller.state.value.projectChatsCurrent
        }
        assertEquals(PROJECTLESS_FILTER, controller.state.value.selectedProjectId)
        val page = controller.state.value.projectChats!!
        assertTrue((page.priority + page.recent).filter { it.id == first || it.id == second }.all { it.projectId == null && it.project == null })
    }
    @Test fun folderAndCurrentChatMenuCreateDistinctEmptyChatsInTheSameProject() {
        waitTag("draft-input")
        val controller = compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        val original = saved().selectedId!!
        compose.onNodeWithTag("draft-input").performTextReplacement("Keep the previous task draft")
        openProjectCatalog()
        waitTag("project-project-beta")
        compose.onNodeWithTag("project-project-beta").performClick()
        waitTag("project-new-chat")
        compose.onNodeWithTag("project-new-chat").assertIsDisplayed().assertIsEnabled()
        capture("project-create-folder.png")
        compose.onNodeWithTag("project-new-chat").performClick()
        compose.waitUntil(20000) { controller.state.value.selectedId?.startsWith("chat-created-") == true && controller.state.value.chatCreation == null }
        waitTag("draft-input")
        val first = controller.state.value.selectedId!!
        assertEquals("project-beta", controller.state.value.selectedChat?.projectId)
        assertEquals("", controller.state.value.draft)
        assertEquals("Keep the previous task draft", saved().drafts[original])
        compose.waitUntil(20000) { controller.state.value.history?.threadId == first && controller.state.value.composer?.canSend == true }
        assertTrue(controller.state.value.history!!.turns.isEmpty())
        capture("project-create-empty.png")
        try {
            compose.onNodeWithTag("draft-input").performTextInput("New project task from the phone")
            compose.onNodeWithTag("draft-input").assertTextEquals("New project task from the phone")
            // Composer settings may still be settling after creation. A tap on
            // a disabled button is ignored, not evidence that Send was invoked.
            compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("send-message").assertIsEnabled() }.isSuccess }
            compose.onNodeWithTag("send-message").assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(20000) { controller.state.value.history?.turns?.flatMap { it.messages }?.any { it.text.contains("New project task from the phone") } == true && saved().pendingCommands.isEmpty() }
        } catch (failure: Throwable) {
            // Capture before ActivityScenario closes; never serialize session tokens.
            val current = controller.state.value
            File(compose.activity.getExternalFilesDir(null), "project-create-send-diagnostic.txt").writeText(buildString {
                appendLine("Selected: ${current.selectedId}; expected: $first")
                appendLine("Draft: ${current.draft}")
                appendLine("Can send: ${current.composer?.canSend}; settings busy: ${current.settingsBusy}; sending: ${current.sending}; pending send: ${current.pendingSend}")
                appendLine("Composer error: ${current.composerError}; history error: ${current.historyError}")
                appendLine("Pending command chats: ${saved().pendingCommands.keys}")
                appendLine("History turn IDs: ${current.history?.turns?.map { it.id }}")
            })
            runCatching { capture("project-create-send-failure.png") }
            throw failure
        }
        compose.onNodeWithTag("header-overflow").performClick()
        waitTag("menu-new-chat")
        compose.onNodeWithTag("menu-new-chat").assertIsEnabled().assertTextContains("New chat")
        capture("project-create-menu.png")
        compose.onNodeWithTag("menu-new-chat").performClick()
        compose.waitUntil(20000) { controller.state.value.selectedId != first && controller.state.value.chatCreation == null }
        val second = controller.state.value.selectedId!!
        assertTrue(second.startsWith("chat-created-")); assertNotEquals(first, second)
        assertEquals("project-beta", controller.state.value.selectedChat?.projectId)
        compose.waitUntil(20000) { controller.state.value.history?.threadId == second }
        assertTrue(controller.state.value.history!!.turns.isEmpty()); assertEquals("", controller.state.value.draft)
        assertNull(saved().pendingCreation); assertEquals("Keep the previous task draft", saved().drafts[original])
        capture("project-create-menu-result.png")
    }
}
