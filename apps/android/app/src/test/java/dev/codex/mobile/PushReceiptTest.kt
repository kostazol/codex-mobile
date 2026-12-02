package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class PushReceiptTest {
    private val received = PushReceiptWork("intent", "a".repeat(64), "8fc159de-0e78-4cc3-b4ce-ad0ea84f2842",
        pushSealedDigest("YWJj"), 10_000, PushReceiptStage.Received)

    @Test fun receiptsHashTheWireStringAndKeepTheTwoStagesIndependent() {
        val posted = received.copy(stage = PushReceiptStage.Posted)
        assertEquals("35d95694d3f160215db293c7899daa5907837838fb4b8119ed713e32446c1266", received.sealedDigest)
        assertNotEquals(received.sealedDigest, pushSealedDigest("abc"))
        assertEquals(mapOf("bindingId" to received.bindingId, "eventId" to received.eventId,
            "sealedDigest" to received.sealedDigest, "stage" to "received"), received.wireBody())
        assertEquals(received.wireBody() + ("stage" to "posted"), posted.wireBody())
        assertEquals(2, setOf(received.workName(), posted.workName()).size)
        assertNotEquals(posted.workName(), posted.copy(intentId = "rotated").workName())
        assertNotEquals(posted.workName(), posted.copy(sealedDigest = "0".repeat(64)).workName())
        assertTrue(received.valid())
        assertTrue(received.copy(eventId = "f".repeat(64)).valid())
        assertFalse(received.copy(eventId = "other-event-key").valid())
        assertFalse(received.copy(sealedDigest = "F".repeat(64)).valid())
    }

    @Test fun handoffsRetainOnlyUnexpiredWorkForTheCurrentIntentAndBinding() {
        val posted = received.copy(stage = PushReceiptStage.Posted)
        val record = PushRecord(enabled = true, bindingId = received.bindingId, intentId = received.intentId)
            .withReceiptHandoffs(listOf(received, posted), now = 1)
        val restored = WireJson.decodeFromString<PushRecord>(WireJson.encodeToString(record))
        assertEquals(listOf(received, posted), restored.withReceiptHandoffs(listOf(received), now = 1).receiptHandoffs)
        assertTrue(restored.copy(intentId = "rotated").withReceiptHandoffs(emptyList(), now = 1).receiptHandoffs.isEmpty())
        assertTrue(restored.copy(bindingId = "b".repeat(64)).withReceiptHandoffs(emptyList(), now = 1).receiptHandoffs.isEmpty())
        assertTrue(restored.copy(enabled = false).withReceiptHandoffs(emptyList(), now = 1).receiptHandoffs.isEmpty())
        assertTrue(restored.withReceiptHandoffs(emptyList(), now = received.expiresAt).receiptHandoffs.isEmpty())
        assertTrue(WireJson.decodeFromString<PushRecord>("{}").receiptHandoffs.isEmpty())
    }

    @Test fun receiptWorkUsesItsSavedProfileAndLegacyWorkRequiresAnUnambiguousBinding() {
        val selected = PushUiBinding("https://selected.example.invalid", "server", "device", true)
        val background = selected.copy(serverUrl = "https://background.example.invalid")
        val record = PushRecord(enabled = true, serverUrl = background.serverUrl, serverId = background.serverId,
            deviceId = background.deviceId, bindingId = received.bindingId, intentId = received.intentId)
        val records = PushRecords().withRecord(background.profileId, record)
        val profiles = listOf(selected, background)

        assertEquals(record, received.matchingRecord(background.profileId, profiles, records, now = 1))
        assertEquals(record, received.matchingRecord(null, profiles, records, now = 1))
        assertNull(received.matchingRecord(selected.profileId, profiles, records, now = 1))
        assertNull(received.matchingRecord(background.profileId, listOf(selected), records, now = 1))

        val ambiguous = records.withRecord(selected.profileId, record.copy(serverUrl = selected.serverUrl, intentId = "other"))
        assertNull(received.matchingRecord(null, profiles, ambiguous, now = 1))
        assertEquals(record, received.matchingRecord(background.profileId, profiles, ambiguous, now = 1))
    }

    @Test fun oldServerAndInvalidAuthorityAreTerminalWhileTransientErrorsHaveABudget() {
        fun retry(status: Int, attempts: Int = 0, now: Long = 1, retryable: Boolean = false) =
            retryPushReceipt(ApiFailure(status, "Synthetic", retryable), attempts, received.expiresAt, now)
        assertFalse(retry(404, retryable = true))
        assertFalse(retry(403))
        assertFalse(retry(401))
        assertTrue(retry(429))
        assertTrue(retry(503, attempts = 4))
        assertFalse(retry(503, attempts = 5))
        assertFalse(retry(503, now = received.expiresAt))
        assertTrue(retry(0, retryable = true))
        assertFalse(retry(0))
    }
}
