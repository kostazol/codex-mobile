package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class DispatchRepositoryTest {
    private fun repository() = PrivateStateRepository(WriteBoundaryStore(SavedState()), { 1000 })
    @Test fun commandSettlementConsumesOnlyItsBoundDraftAndAttachments() {
        val repository = repository()
        val request = MessageRequest("original", "Submitted text", "model-a", "low", pluginIds = listOf("plugin"), attachmentIds = listOf("submitted"), delivery = "queue")
        val pending = PendingCommand(request.operationId, "send", request)
        val submitted = Attachment("submitted", "first.txt", "text/plain", 12, Long.MAX_VALUE)
        val retained = submitted.copy(id = "retained", name = "later.txt")
        repository.value = SavedState(drafts = mapOf("chat" to "New independent text", "other" to "Other draft"), attachments = mapOf("chat" to listOf(submitted, retained)))
        repository.reserveCommand("chat", pending); repository.acceptCommand("chat", pending)
        assertEquals("New independent text", repository.value.drafts["chat"]); assertEquals("Other draft", repository.value.drafts["other"])
        assertEquals(listOf(retained), repository.value.attachments["chat"])
        val newer = pending.copy(operationId = "newer", message = request.copy(operationId = "newer"))
        repository.reserveCommand("chat", newer); repository.removeCommand("chat", "original")
        assertEquals(newer, repository.pendingCommand("chat"))
        try { repository.markCommandUncertain("chat", pending); fail("Old settlement replaced a new command") } catch (_: CancellationException) {}
        assertEquals(newer, repository.pendingCommand("chat"))
    }
    @Test fun queueSettlementRejectsAnotherPayloadAndPreservesUnrelatedPrivateFields() = runTest {
        val repository = repository()
        repository.value = SavedState(drafts = mapOf("chat" to "Independent draft"), composerSelections = mapOf("chat" to ComposerSelection("model-a", "low", pluginIds = listOf("plugin"))))
        val pending = PendingQueueMutation(QueueMutation("operation", "revision", "edit", "row", "Edited text"))
        assertTrue(repository.reserveQueueMutation("chat", pending))
        repository.removeQueueMutation("chat", "other-operation"); assertEquals(pending, repository.pendingQueueMutation("chat"))
        try { repository.markQueueMutationUncertain("chat", pending.copy(request = pending.request.copy(text = "Another payload"))); fail("Mismatched settlement replaced queue intent") } catch (_: CancellationException) {}
        repository.markQueueMutationUncertain("chat", pending); assertTrue(repository.pendingQueueMutation("chat")!!.uncertain)
        repository.removeQueueMutation("chat", pending.request.operationId)
        assertNull(repository.pendingQueueMutation("chat")); assertEquals("Independent draft", repository.value.drafts["chat"])
        assertEquals(listOf("plugin"), repository.value.composerSelections["chat"]?.pluginIds)
    }
}
