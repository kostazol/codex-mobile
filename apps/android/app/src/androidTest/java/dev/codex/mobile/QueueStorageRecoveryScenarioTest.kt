package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import java.util.UUID

/** Two runner phases separated by repair of an actual test-owned PC file fault. */
class QueueStorageRecoveryScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private val original = "Storage recovery original"
    private val neighbour = "Storage recovery neighbour"
    private val draft = "Independent storage recovery draft"
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun queue() = runBlocking { val s = saved(); HttpApi(s.serverUrl).queue(s.session!!.accessToken, "chat-01").body!! }
    private fun history() = runBlocking { val s = saved(); HttpApi(s.serverUrl).history(s.session!!.accessToken, "chat-01").body!! }
    private fun waitTag(tag: String) = compose.waitUntil(15000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun clickReady(tag: String) {
        compose.waitUntil(15000) { runCatching { compose.onNodeWithTag(tag).assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag(tag).performClick()
    }
    private fun actions(id: String) {
        compose.onNodeWithTag("queue-list").performScrollToNode(hasTestTag("queue-more-$id"))
        clickReady("queue-more-$id")
    }
    @Test fun refusedClaimRetainsOriginalAndDraftAcrossRecreation() {
        waitTag("draft-input")
        assertTrue("Use the production shared queue", queue().source == "codex")
        assertTrue("Each storage journey starts with a clean native queue", queue().items.isEmpty())
        // Real authenticated upload and queue requests, including model/plugin/file context.
        val s = saved()
        val bytes = "Synthetic storage attachment.\n".toByteArray()
        val file = runBlocking { HttpApi(s.serverUrl).uploadSource(s.session!!.accessToken, AttachmentSource("storage-original.txt", "text/plain", bytes.size.toLong()) { bytes.inputStream() }, UUID.randomUUID().toString()) {} }
        runBlocking {
            val api = HttpApi(s.serverUrl)
            api.send(s.session!!.accessToken, "chat-01", MessageRequest(UUID.randomUUID().toString(), original, "example-fast", "high", pluginIds = listOf("example-tools@synthetic"), attachmentIds = listOf(file.id), delivery = "queue"))
            api.send(s.session!!.accessToken, "chat-01", MessageRequest(UUID.randomUUID().toString(), neighbour, delivery = "queue"))
        }
        compose.activityRule.scenario.recreate()
        waitTag("queue-list")
        val before = queue().items
        assertEquals(listOf(original, neighbour), before.map { it.message.text })
        assertEquals(file.id, before.first().attachments.single().id)
        compose.onNodeWithTag("draft-input").performTextReplacement(draft)
        compose.waitUntil(5000) { saved().drafts["chat-01"] == draft }
        val key = saved().session!!.refreshToken
        actions(before.first().id)
        clickReady("queue-send-now-${before.first().id}")
        waitTag("queue-mutation-error")
        // The known refusal must clear the saved intent, not quarantine the row.
        compose.waitUntil(15000) { saved().pendingQueueMutations["chat-01"] == null && runCatching { compose.onNodeWithTag("queue-more-${before.first().id}").assertIsEnabled() }.isSuccess }
        assertEquals(before, queue().items)
        assertTrue(queue().legacyItems.isEmpty())
        assertEquals(0, history().turns.flatMap { it.messages }.count { it.role == "user" && it.text == original })
        assertEquals(draft, saved().drafts["chat-01"])
        assertTrue("A disk refusal cannot change the permanent key", key == saved().session!!.refreshToken)
        compose.activityRule.scenario.recreate()
        waitTag("queue-list")
        assertEquals(before, queue().items)
        assertNull(saved().pendingQueueMutations["chat-01"])
        compose.onNodeWithTag("draft-input").assertTextEquals(draft)
        assertTrue("Recreation preserves pairing", key == saved().session!!.refreshToken)
        // Existing editable neighbour must retain Edit even after the refusal.
        actions(before[1].id)
        compose.onNodeWithTag("queue-edit-${before[1].id}").assertIsDisplayed().assertIsEnabled()
        clickReady("queue-view-${before[1].id}")
        clickReady("queue-preview-close")
    }
    @Test fun explicitFreshIntentAfterRepairDeliversOnceAndKeepsNeighbour() {
        waitTag("queue-list")
        val before = queue().items
        assertEquals(listOf(original, neighbour), before.map { it.message.text })
        assertNull(saved().pendingQueueMutations["chat-01"])
        compose.onNodeWithTag("draft-input").assertTextEquals(draft)
        actions(before.first().id)
        clickReady("queue-send-now-${before.first().id}")
        compose.waitUntil(15000) { saved().pendingQueueMutations["chat-01"] == null && queue().items.size == 1 }
        assertEquals(before[1], queue().items.single())
        // Queue acknowledgement and the bounded tail cache update are separate.
        // Wait for fresh history, as the existing QueueScenarioTest does, while
        // retaining the same 15-second bound and exact one-message assertion.
        compose.waitUntil(15000) { history().turns.flatMap { it.messages }.count { it.role == "user" && it.text == original } == 1 }
        val delivered = history().turns.flatMap { it.messages }.filter { it.role == "user" && it.text == original }
        assertEquals(1, delivered.size)
        assertEquals("storage-original.txt", delivered.single().attachments.single().name)
        assertTrue(queue().legacyItems.isEmpty())
        compose.activityRule.scenario.recreate()
        waitTag("queue-list")
        assertEquals(before[1], queue().items.single())
        assertEquals(1, history().turns.flatMap { it.messages }.count { it.role == "user" && it.text == original })
        compose.onNodeWithTag("draft-input").assertTextEquals(draft)
        assertNull(saved().pendingQueueMutations["chat-01"])
        actions(before[1].id)
        clickReady("queue-remove-${before[1].id}")
        compose.waitUntil(15000) { queue().items.isEmpty() }
        compose.onNodeWithTag("draft-input").performTextReplacement("Remember this private draft")
        compose.waitUntil(5000) { saved().drafts["chat-01"] == "Remember this private draft" }
    }
}
