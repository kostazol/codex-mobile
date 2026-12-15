package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** The runner creates/repairs a real uploads.json.tmp fault between phases. */
class AttachmentAdmissionRecoveryScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private val text = "Attachment admission original"
    private fun controller() = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun queue() = runBlocking { delay(200); val s = saved(); HttpApi(s.serverUrl).queue(s.session!!.accessToken, "chat-01").body!! }
    private fun history() = runBlocking { delay(200); val s = saved(); HttpApi(s.serverUrl).history(s.session!!.accessToken, "chat-01").body!! }
    private fun waitTag(tag: String) = compose.waitUntil(15000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun clickReady(tag: String) {
        compose.waitUntil(15000) { runCatching { compose.onNodeWithTag(tag).assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag(tag).performClick()
    }
    @Test fun prepareUploadedDraftWithoutSending() {
        waitTag("draft-input")
        compose.waitUntil(15000) { controller().state.value.composer != null }
        assertTrue(queue().items.isEmpty())
        compose.onNodeWithTag("draft-input").performTextReplacement(text)
        val bytes = "Synthetic attachment admission bytes.\n".toByteArray()
        compose.runOnIdle { controller().attach(AttachmentSource("native-admission.txt", "text/plain", bytes.size.toLong()) { bytes.inputStream() }) }
        compose.waitUntil(15000) { saved().attachments["chat-01"].orEmpty().singleOrNull()?.name == "native-admission.txt" && controller().state.value.attachments.none { it.uploading || it.error != null } }
        assertEquals(text, saved().drafts["chat-01"])
        assertTrue(saved().pendingCommands.isEmpty())
        assertEquals(0, history().turns.flatMap { it.messages }.count { it.role == "user" && it.text == text })
    }
    @Test fun failedPinBeforeDispatchKeepsTheUploadedDraftEditableAcrossRecreation() {
        waitTag("draft-input")
        val original = saved().attachments["chat-01"].orEmpty()
        assertEquals("native-admission.txt", original.single().name)
        val key = saved().session!!.refreshToken
        clickReady("send-message")
        compose.waitUntil(15000) { controller().state.value.composerError?.contains("before dispatch") == true && !controller().state.value.sending }
        assertTrue(saved().pendingCommands.isEmpty())
        assertFalse(controller().state.value.pendingSend)
        assertFalse(controller().state.value.commandUncertain)
        assertEquals(original, saved().attachments["chat-01"])
        compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals(text)
        assertEquals(0, queue().items.size)
        assertEquals(0, history().turns.flatMap { it.messages }.count { it.role == "user" && it.text == text })
        compose.activityRule.scenario.recreate()
        waitTag("draft-input")
        assertTrue(saved().pendingCommands.isEmpty())
        assertEquals(original, saved().attachments["chat-01"])
        compose.onNodeWithTag("draft-input").assertTextEquals(text)
        assertTrue("The attachment fault cannot rotate the permanent key", key == saved().session!!.refreshToken)
        assertEquals(0, queue().items.size)
    }
    @Test fun repairedStorageAcceptsANewExplicitIntentAndDeliversTheSameFileOnce() {
        waitTag("draft-input")
        val original = saved().attachments["chat-01"].orEmpty().single()
        compose.onNodeWithTag("draft-input").assertTextEquals(text)
        assertTrue(saved().pendingCommands.isEmpty())
        clickReady("send-message")
        compose.waitUntil(15000) { saved().pendingCommands.isEmpty() && saved().drafts["chat-01"].isNullOrEmpty() }
        compose.waitUntil(15000) { queue().items.size == 1 }
        val item = queue().items.single()
        assertEquals(text, item.message.text)
        assertEquals(original.id, item.attachments.single().id)
        assertTrue(saved().attachments["chat-01"].isNullOrEmpty())
        compose.onNodeWithTag("queue-list").performScrollToNode(hasTestTag("queue-more-${item.id}"))
        clickReady("queue-more-${item.id}")
        clickReady("queue-send-now-${item.id}")
        compose.waitUntil(15000) { queue().items.isEmpty() }
        compose.waitUntil(15000) { history().turns.flatMap { it.messages }.count { it.role == "user" && it.text == text } == 1 }
        assertEquals("native-admission.txt", history().turns.flatMap { it.messages }.single { it.role == "user" && it.text == text }.attachments.single().name)
        compose.activityRule.scenario.recreate()
        waitTag("draft-input")
        assertTrue(saved().pendingCommands.isEmpty())
        assertEquals(1, history().turns.flatMap { it.messages }.count { it.role == "user" && it.text == text })
        compose.onNodeWithTag("draft-input").performTextReplacement("Remember this private draft")
        compose.waitUntil(5000) { saved().drafts["chat-01"] == "Remember this private draft" }
    }
}
