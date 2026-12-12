package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

class ScheduledTaskTransportTest {
    private val task = ScheduledTask("daily", "Build", "cron", "PAUSED", "FREQ=HOURLY;INTERVAL=2", "a".repeat(64))

    private fun exercise(replies: List<Pair<String, String>>, check: suspend (HttpApi) -> Unit): List<String> {
        val server = ServerSocket(0, 8, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit<List<String>> {
            replies.map { (route, payload) ->
                server.accept().use { socket ->
                    socket.soTimeout = 5000
                    val input = socket.getInputStream()
                    val headers = ByteArrayOutputStream()
                    while (!headers.toString("US-ASCII").endsWith("\r\n\r\n")) {
                        val byte = input.read()
                        require(byte >= 0 && headers.size() < 8192)
                        headers.write(byte)
                    }
                    val lines = headers.toString("US-ASCII").lineSequence().toList()
                    assertEquals("$route HTTP/1.1", lines.first())
                    assertTrue(lines.any { it.equals("Authorization: Bearer synthetic", ignoreCase = true) })
                    val length = lines.firstOrNull { it.startsWith("Content-Length:", true) }?.substringAfter(':')?.trim()?.toInt() ?: 0
                    val body = input.readNBytes(length).decodeToString()
                    val bytes = payload.toByteArray()
                    socket.getOutputStream().apply {
                        write("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: ${bytes.size}\r\n\r\n".toByteArray())
                        write(bytes)
                        flush()
                    }
                    body
                }
            }
        }
        try {
            runBlocking { check(HttpApi("http://127.0.0.1:${server.localPort}")) }
            return fixture.get(10, TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun readsOnlyTheSelectedHostAndTask() {
        val list = ScheduledTaskList(listOf(task), "Asia/Krasnoyarsk", true)
        val chat = Chat("run", "Build", 10, "idle", automationId = task.id)
        val detail = ScheduledTaskDetailPage(task, "Check build", listOf(ScheduledRun(chat, "COMPLETED", 10)), list.timeZone)
        val route = "GET /v1/automations/daily?cursor=more"
        exercise(listOf(
            "GET /v1/automations" to WireJson.encodeToString(list),
            route to WireJson.encodeToString(detail),
            route to WireJson.encodeToString(detail.copy(task = task.copy(id = "different")))
        )) { api ->
            assertEquals(list, api.scheduledTasks("synthetic"))
            assertEquals(detail, api.scheduledTask("synthetic", task.id, "more"))
            assertTrue(runCatching { api.scheduledTask("synthetic", task.id, "more") }.isFailure)
            assertTrue(runCatching { api.scheduledTask("synthetic", "../wrong", null) }.isFailure)
        }
    }

    @Test fun bindsEffectsAndRejectsMismatchedReceipts() {
        val request = ScheduledTaskRequest("11111111-1111-4111-8111-111111111111", "run", task.id, task.revision)
        val receipt = CreateThreadResult(request.operationId, "accepted", "create",
            Chat("new-chat", "Build", 10, "idle", automationId = task.id))
        val bodies = exercise(listOf(receipt, receipt.copy(operationId = "different"),
            receipt.copy(thread = receipt.thread!!.copy(automationId = "other"))).map {
            "POST /v1/automations" to WireJson.encodeToString(it)
        }) { api ->
            assertEquals(receipt, api.changeScheduledTask("synthetic", request))
            repeat(2) { assertTrue(runCatching { api.changeScheduledTask("synthetic", request) }.isFailure) }
        }
        assertEquals(3, bodies.size)
        bodies.forEach { assertEquals(request, WireJson.decodeFromString<ScheduledTaskRequest>(it)) }
    }
}
