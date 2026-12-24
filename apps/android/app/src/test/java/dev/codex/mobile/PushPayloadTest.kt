package dev.codex.mobile

import kotlinx.serialization.json.*
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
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

    @Test fun authenticatesSilentDismissAndRejectsMismatchedTarget() {
        val target = text("eventId")
        val payload = decode().copy(kind = "dismiss", eventId = pushDismissEventId(target), targetEventId = target,
            accountEpoch = "account")
        fun encrypted(value: PushPayload): String {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(Base64.getUrlDecoder().decode(text("key")), "AES"),
                GCMParameterSpec(128, ByteArray(12) { 55 }))
            cipher.updateAAD("codex-mobile-push-v1:${text("bindingId")}:${value.eventId}".encodeToByteArray())
            return Base64.getUrlEncoder().withoutPadding().encodeToString(cipher.iv + cipher.doFinal(WireJson.encodeToString(value).encodeToByteArray()))
        }
        fun read(value: PushPayload) = decodePush(text("key"), text("bindingId"), value.eventId,
            encrypted(value), text("serverId"), now)
        assertEquals(payload, read(payload))
        assertThrows(Exception::class.java) { read(payload.copy(targetEventId = "other")) }
        assertThrows(Exception::class.java) { read(payload.copy(kind = "input")) }
        assertThrows(Exception::class.java) { read(payload.copy(targetEventId = null)) }
    }

    @Test fun viewedCompletionAndExplicitDismissRetireOnlyMatchingIdentities() {
        val original = decode().copy(kind = "completed", threadId = "chat", eventId = completionPushEventId("chat", "first"))
        val first = requireNotNull(original.noticeIdentity("account"))
        val next = requireNotNull(original.copy(eventId = completionPushEventId("chat", "next"), turnId = "next").noticeIdentity("account"))
        val evidence = PushLifecycleState().forAccount("account").messageAccepted("chat", listOf("first"))
        assertTrue(evidence.isRetired(first))
        assertFalse(evidence.isRetired(next))
        assertFalse(evidence.isRetired(first.copy(threadId = "other-chat")))
        assertFalse(evidence.isRetired(first.copy(accountEpoch = "other-account")))
        val restored = WireJson.decodeFromString<PushLifecycleState>(WireJson.encodeToString(evidence.dismiss(next.threadId, next.eventId)))
        assertTrue(restored.isRetired(next))
        assertFalse(restored.isRetired(next.copy(threadId = "different-chat", turnId = null)))
        assertFalse(restored.forAccount("other-account").isRetired(first.copy(accountEpoch = "other-account")))
        assertFalse(restored.isRetired(first.copy(kind = "test")))
    }

    @Test fun aQuestionStaysPendingUntilAnAnswerOrANewerCompleteObservation() {
        val payload = decode().copy(threadId = "chat", kind = "input", questionId = "q1", turnId = "turn", occurredAt = now)
        val first = requireNotNull(payload.noticeIdentity("account"))
        val second = first.copy(questionId = "q2", eventId = "event2")
        val question = Question("q1", "turn", "Choose", listOf("Yes"))
        val pending = QuestionPage(1, "chat", listOf(question, question.copy(id = "q2")), revision = "pending", observedAt = now + 1, canAnswer = true)
        val empty = pending.copy(questions = emptyList(), revision = "empty", observedAt = now + 2)
        val initial = PushLifecycleState().forAccount("account")
        val observed = initial.questionsObserved(pending)
        assertFalse(observed.isRetired(first))
        assertFalse(observed.questionsObserved(empty.copy(truncated = true)).isRetired(first))
        assertFalse(observed.questionsObserved(empty.copy(unavailableReason = "unavailable")).isRetired(first))
        assertFalse(observed.questionsObserved(empty.copy(pendingNativeTurnId = "turn")).isRetired(first))
        assertFalse(observed.questionsObserved(empty.copy(observedAt = now - 1)).isRetired(first))
        assertFalse(initial.questionsObserved(empty.copy(observedAt = now - 1)).isRetired(first))
        // The direct answer proves this question/turn only. Test it separately
        // from the complete current-question snapshot, whose absence evidence
        // can also retire requests from older, different turns.
        val answered = initial.questionAnswered("chat", "q1", "turn")
        assertTrue(answered.isRetired(first))
        assertFalse(answered.isRetired(second))
        assertFalse(answered.isRetired(first.copy(turnId = "another-turn")))
        assertTrue(observed.isRetired(first.copy(turnId = "another-turn")))
        val resolved = observed.questionsObserved(empty)
        assertTrue(resolved.isRetired(first))
        assertTrue(resolved.isRetired(second))
        assertFalse(resolved.isRetired(first.copy(occurredAt = now + 3)))
        assertFalse(resolved.isRetired(first.copy(threadId = "other-chat")))
        assertFalse(resolved.questionsObserved(pending).questions.single().pending.isNotEmpty())
    }
}
