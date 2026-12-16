package dev.codex.mobile

import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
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

    private fun assertDraftLayoutWithKeyboard(pcName: String, projectName: String) {
        val decorView = compose.activity.window.decorView
        compose.waitUntil(10000) {
            compose.runOnUiThread {
                ViewCompat.getRootWindowInsets(decorView)?.isVisible(WindowInsetsCompat.Type.ime()) == true
            }
        }
        compose.onNodeWithTag("draft-input").assertIsFocused()
        compose.onNodeWithTag("new-chat-back").assertIsDisplayed().assertIsEnabled()

        val title = compose.onNodeWithText(compose.activity.getString(R.string.new_chat), useUnmergedTree = true)
            .assertIsDisplayed()
        assertTextContrast(title, "New chat title")
        for ((tag, label) in listOf("new-chat-pc" to pcName, "new-chat-project" to projectName)) {
            val text = compose.onNode(hasText(label) and hasAnyAncestor(hasTestTag(tag)), useUnmergedTree = true)
            assertTextContrast(text.assertIsDisplayed(), tag)
        }

        val screen = compose.onNodeWithTag("new-chat-draft").fetchSemanticsNode().boundsInRoot
        val heading = title.fetchSemanticsNode().boundsInRoot
        val pc = compose.onNodeWithTag("new-chat-pc").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val project = compose.onNodeWithTag("new-chat-project").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val composer = compose.onNodeWithTag("composer-shell").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val centerTolerance = with(compose.density) { 2.dp.toPx() }
        val composerGap = with(compose.density) { 32.dp.toPx() }
        assertEquals("The New chat title must be centered", screen.center.x, heading.center.x, centerTolerance)
        assertTrue("The PC and project must stay in order above the composer",
            heading.bottom <= pc.top && pc.bottom <= project.top && project.bottom <= composer.top)
        assertTrue("The project row must stay next to the composer even when the keyboard is showing",
            composer.top - project.bottom <= composerGap)
    }

    private fun assertTextContrast(text: SemanticsNodeInteraction, label: String) {
        val pixels = text.captureToImage().toPixelMap()
        var darkest = 1f
        var lightest = 0f
        for (y in 0 until pixels.height) for (x in 0 until pixels.width) {
            val luminance = pixels[x, y].luminance()
            darkest = minOf(darkest, luminance)
            lightest = maxOf(lightest, luminance)
        }
        assertTrue("$label must render legible text", (lightest + .05f) / (darkest + .05f) >= 4.5f)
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
        val destination = requireNotNull(controller.newChatDrafts.value.active).destination
        assertDraftLayoutWithKeyboard(controller.state.value.serverLabel(destination.origin), requireNotNull(destination.projectName))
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
