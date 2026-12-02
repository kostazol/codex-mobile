package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

class CompleteHistoryTransportTest {
    private val fullText = ("Полная строка 🙂 [источник](https://example.invalid)\n").repeat(6000) + "\nFINAL_END"

    @Test fun allHistoryReadRoutesDeliverTheCompleteMessageOverRealSockets() = runBlocking<Unit> {
        val server = ServerSocket(0, 8, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val groupId = "a".repeat(64)
        val message = Message("answer", "assistant", fullText)
        val fixture = executor.submit {
            val prefix = "/v1/threads/chat"
            val outline = TimelinePage(1, "chat", "turn", listOf(TimelineEvent(message.id, "message", message = message)),
                revision = "full", observedAt = 1, grouped = true)
            val turn = Turn("turn", "completed", messages = listOf(message), outline = outline)
            val history = HistoryPage(1, "chat", listOf(turn), revision = "full", observedAt = 1)
            val activity = ActivityPage(1, "chat", "turn", "running", emptyList(), revision = "activity", observedAt = 1,
                participantsTruncated = true)
            val fullHistory = WireJson.encodeToString(history)
            val fullOutline = WireJson.encodeToString(outline)
            assertTrue(fullHistory.toByteArray().size > 128 * 1024)
            assertTrue(fullOutline.toByteArray().size > 128 * 1024)
            val responses = listOf(
                "$prefix/turns?view=desktop" to fullHistory,
                "$prefix/turns?view=desktop&cursor=past" to fullHistory,
                "$prefix/turns/turn/events?view=desktop" to fullOutline,
                "$prefix/turns/turn/events?view=desktop&cursor=past" to fullOutline,
                "$prefix/turns/turn/groups/$groupId" to WireJson.encodeToString(outline.copy(groupId = groupId)),
                "$prefix/activity?view=compact" to WireJson.encodeToString(activity),
                "$prefix/turns?view=desktop&cursor=plain" to WireJson.encodeToString(history.copy(turns = listOf(turn.copy(outline = null)))),
                "$prefix/activity?view=compact" to WireJson.encodeToString(activity.copy(items = listOf(
                    ActivityItem("command", "tool", "Terminal", "Raw tool preview", "running"))))
            )
            for ((path, payload) in responses) {
                server.accept().use { socket ->
                    socket.soTimeout = 5000
                    val input = socket.getInputStream(); val headers = ByteArrayOutputStream()
                    while (!headers.toString("US-ASCII").endsWith("\r\n\r\n")) {
                        val byte = input.read(); require(byte >= 0 && headers.size() < 8192); headers.write(byte)
                    }
                    val request = headers.toString("US-ASCII")
                    assertEquals("GET $path HTTP/1.1", request.lineSequence().first())
                    assertFalse(request.contains("X-Mobile-Api:", ignoreCase = true))
                    val bytes = payload.toByteArray()
                    socket.getOutputStream().apply {
                        write("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: ${bytes.size}\r\n\r\n".toByteArray())
                        write(bytes); flush()
                    }
                }
            }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            val history = listOf(api.history("token", "chat"), api.history("token", "chat", cursor = "past"))
            history.forEach { reply -> assertEquals(fullText, reply.body!!.turns.single().messages.single().text) }
            val timelines = listOf(api.timeline("token", "chat", "turn"),
                api.timeline("token", "chat", "turn", cursor = "past"), api.historyGroup("token", "chat", "turn", groupId))
            timelines.forEach { reply ->
                val decoded = reply.body!!.events.single().message!!
                assertEquals(fullText, decoded.text); assertFalse(decoded.truncated)
                assertEquals(fullText, WireJson.decodeFromString<Message>(WireJson.encodeToString(decoded)).text)
            }
            val activity = api.activity("token", "chat").body!!
            assertEquals("running", activity.phase); assertTrue(activity.items.isEmpty()); assertTrue(activity.participantsTruncated)
            assertEquals("The PC returned a turn without its history outline.",
                runCatching { api.history("token", "chat", cursor = "plain") }.exceptionOrNull()?.message)
            assertEquals("The PC returned an invalid compact activity page.",
                runCatching { api.activity("token", "chat") }.exceptionOrNull()?.message)
            fixture.get(10, TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun oversizedStructuredReplyKeepsItsWholeSourceEnvelope() {
        val id = """["request_user_input_async","question",0]"""
        val envelope = "<send_user_message_question_reply>" + WireJson.encodeToString(mapOf("questionItemId" to id, "question" to "Which?", "answer" to "A".repeat(17000) + "ANSWER_END")) + "</send_user_message_question_reply>"
        val source = Message("reply", "user", envelope)
        assertEquals(source, questionHistoryMessage(source))
    }
}
