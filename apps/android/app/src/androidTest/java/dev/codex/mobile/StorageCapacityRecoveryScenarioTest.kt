package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

class StorageCapacityRecoveryScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private fun controller() = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun waitTag(tag: String) = compose.waitUntil(15000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun journey(mode: String) {
        waitTag("draft-input")
        compose.waitUntil(15000) { controller().state.value.composer?.fileUpload?.protocol == "chunks-v1" }
        val key = saved().session!!.refreshToken
        val draft = "Preserve capacity $mode draft"
        compose.onNodeWithTag("draft-input").performTextReplacement(draft)
        val bytes = ByteArray(1024 * 1024) { 73.toByte() }
        compose.runOnIdle { controller().attach(AttachmentSource("capacity-$mode.bin", "application/octet-stream", bytes.size.toLong()) { bytes.inputStream() }) }
        compose.waitUntil(15000) { controller().state.value.attachments.singleOrNull()?.let { !it.uploading && it.error != null } == true }
        val failed = controller().state.value.attachments.single()
        assertEquals(512L * 1024, failed.uploadedBytes)
        assertNull(failed.expiresAt)
        assertTrue(saved().attachments["chat-01"].isNullOrEmpty())
        assertTrue(saved().pendingCommands.isEmpty())
        assertFalse(controller().state.value.sending)
        compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals(draft)
        val retry = compose.onNodeWithTag("retry-attachment-${failed.id}")
        retry.assertIsDisplayed().assertIsEnabled()
        retry.performClick()
        compose.waitUntil(15000) { saved().attachments["chat-01"].orEmpty().singleOrNull()?.name == "capacity-$mode.bin" && controller().state.value.attachments.none { it.uploading || it.error != null } }
        val uploaded = saved().attachments["chat-01"]!!.single()
        assertEquals(bytes.size.toLong(), uploaded.size)
        assertTrue(saved().pendingCommands.isEmpty())
        compose.onNodeWithTag("draft-input").assertTextEquals(draft)
        assertTrue("Capacity recovery preserves the permanent pairing", key == saved().session!!.refreshToken)
        compose.activityRule.scenario.recreate()
        waitTag("draft-input")
        assertEquals(uploaded, saved().attachments["chat-01"]!!.single())
        compose.onNodeWithTag("draft-input").assertTextEquals(draft)
        compose.onNodeWithTag("remove-attachment-${uploaded.id}").assertIsEnabled().performClick()
        compose.waitUntil(5000) { saved().attachments["chat-01"].isNullOrEmpty() }
        compose.onNodeWithTag("draft-input").performTextReplacement("Remember this private draft")
        compose.waitUntil(5000) { saved().drafts["chat-01"] == "Remember this private draft" }
    }
    @Test fun lowSpaceAfterFirstChunkRequiresExplicitRetryAndKeepsTheOriginal() = journey("low")
    @Test fun probeOutageAfterFirstChunkRequiresExplicitRetryAndKeepsTheOriginal() = journey("outage")
}
