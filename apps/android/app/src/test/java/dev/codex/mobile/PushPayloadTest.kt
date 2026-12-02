package dev.codex.mobile

import kotlinx.serialization.json.*
import org.junit.Assert.*
import org.junit.Test

class PushPayloadTest {
    private val fixture = Json.parseToJsonElement(javaClass.getResource("/push-encrypted.json")!!.readText()).jsonObject
    private fun text(name: String) = fixture.getValue(name).jsonPrimitive.content
    private val now get() = fixture.getValue("now").jsonPrimitive.long
    private fun decode(eventId: String = text("eventId"), server: String = text("serverId"), at: Long = now) =
        decodePush(text("key"), text("bindingId"), eventId, text("sealed"), server, at)
    @Test fun decryptsServerProducedCiphertext() {
        val result = decode()
        assertEquals("input", result.kind)
        assertEquals("fixture-chat", result.threadId)
        assertNull("Old encrypted outbox events remain compatible", result.threadTitle)
        assertNull(result.occurredAt)
    }
    @Test fun acceptsFreshDeliveryWhenPhoneClockIsSlightlyBehindServer() {
        assertEquals("input", decode(at = now - 2000).kind)
        assertThrows(Exception::class.java) { decode(at = now - 120001) }
    }
    @Test fun rejectsWrongEventServerAndExpiredNotification() {
        assertThrows(Exception::class.java) { decode(eventId = "wrong") }
        assertThrows(Exception::class.java) { decode(server = "wrong") }
        assertThrows(Exception::class.java) { decode(at = now + 3_600_001) }
    }
    @Test fun titleUsesTheEventSnapshotThenOnlyTheMatchingCachedChat() {
        val payload = decode()
        val chat = Chat(id = "fixture-chat", title = "Cached project", updatedAt = 1, phase = "idle", queued = false)
        val saved = SavedState(selectedChatSummary = chat)
        assertEquals("Urgent project", pushChatTitle(payload.copy(threadTitle = "Urgent project"), saved))
        assertEquals("Cached project", pushChatTitle(payload, saved))
        assertNull(pushChatTitle(payload.copy(threadId = "another-chat"), saved))
        assertEquals("Cached project", pushChatTitle(payload.copy(threadTitle = "  \n "), saved))
    }
}
