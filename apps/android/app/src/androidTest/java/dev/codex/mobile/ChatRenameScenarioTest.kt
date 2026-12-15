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

class ChatRenameScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private fun waitTag(tag: String) = compose.waitUntil(20000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun controller() = compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle()
        android.os.SystemClock.sleep(600)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }

    @Test fun headerMenuRenamesTheSameChatAndRetainsItsDraftAfterRecreation() {
        waitTag("draft-input")
        var current = controller()
        val original = current.state.value.selectedChat!!
        val draft = "Keep this unfinished message"
        compose.onNodeWithTag("draft-input").performTextReplacement(draft)
        compose.onNodeWithTag("header-overflow").performClick()
        waitTag("menu-rename-chat")
        compose.onNodeWithTag("menu-rename-chat").assertIsEnabled().performClick()
        waitTag("chat-rename-input")
        compose.onNodeWithTag("chat-rename-input").performTextReplacement("Discard this name")
        compose.onNodeWithTag("chat-rename-cancel").performClick()
        assertEquals(original.title, current.state.value.selectedChat?.title)
        compose.onNodeWithTag("header-overflow").performClick()
        compose.onNodeWithTag("menu-rename-chat").performClick()
        waitTag("chat-rename-input")
        compose.onNodeWithTag("chat-rename-input").performTextReplacement("")
        compose.onNodeWithTag("chat-rename-save").assertIsNotEnabled()
        val name = "Новая задача с телефона"
        compose.onNodeWithTag("chat-rename-input").performTextReplacement(name)
        capture("chat-rename-dialog.png")
        compose.onNodeWithTag("chat-rename-save").assertIsEnabled().performClick()
        compose.waitUntil(20000) { current.state.value.chatRename == null && current.state.value.selectedChat?.title == name }
        compose.waitUntil(20000) { compose.onAllNodesWithTag("chat-rename-dialog").fetchSemanticsNodes().isEmpty() }
        assertEquals(original.id, current.state.value.selectedId)
        assertEquals(draft, current.state.value.draft)
        val saved = runBlocking { EncryptedStore(compose.activity).load() }
        val page = runBlocking { HttpApi(saved.serverUrl).chats(saved.session!!.accessToken).body!! }
        assertEquals(name, (page.priority + page.recent).find { it.id == original.id }?.title)
        assertTrue(saved.pendingRenames.isEmpty())
        capture("chat-renamed.png")
        compose.activityRule.scenario.recreate()
        waitTag("draft-input")
        current = controller()
        compose.waitUntil(20000) { current.state.value.selectedChat?.title == name }
        assertEquals(original.id, current.state.value.selectedId)
        assertEquals(draft, current.state.value.draft)
    }
}
