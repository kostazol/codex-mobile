package dev.codex.mobile

import java.io.IOException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class MessageReceiptStateTest {
    private val thread = "shared-chat"
    private val operation = "UrN:UuId:12345678-1234-4567-89AB-123456789ABC"
    private val submittedFile = Attachment("submitted", "submitted.txt", "text/plain", 10, Long.MAX_VALUE)
    private val newerFile = submittedFile.copy(id = "newer", name = "newer.txt")
    private val message = MessageRequest(operation, "Submitted draft", "model-a", "low", mode = "plan",
        pluginIds = listOf("plugin-a"), attachmentIds = listOf(submittedFile.id), delivery = "queue", permission = "default")
    private val pending = PendingCommand(operation, "send", message, uncertain = true)

    private fun saved(api: WriteBoundaryApi, command: PendingCommand? = pending, draft: String = message.text) =
        SavedState(serverUrl = "https://old.example.invalid", session = api.session, selectedId = thread,
            drafts = mapOf(thread to draft), attachments = mapOf(thread to listOf(submittedFile, newerFile)),
            pendingCommands = if (command == null) emptyMap() else mapOf(thread to command))

    @Test fun latestHistorySettlesTheExactStoredRequestOnlyAfterSave() = runTest {
        val saving = CompletableDeferred<Unit>()
        val allowSave = CompletableDeferred<Unit>()
        val requests = mutableListOf<Triple<String, String, MessageRequest>>()
        var historyReads = 0
        val api = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                historyReads++
                return super.history(token, id, cursor, revision)
            }
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult {
                requests += Triple(token, id, body)
                return CommandResult(operation, "accepted", "queue")
            }
        }
        val initial = saved(api)
        var onDisk = initial
        val disk = object : PrivateStore {
            override suspend fun load() = onDisk
            override suspend fun save(value: SavedState) {
                if (value.pendingCommands.isEmpty()) { saving.complete(Unit); allowSave.await() }
                onDisk = value
            }
        }
        val c = MobileController({ api }, disk, backgroundScope) { 1000 + testScheduler.currentTime }
        try {
            runCurrent()
            assertTrue(requests.isEmpty())
            c.foreground(); runCurrent()
            assertTrue(saving.isCompleted)
            assertEquals(listOf(Triple(api.session.accessToken, thread, message)), requests)
            assertEquals(pending, onDisk.pendingCommands[thread])
            assertTrue(c.state.value.commandUncertain)
            assertEquals(message.text, c.state.value.draft)

            allowSave.complete(Unit); runCurrent()
            assertNull(onDisk.pendingCommands[thread])
            assertFalse(c.state.value.pendingSend)
            assertFalse(c.state.value.commandUncertain)
            assertEquals("", c.state.value.draft)
            assertEquals(listOf(newerFile), onDisk.attachments[thread])
            assertEquals(1, historyReads)
            assertTrue(api.sends.isEmpty())
        } finally { allowSave.complete(Unit); c.background(); runCurrent() }
    }

    @Test fun inconclusiveReceiptsKeepTheOriginalCommandAndItsManualReview() = runTest {
        val accepted = CommandResult(operation, "accepted", "send")
        val cases = listOf(null, accepted.copy(operationId = operation.lowercase()), accepted.copy(action = "stop"),
            accepted.copy(status = "uncertain"), ApiFailure(404, "Unsupported"), ApiFailure(501, "Unsupported"),
            ApiFailure(503, "Unavailable"))
        for (reply in cases) {
            var reads = 0
            val api = object : WriteBoundaryApi(writeSession("old")) {
                override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? {
                    reads++
                    if (reply is ApiFailure) throw reply
                    return reply as CommandResult?
                }
            }
            val disk = WriteBoundaryStore(saved(api))
            val c = MobileController({ api }, disk, backgroundScope) { 1000 + testScheduler.currentTime }
            try {
                runCurrent(); c.foreground(); runCurrent()
                assertEquals(1, reads)
                assertEquals(pending, disk.value.pendingCommands[thread])
                assertTrue(c.state.value.commandUncertain)
                assertEquals(message.text, c.state.value.draft)
                c.confirmDeliveryReviewed()
                advanceTimeBy(121); runCurrent()
                assertNull(disk.value.pendingCommands[thread])
                assertTrue(api.sends.isEmpty())
            } finally { c.background(); runCurrent() }
        }
    }

    @Test fun lostSendAcknowledgementChecksTheReceiptWithoutAnotherHistoryRefreshOrSend() = runTest {
        var historyReads = 0
        val receipts = mutableListOf<MessageRequest>()
        val api = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                historyReads++
                return super.history(token, id, cursor, revision)
            }
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sends += body
                throw ApiFailure(0, "Connection lost")
            }
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult {
                receipts += body
                return CommandResult(body.operationId, "accepted", "steer")
            }
        }
        val disk = WriteBoundaryStore(saved(api, command = null))
        val c = MobileController({ api }, disk, backgroundScope) { 1000 + testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.sendNow(); runCurrent()
            assertEquals(1, api.sends.size)
            assertEquals(api.sends, receipts)
            assertNull(disk.value.pendingCommands[thread])
            assertFalse(c.state.value.pendingSend)
            assertEquals(1, historyReads)
        } finally { c.background(); runCurrent() }
    }

    @Test fun serverClosingOnFirstSendChecksTheExactAttachmentRequestAndRequiresReviewWhenMissing() = runTest {
        val receipts = mutableListOf<MessageRequest>()
        val api = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sends += body
                throw ApiFailure(503, "The PC backend is stopping. Try again after it starts.", true, "server_closing")
            }
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? {
                assertEquals(thread, id)
                receipts += body
                return null
            }
        }
        val initial = saved(api, command = null)
        val disk = WriteBoundaryStore(initial)
        val c = MobileController({ api }, disk, backgroundScope) { 1000 + testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent()
            c.send(); runCurrent()
            val sent = api.sends.single()
            assertEquals(listOf(submittedFile.id, newerFile.id), sent.attachmentIds)
            val reserved = requireNotNull(c.state.value.pendingCommand)
            assertTrue(reserved.uncertain)
            assertEquals(sent, reserved.message)
            assertEquals(reserved, disk.value.pendingCommands[thread])
            assertEquals(listOf(sent), receipts)
            assertTrue(c.state.value.commandUncertain)
            assertEquals(R.string.failure_uncertain_queue, failureResource(requireNotNull(c.state.value.composerError)))
            c.retryCommand(thread, reserved); c.send(); c.sendNow(); c.draft("Replacement"); runCurrent()
            assertEquals(listOf(sent), api.sends)
            assertTrue(c.state.value.pendingSend)
            assertEquals(message.text, c.state.value.draft)
            c.confirmDeliveryReviewed(thread, reserved)
            advanceTimeBy(121); runCurrent()
            assertFalse(c.state.value.pendingSend)
            assertNull(disk.value.pendingCommands[thread])
            assertEquals(initial.drafts, disk.value.drafts)
            assertEquals(initial.attachments, disk.value.attachments)
            assertEquals(listOf(sent), api.sends)
        } finally { c.background(); runCurrent() }
    }

    @Test fun serverClosingOnRetryChecksForAcceptanceEvenAfterARecentMissingReceipt() = runTest {
        val receipts = mutableListOf<MessageRequest>()
        val api = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sends += body
                throw ApiFailure(503, "Stopping", true, "server_closing")
            }
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? {
                assertEquals(thread, id)
                receipts += body
                return if (sends.isEmpty()) null else CommandResult(body.operationId, "accepted", "queue")
            }
        }
        val disk = WriteBoundaryStore(saved(api, pending.copy(uncertain = false)))
        val c = MobileController({ api }, disk, backgroundScope) { 1000 + testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent()
            assertEquals(listOf(message), receipts)
            c.retryCommand(thread, c.state.value.pendingCommand); runCurrent()
            assertEquals(listOf(message), api.sends)
            assertEquals(listOf(message, message), receipts)
            assertNull(disk.value.pendingCommands[thread])
            assertFalse(c.state.value.pendingSend)
            assertFalse(c.state.value.commandUncertain)
            assertEquals("", c.state.value.draft)
            assertEquals(listOf(newerFile), disk.value.attachments[thread])
        } finally { c.background(); runCurrent() }
    }

    @Test fun explicitReviewOfRestoredRetryableSendRequiresTheCurrentReservationAndKeepsTheDraft() = runTest {
        val api = WriteBoundaryApi(writeSession("old"))
        val initial = saved(api, pending.copy(uncertain = false))
        val disk = WriteBoundaryStore(initial)
        val c = MobileController({ api }, disk, backgroundScope) { 1000 + testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent()
            val restored = requireNotNull(c.state.value.pendingCommand)
            assertFalse(restored.uncertain)
            assertEquals(R.string.failure_uncertain_queue, failureResource(requireNotNull(c.state.value.composerError)))
            c.confirmDeliveryReviewed("other-chat", restored)
            c.confirmDeliveryReviewed(thread, restored.copy())
            assertSame(restored, c.state.value.pendingCommand)
            c.confirmDeliveryReviewed(thread, restored)
            advanceTimeBy(121); runCurrent()
            assertNull(c.state.value.pendingCommand)
            assertFalse(c.state.value.pendingSend)
            assertNull(disk.value.pendingCommands[thread])
            assertEquals(initial.drafts, disk.value.drafts)
            assertEquals(initial.attachments, disk.value.attachments)
            assertTrue(api.sends.isEmpty())
            c.draft("Editable again")
            assertEquals("Editable again", c.state.value.draft)
        } finally { c.background(); runCurrent() }
    }

    @Test fun receiptReadsTimeOutAndWaitForTheSameOperationInterval() = runTest {
        val starts = mutableListOf<Long>()
        var active = 0
        val api = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? {
                starts += testScheduler.currentTime
                assertEquals(0, active++)
                try {
                    if (starts.size == 1) awaitCancellation()
                    return null
                } finally { active-- }
            }
        }
        val disk = WriteBoundaryStore(saved(api))
        val c = MobileController({ api }, disk, backgroundScope) { 1000 + testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent()
            advanceTimeBy(14_999); runCurrent()
            assertEquals(listOf(0L), starts)
            advanceTimeBy(5_001); runCurrent()
            assertEquals(2, starts.size)
            assertTrue(starts.last() >= 15_000)
            assertEquals(0, active)
            assertEquals(pending, disk.value.pendingCommands[thread])
            assertTrue(c.state.value.commandUncertain)
        } finally { c.background(); runCurrent() }
    }

    @Test fun failedReceiptSaveKeepsTheFenceThenPreservesNewerDraftAndFiles() = runTest {
        var refuseSettlement = true
        val api = object : WriteBoundaryApi(writeSession("old")) {
            override suspend fun messageReceipt(token: String, id: String, body: MessageRequest) =
                CommandResult(body.operationId, "accepted", "send")
        }
        var onDisk = saved(api, draft = "Newer draft")
        val disk = object : PrivateStore {
            override suspend fun load() = onDisk
            override suspend fun save(value: SavedState) {
                if (value.pendingCommands.isEmpty() && refuseSettlement) throw IOException("Synthetic save failure")
                onDisk = value
            }
        }
        val c = MobileController({ api }, disk, backgroundScope) { 1000 + testScheduler.currentTime }
        try {
            runCurrent(); c.foreground(); runCurrent()
            assertEquals(pending, onDisk.pendingCommands[thread])
            assertTrue(c.state.value.commandUncertain)
            assertEquals(listOf(submittedFile, newerFile), onDisk.attachments[thread])
            refuseSettlement = false
            advanceTimeBy(15_000); runCurrent()
            assertNull(onDisk.pendingCommands[thread])
            assertFalse(c.state.value.pendingSend)
            assertEquals("Newer draft", c.state.value.draft)
            assertEquals("Newer draft", onDisk.drafts[thread])
            assertEquals(listOf(newerFile), onDisk.attachments[thread])
            assertTrue(api.sends.isEmpty())
        } finally { c.background(); runCurrent() }
    }

    @Test fun aLateReceiptCannotSettleAReplacementAfterManualReviewOrPairing() = runTest {
        for (repair in listOf(false, true)) {
            val started = CompletableDeferred<Unit>()
            val release = CompletableDeferred<Unit>()
            open class Peer(name: String) : WriteBoundaryApi(writeSession(name)) {
                override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                    sends += body
                    return CommandResult(body.operationId, "uncertain", "send")
                }
            }
            val old = object : Peer("old") {
                override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult {
                    started.complete(Unit)
                    withContext(NonCancellable) { release.await() }
                    return CommandResult(body.operationId, "accepted", "queue")
                }
            }
            val fresh = Peer("new")
            val disk = WriteBoundaryStore(saved(old))
            val c = MobileController({ if (it.contains("new")) fresh else old }, disk, backgroundScope) {
                1000 + testScheduler.currentTime
            }
            try {
                runCurrent(); c.foreground(); runCurrent()
                assertTrue(started.isCompleted)
                if (repair) {
                    c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent()
                    c.select(thread); runCurrent()
                    assertEquals(fresh.session, c.state.value.session)
                } else c.confirmDeliveryReviewed()
                c.draft("Replacement draft")
                c.sendNow(); runCurrent()
                val writer = if (repair) fresh else old
                val replacement = requireNotNull(disk.value.pendingCommands[thread])
                assertEquals(writer.sends.single(), replacement.message)
                assertNotEquals(operation, replacement.operationId)

                release.complete(Unit); runCurrent()
                assertEquals(replacement, disk.value.pendingCommands[thread])
                assertEquals("Replacement draft", c.state.value.draft)
                assertTrue(c.state.value.commandUncertain)
            } finally { release.complete(Unit); c.background(); runCurrent() }
        }
    }
}
