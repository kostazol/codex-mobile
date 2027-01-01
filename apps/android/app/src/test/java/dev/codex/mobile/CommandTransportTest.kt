package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.jsonObject
import org.junit.Assert.*
import org.junit.Test

class CommandTransportTest {
    @Test fun oldHistoryDefaultsToReadOnlyMessages() {
        val message = """{"id":"user","role":"user","text":"Original"}"""
        assertFalse(WireJson.decodeFromString<Message>(message).editableStart)
        assertTrue(WireJson.decodeFromString<Message>(message.dropLast(1) + ""","editableStart":true}""").editableStart)
        assertEquals(MessageEditIssue.Uncertain, messageEditWriteIssue(ApiFailure(503, "Unknown", code = "operation_storage_unavailable")))
        assertEquals(MessageEditIssue.Refused, messageEditWriteIssue(ApiFailure(409, "Stale", code = "edit_message_stale")))
        assertEquals(MessageEditIssue.Resend, messageEditWriteIssue(ApiFailure(409, "Resend", code = "edit_message_resend_required")))
    }

    @Test fun queueOnlyIsOptionalAndPreservesExistingComposerCapabilities() {
        val older = WireJson.decodeFromString<ComposerOptions>("""{"canSend":true,"canStop":true}""")
        assertFalse(older.queueOnly)
        val restricted = WireJson.decodeFromString<ComposerOptions>("""{"canSend":true,"canStop":true,"queueOnly":true}""")
        assertEquals(older.copy(queueOnly = true), restricted)
    }

    @Test fun queueRowMutabilityDefaultsToTrueForOlderServers() {
        val row = """{"id":"row","message":{"operationId":"op","text":"Keep"},"attachments":[],"state":"queued","createdAt":1}"""
        assertTrue(WireJson.decodeFromString<QueueItem>(row).canMutate)
        assertFalse(WireJson.decodeFromString<QueueItem>(row.dropLast(1) + ""","canMutate":false}""").canMutate)
    }

    @Test fun olderActivityPagesDefaultToNoContinuation() {
        val page = """{"schemaVersion":1,"threadId":"chat","turnId":"turn","phase":"idle","items":[],"revision":"r","observedAt":1}"""
        assertFalse(WireJson.decodeFromString<ActivityPage>(page).canContinue)
        assertTrue(WireJson.decodeFromString<ActivityPage>(page.dropLast(1) + ""","canContinue":true}""").canContinue)
    }

    @Test fun usageLimitContinuationRequiresAnAdvertisedCapabilityAndPreservesAnUnknownReset() {
        assertFalse(WireJson.decodeFromString<Capabilities>("{}").usageLimitContinuation)
        assertTrue(WireJson.decodeFromString<Capabilities>("""{"usageLimitContinuation":true}""").usageLimitContinuation)
        val waiting = """{"continuation":{"threadId":"chat","turnId":"turn","status":"waiting","resetAt":null}}"""
        assertEquals(UsageLimitContinuation("chat", "turn", "waiting"),
            WireJson.decodeFromString<UsageLimitContinuationResponse>(waiting).continuation)
        assertNull(WireJson.decodeFromString<UsageLimitContinuationResponse>("""{"continuation":null}""").continuation)
    }

    @Test fun automaticUsageLimitSettingsUseBooleansAndManualStopKeepsItsExistingPayload() {
        assertFalse(WireJson.decodeFromString<Capabilities>("{}").usageLimitAutoSettings)
        assertTrue(WireJson.decodeFromString<Capabilities>("""{"usageLimitAutoSettings":true}""").usageLimitAutoSettings)
        assertEquals("""{"enabled":false}""", WireJson.encodeToString(UsageLimitAutoSettings(false)))
        val interrupted = WireJson.parseToJsonElement("""{"turnId":"turn","continueInterrupted":true}""")
        val exhausted = WireJson.parseToJsonElement("""{"turnId":"turn","continueInterrupted":true,"continueAfterUsageLimit":true}""")
        assertEquals(interrupted, continuationRequest("turn", afterUsageLimit = false))
        assertEquals(exhausted, continuationRequest("turn", afterUsageLimit = true))
    }

    @Test fun legacyMessagesInheritPermissionsAndOnlyAnExplicitChoiceAddsTheWireField() {
        val inherited = MessageRequest("legacy-operation", "Keep native settings")
        val json = WireJson.parseToJsonElement(WireJson.encodeToString(MessageRequest.serializer(), inherited)).jsonObject
        assertFalse(json.containsKey("permission"))
        assertNull(WireJson.decodeFromString<MessageRequest>(json.toString()).permission)
        assertNull(WireJson.decodeFromString<ComposerOptions>("{}").permissions)
        val chosen = inherited.copy(permission = "read-only")
        assertEquals(chosen, WireJson.decodeFromString<MessageRequest>(WireJson.encodeToString(MessageRequest.serializer(), chosen)))
        val oldSelection = WireJson.decodeFromString<ComposerSelection>("""{"model":"model-a","effort":"low"}""")
        assertNull(oldSelection.permission)
    }
    @Test fun normalSpeedClearsTheTierAndAnOldBackendDoesNotFabricateNormal() {
        val body = ComposerSpeedChange("speed-clear", "model", null, null, ComposerSpeedExpected("model", null, "priority"))
        val json = WireJson.parseToJsonElement(WireJson.encodeToString(ComposerSpeedChange.serializer(), body)).jsonObject
        assertEquals(setOf("operationId", "model", "effort", "tier", "expected"), json.keys)
        assertEquals(JsonNull, json["tier"]); assertEquals(JsonNull, json["effort"])
        assertNull(WireJson.decodeFromString<ComposerOptions>("{}").speed)
        assertFalse(WireJson.decodeFromString<ComposerOptions>("""{"speed":{"known":false,"selectedTier":null}}""").speed!!.known)
    }
    @Test fun desktopSpeedUsesAnExplicitUnknownPreconditionAndKeepsKnownRequestsCompatible() {
        val old = WireJson.decodeFromString<ComposerSpeed>("""{"known":false}""")
        assertFalse(old.desktopWritable)
        assertNull(old.lastKnownTier)
        val incoming = WireJson.decodeFromString<ComposerOptions>(
            """{"speed":{"known":false,"lastKnownTier":"priority","desktopWritable":true}}""")
        assertEquals(ComposerSpeed(lastKnownTier = "priority", desktopWritable = true), incoming.speed)
        fun encode(expected: ComposerSpeedExpected) = WireJson.parseToJsonElement(
            WireJson.encodeToString(ComposerSpeedExpected.serializer(), expected)).jsonObject
        val known = ComposerSpeedExpected("model", "low", null)
        assertEquals(setOf("model", "effort", "tier"), encode(known).keys)
        val unknown = encode(known.copy(known = false))
        assertEquals("false", unknown.getValue("known").toString())
        assertEquals(JsonNull, unknown.getValue("tier"))
        assertFalse(unknown.containsKey("lastKnownTier"))
    }
    @Test fun sequentialOwnerWorkCanExceedTheObservationTimeoutWithoutReplayingTheCommand() = runBlocking {
        val requests = AtomicInteger()
        val received = AtomicReference<String>()
        val executor = Executors.newSingleThreadExecutor { work -> Thread(work, "command-transport-fixture").apply { isDaemon = true } }
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1"))
        val failure = AtomicReference<Throwable>()
        executor.submit {
            try {
                while (!server.isClosed) server.accept().use { socket ->
                    socket.soTimeout = 5000
                    requests.incrementAndGet()
                    val input = socket.getInputStream()
                    val headers = ByteArrayOutputStream()
                    var text = ""
                    while (!text.endsWith("\r\n\r\n")) {
                        val next = input.read(); require(next >= 0 && headers.size() < 8192)
                        headers.write(next); text = headers.toString("US-ASCII")
                    }
                    assertTrue(text.startsWith("POST /v1/threads/chat-01/messages HTTP/1.1\r\n"))
                    val length = Regex("(?im)^Content-Length: (\\d+)\\r?$").find(text)!!.groupValues[1].toInt()
                    require(length in 1..8192)
                    val body = ByteArray(length)
                    var count = 0
                    while (count < length) { val next = input.read(body, count, length - count); require(next > 0); count += next }
                    received.set(String(body, Charsets.UTF_8))
                    // Successful sequential owner work exceeds observation timeout.
                    Thread.sleep(13_000)
                    val bytes = """{"operationId":"transport-probe","status":"accepted","action":"send"}""".toByteArray()
                    val response = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: ${bytes.size}\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII)
                    socket.getOutputStream().apply { write(response); write(bytes); flush() }
                }
            } catch (_: InterruptedException) {
                Thread.currentThread().interrupt()
            } catch (error: IOException) { if (!server.isClosed) failure.set(error) }
            catch (error: Throwable) { failure.set(error) }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            val input = MessageRequest("transport-probe", "Synthetic delayed owner", "reference-model", "low")
            val result = api.send("synthetic-device-token", "chat-01", input)
            assertEquals("accepted", result.status)
            assertEquals("transport-probe", result.operationId)
            assertEquals("A slow acknowledgement must never cause a transport retry", 1, requests.get())
            assertEquals(input, WireJson.decodeFromString<MessageRequest>(received.get()))
            assertNull(failure.get())
        } finally {
            server.close()
            executor.shutdownNow()
        }
    }
}
