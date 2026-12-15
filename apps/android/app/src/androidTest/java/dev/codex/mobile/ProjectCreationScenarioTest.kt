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

/** Local drafting and first send over authenticated C# fixture HTTP. */
class ProjectCreationScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun waitTag(tag: String) = compose.waitUntil(20000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }

    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle()
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }

    private fun controller(): MobileController =
        compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }

    private fun openProjectFolder(project: String) {
        waitTag("drawer-projects")
        compose.onNodeWithTag("drawer-projects").assertIsEnabled().performClick()
        waitTag(project)
        compose.onNodeWithTag(project).assertIsEnabled().performClick()
        waitTag("feed-new-chat")
    }

    private fun receiveCreatedThread(controller: MobileController, original: String?, text: String): String {
        compose.waitUntil(20000) {
            val state = controller.state.value
            state.selectedId != original && state.selectedId?.startsWith("chat-created-") == true &&
                controller.newChatDrafts.value.active == null && state.history?.threadId == state.selectedId &&
                state.history?.turns?.flatMap { it.messages }?.any { it.text.contains(text) } == true
        }
        compose.onNodeWithTag("new-chat-draft").assertDoesNotExist()
        return requireNotNull(controller.state.value.selectedId)
    }

    private fun send(text: String) {
        compose.onNodeWithTag("draft-input").assertIsEnabled().performTextReplacement(text)
        compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("send-message").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
    }

    private fun catalog(): Set<String> = runBlocking {
        val privateState = saved()
        val api = HttpApi(privateState.serverUrl)
        val session = requireNotNull(privateState.session)
        val chats = requireNotNull(api.chats(session.accessToken).body)
        (chats.recent + chats.priority).map { it.id }.toSet()
    }

    @Test fun projectlessFolderAndCurrentChatMenuCreateDistinctEmptyChatsWithoutProjectMembership() {
        waitTag("feed-new-chat")
        val controller = controller()
        val original = controller.state.value.selectedId
        val before = catalog()
        openProjectFolder("project-none")
        compose.onNodeWithTag("feed-new-chat").assertIsEnabled().performClick()
        waitTag("new-chat-draft")
        compose.onNodeWithTag("new-chat-project").assertTextContains("No project")
        assertEquals(before, catalog())
        compose.onNodeWithTag("new-chat-back").performClick()
        compose.onNodeWithTag("new-chat-draft").assertDoesNotExist()
        assertTrue(controller.newChatDrafts.value.drafts.isEmpty())
        assertEquals(before, catalog())

        compose.onNodeWithTag("feed-new-chat").performClick()
        waitTag("new-chat-draft")
        val firstMessage = "An independent phone task"
        send(firstMessage)
        val first = receiveCreatedThread(controller, original, firstMessage)
        assertNull(controller.state.value.selectedChat?.projectId)
        assertEquals(setOf(first), catalog() - before)

        compose.onNodeWithTag("draft-input").performTextReplacement("Keep the independent draft")
        compose.onNodeWithTag("header-overflow").performClick()
        waitTag("menu-new-chat")
        compose.onNodeWithTag("menu-new-chat").assertIsEnabled().performClick()
        waitTag("new-chat-draft")
        compose.onNodeWithTag("new-chat-project").assertTextContains("No project")
        assertEquals(first, controller.state.value.selectedId)
        assertEquals(setOf(first), catalog() - before)
        val secondMessage = "A second independent phone task"
        send(secondMessage)
        val second = receiveCreatedThread(controller, first, secondMessage)
        assertNull(controller.state.value.selectedChat?.projectId)
        assertEquals(setOf(first, second), catalog() - before)
        assertEquals("Keep the independent draft", saved().drafts[first])
        assertTrue(saved().newChatDrafts.isEmpty())
    }

    @Test fun folderAndCurrentChatMenuCreateDistinctEmptyChatsInTheSameProject() {
        waitTag("feed-new-chat")
        val controller = controller()
        val original = controller.state.value.selectedId
        val before = catalog()
        openProjectFolder("project-project-beta")
        capture("project-create-folder.png")
        compose.onNodeWithTag("feed-new-chat").assertIsEnabled().performClick()
        waitTag("new-chat-draft")
        capture("project-create-empty.png")
        val firstMessage = "New project task from the phone"
        compose.onNodeWithTag("draft-input").performTextReplacement(firstMessage)
        val localId = requireNotNull(controller.newChatDrafts.value.activeId)
        assertEquals(original, controller.state.value.selectedId)
        assertEquals(before, catalog())
        compose.onNodeWithTag("new-chat-back").performClick()
        waitTag("resume-new-chat-$localId")
        assertEquals(before, catalog())
        compose.onNodeWithTag("resume-new-chat-$localId").assertIsEnabled().performClick()
        compose.onNodeWithTag("draft-input").assertTextContains(firstMessage)
        val first = try {
            send(firstMessage)
            receiveCreatedThread(controller, original, firstMessage)
        } catch (failure: Throwable) {
            File(compose.activity.getExternalFilesDir(null), "project-create-send-diagnostic.txt").writeText(buildString {
                val draft = controller.newChatDrafts.value.active
                appendLine("Draft exists: ${draft != null}")
                appendLine("Has thread: ${draft?.thread != null}")
                appendLine("Has creation operation: ${draft?.creation != null}")
                appendLine("Has message operation: ${draft?.message != null}")
            })
            runCatching { capture("project-create-send-failure.png") }
            throw failure
        }
        assertEquals("project-beta", controller.state.value.selectedChat?.projectId)

        compose.onNodeWithTag("header-overflow").performClick()
        waitTag("menu-new-chat")
        capture("project-create-menu.png")
        compose.onNodeWithTag("menu-new-chat").assertIsEnabled().performClick()
        waitTag("new-chat-draft")
        assertEquals("project-beta", controller.newChatDrafts.value.active?.destination?.projectFilter)
        assertEquals(setOf(first), catalog() - before)
        val secondMessage = "A second task in the same project"
        send(secondMessage)
        val second = receiveCreatedThread(controller, first, secondMessage)
        capture("project-create-menu-result.png")
        assertEquals("project-beta", controller.state.value.selectedChat?.projectId)
        assertEquals(setOf(first, second), catalog() - before)
        assertTrue(saved().newChatDrafts.isEmpty())
    }
}
