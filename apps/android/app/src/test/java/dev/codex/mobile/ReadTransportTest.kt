package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import java.util.zip.CRC32
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.*
import org.junit.Test

class ReadTransportTest {
    @Test fun liveWaitSettlesAfterBodyTruncationAndBoundsDecodedBytes() = runBlocking<Unit> {
        val token = "synthetic-token"
        val payload = """{"changed":true,"historyChanged":true}"""
        val padded = payload.padEnd(64 * 1024)
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit {
            for ((index, body) in listOf(payload, padded + " ", padded).withIndex()) {
                server.accept().use { socket ->
                    val request = readRequest(socket)
                    assertTrue(request.startsWith("GET /v1/events/wait?threadId=chat&timeoutMs=25000 "))
                    assertTrue(request.contains("Authorization: Bearer $token", ignoreCase = true))
                    respond(socket, extraLength = if (index == 0) 7 else 0, payload = body, close = true)
                }
            }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            suspend fun waitOnce() = withTimeout(3000) { api.waitForChanges(token, "chat", timeoutMs = 60_000) }
            val truncated = runCatching { waitOnce() }.exceptionOrNull() as ApiFailure
            assertEquals(0, truncated.status)
            assertTrue(truncated.retryable)
            val oversized = runCatching { waitOnce() }.exceptionOrNull() as ApiFailure
            assertEquals(502, oversized.status)
            assertFalse(oversized.retryable)
            assertTrue(waitOnce().historyChanged)
            fixture.get(5, TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun cancellingLiveWaitAfterHeadersClosesTheBlockedBody() = runBlocking<Unit> {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val sent = CompletableDeferred<Unit>()
        val fixture = executor.submit<Int> {
            server.accept().use { socket ->
                assertTrue(readRequest(socket).startsWith("GET /v1/events/wait?timeoutMs=1000 "))
                respond(socket, payload = "{", extraLength = 100)
                sent.complete(Unit)
                // Windows can reset the peer if cancellation wins before the last byte is consumed.
                try { socket.getInputStream().read() } catch (_: java.net.SocketException) { -1 }
            }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            val waiting = async { api.waitForChanges("synthetic-token", timeoutMs = 0) }
            withTimeout(3000) { sent.await(); waiting.cancelAndJoin() }
            assertTrue(waiting.isCancelled)
            assertEquals(-1, fixture.get(3, TimeUnit.SECONDS).toInt())
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun liveStreamBoundsUnterminatedLinesAndMultiLineEventsInBytes() = runBlocking<Unit> {
        val frames = listOf(
            "data: " + "ж".repeat(9000),
            "event: changed\r\ndata: {\"changed\":true}\r\n" + "data: ${" ".repeat(1000)}\r\n".repeat(68) + "\r\n",
            ": ${" ".repeat(1000)}\n".repeat(68) + "\n"
        )
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit {
            frames.forEach { frame ->
                server.accept().use { socket ->
                    assertTrue(readRequest(socket).startsWith("GET /v1/events/stream "))
                    socket.getOutputStream().apply {
                        write(("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n" +
                            "Connection: close\r\n\r\n: connected\n\n" + frame).toByteArray())
                        flush()
                    }
                }
            }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            repeat(frames.size) {
                val failure = runCatching {
                    withTimeout(3000) { api.streamEvents("synthetic-token") { fail("Oversized event escaped") } }
                }.exceptionOrNull() as ApiFailure
                assertEquals(502, failure.status)
                assertFalse(failure.retryable)
            }
            fixture.get(5, TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun retryAfterZeroCannotReplayAnAcknowledgementSensitivePost() = runBlocking<Unit> {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit {
            server.accept().use { socket ->
                assertTrue(readRequest(socket).startsWith("POST /v1/threads/chat/messages "))
                socket.getOutputStream().apply {
                    write(("HTTP/1.1 503 Busy\r\nRetry-After: 0\r\nConnection: close\r\n" +
                        "Content-Length: 2\r\n\r\n{}").toByteArray())
                    flush()
                }
            }
            server.soTimeout = 500
            try { server.accept().close(); fail("A command was replayed") }
            catch (_: SocketTimeoutException) { }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            val failure = runCatching {
                api.send("synthetic-token", "chat", MessageRequest("same-operation", "Synthetic only"))
            }.exceptionOrNull() as ApiFailure
            assertEquals(503, failure.status)
            fixture.get(5, TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun liveStreamDeliversOnTheOwnerAndCancellationClosesAnOpenResponse() = runBlocking<Unit> {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit<Int> {
            server.accept().use { socket ->
                socket.soTimeout = 5000
                assertTrue(readRequest(socket).startsWith("GET /v1/events/stream?threadId=chat "))
                socket.getOutputStream().apply {
                    write(("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n" +
                        "Connection: close\r\n\r\n: connected\n\n" +
                        "event: changed\ndata: {\"changed\":true,\"catalogChanged\":false," +
                        "\"historyChanged\":true,\"activityChanged\":false}\n\n").toByteArray())
                    flush()
                }
                socket.getInputStream().read()
            }
        }
        try {
            val owner = Thread.currentThread()
            val event = CompletableDeferred<LiveWaitResult>()
            val stream = async {
                HttpApi("http://127.0.0.1:${server.localPort}").streamEvents(
                    "synthetic-token", threadId = "chat",
                    onConnected = { assertSame(owner, Thread.currentThread()) }
                ) {
                    assertSame(owner, Thread.currentThread())
                    event.complete(it)
                }
            }
            assertTrue(withTimeout(3000) { event.await() }.historyChanged)
            withTimeout(3000) { stream.cancelAndJoin() }
            assertEquals(-1, fixture.get(3, TimeUnit.SECONDS).toInt())
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun computerProbeRecognizesTheAnonymousBridgeHealthResponse() = runBlocking<Unit> {
        checkProbe(ComputerReachability.Reachable, ProbeReply("/healthz", 200, """{"ok":true,"apiVersion":1}"""))
    }

    @Test fun computerProbeVerifiesOlderProxiesWithTheExactAnonymousSessionDenial() = runBlocking<Unit> {
        val denial = """{"error":"unauthorized","message":"A valid device access token is required.","retryable":false}"""
        for (health in listOf(ProbeReply("/healthz", 404, ""), ProbeReply("/healthz", 200, "Proxy page ".repeat(120)))) {
            checkProbe(ComputerReachability.Reachable, health, ProbeReply("/v1/session", 401, denial))
        }
    }

    @Test fun computerProbeRejectsOtherServicesAndDoesNotFollowRedirectsOrFallbackAfterVersionMismatch() = runBlocking<Unit> {
        checkProbe(ComputerReachability.Unverified, ProbeReply("/healthz", 200, """{"ok":true,"apiVersion":2}"""))
        checkProbe(ComputerReachability.Unverified, ProbeReply("/healthz", 200, """{"ok":true,"protocol":1}"""),
            ProbeReply("/v1/session", 401, """{"error":"unauthorized","message":"Proxy authorization required.","retryable":false}"""))
        checkProbe(ComputerReachability.Unverified, ProbeReply("/healthz", 302, "", headers = "Location: /redirected-health\r\n"),
            ProbeReply("/v1/session", 401, """{"error":"unauthorized","message":"A valid device access token is required."}"""))
        checkProbe(ComputerReachability.Unverified, ProbeReply("/healthz", 200, """{"ok":"true","apiVersion":"1"}"""),
            ProbeReply("/v1/session", 404, ""))
    }

    @Test fun computerProbeSeparatesTransportAndGatewayOutagesFromAnUnverifiedResponse() = runBlocking<Unit> {
        checkProbe(ComputerReachability.Unreachable, ProbeReply("/healthz", 200, """{"ok":true,"apiVersion":1}""", extraLength = 1))
        checkProbe(ComputerReachability.Unreachable, ProbeReply("/healthz", 404, ""), ProbeReply("/v1/session", 503, "Proxy unavailable"))
        checkProbe(ComputerReachability.Unverified, ProbeReply("/healthz", 503, "Proxy unavailable"), ProbeReply("/v1/session", 404, ""))
    }

    @Test fun cancellingAComputerProbeClosesItsReadAndDoesNotPublishAnOutage() = runBlocking<Unit> {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val requested = CompletableDeferred<Unit>()
        val fixture = executor.submit<Int> {
            server.accept().use { socket ->
                assertTrue(readRequest(socket).startsWith("GET /healthz "))
                requested.complete(Unit)
                socket.getInputStream().read()
            }
        }
        try {
            val probe = async { HttpApi("http://127.0.0.1:${server.localPort}").computerReachability() }
            withTimeout(3000) { requested.await() }
            probe.cancelAndJoin()
            assertTrue(probe.isCancelled)
            assertEquals(-1, fixture.get(5, TimeUnit.SECONDS).toInt())
        } finally { server.close(); executor.shutdownNow() }
    }

    private data class ProbeReply(val route: String, val status: Int, val payload: String, val extraLength: Int = 0,
        val headers: String = "")

    private suspend fun checkProbe(expected: ComputerReachability, vararg responses: ProbeReply) {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit {
            for (response in responses) {
                server.accept().use { socket ->
                    val request = readRequest(socket)
                    assertTrue(request.startsWith("GET ${response.route} "))
                    assertFalse(request.contains("Authorization:", ignoreCase = true))
                    assertFalse(request.contains("Cookie:", ignoreCase = true))
                    val body = response.payload.toByteArray()
                    socket.getOutputStream().apply {
                        write(("HTTP/1.1 ${response.status} Fixture\r\nContent-Type: application/json\r\nConnection: close\r\n" +
                            "Content-Length: ${body.size + response.extraLength}\r\n${response.headers}\r\n").toByteArray())
                        write(body)
                        flush()
                    }
                }
            }
            server.soTimeout = 250
            try { server.accept().close(); fail("An unexpected probe request was sent") }
            catch (_: SocketTimeoutException) { }
        }
        try {
            assertEquals(expected, HttpApi("http://127.0.0.1:${server.localPort}").computerReachability())
            fixture.get(5, TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun systemDownloadReturnsOnlyTheExactAttachmentUrlAndScopedTicket() = runBlocking<Unit> {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val origin = "http://127.0.0.1:${server.localPort}"
        val path = "/v1/threads/chat/turns/turn/items/source%2Fitem/attachments/file"
        val ticket = "s".repeat(43)
        val fixture = executor.submit {
            server.accept().use { socket ->
                val request = readRequest(socket)
                assertTrue(request.startsWith("GET $path/download-ticket "))
                assertTrue(request.contains("Authorization: Bearer synthetic-token", ignoreCase = true))
                respond(socket, payload = """{"name":"release.apk","sizeBytes":37,"ticket":"$ticket"}""", close = true)
            }
        }
        try {
            val request = HttpApi(origin).systemMessageDownload("synthetic-token", "chat", "turn", "source/item", "file")
            assertEquals("$origin$path/system-download", request.url)
            assertEquals(ticket, request.ticket)
            assertEquals(AttachmentDownloadMetadata("release.apk", 37), request.metadata)
            assertFalse(request.toString().contains(ticket))
            fixture.get(5, TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun attachmentMetadataAndLargeDownloadUseSeparateAuthenticatedRequests() = runBlocking<Unit> {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val name = "Пакет + release.apk"
        val filename = "%D0%9F%D0%B0%D0%BA%D0%B5%D1%82%20%2B%20release.apk"
        val size = 9 * 1024 * 1024 + 33
        val path = "/v1/threads/chat/turns/turn/items/source%2Fitem/attachments/file"
        val block = ByteArray(64 * 1024) { (it % 251).toByte() }
        val fixture = executor.submit<Long> {
            server.accept().use { socket ->
                val request = readRequest(socket)
                assertTrue(request.startsWith("GET $path/metadata "))
                assertTrue(request.contains("Authorization: Bearer synthetic-token", ignoreCase = true))
                assertFalse(request.contains("X-Mobile-Api:", ignoreCase = true))
                respond(socket, payload = WireJson.encodeToString(AttachmentDownloadMetadata(name, size.toLong())), close = true)
            }
            val crc = CRC32()
            server.accept().use { socket ->
                val request = readRequest(socket)
                assertTrue(request.startsWith("GET $path/download "))
                assertTrue(request.contains("Authorization: Bearer synthetic-token", ignoreCase = true))
                assertFalse(request.contains("X-Mobile-Api:", ignoreCase = true))
                assertTrue(request.contains("Accept-Encoding: identity", ignoreCase = true))
                val output = socket.getOutputStream()
                writeDownloadHeaders(output, filename, size)
                var remaining = size
                while (remaining > 0) {
                    val count = minOf(block.size, remaining)
                    output.write(block, 0, count)
                    crc.update(block, 0, count)
                    remaining -= count
                }
                output.flush()
            }
            crc.value
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            val metadata = api.messageDownloadMetadata("synthetic-token", "chat", "turn", "source/item", "file")
            assertEquals(AttachmentDownloadMetadata(name, size.toLong()), metadata)
            val crc = CRC32()
            var count = 0
            var closed = false
            api.saveMessageDownload("synthetic-token", "chat", "turn", "source/item", "file", metadata, {}) {
                object : OutputStream() {
                    override fun write(value: Int) { fail("Download must write in chunks") }
                    override fun write(bytes: ByteArray, offset: Int, length: Int) {
                        assertTrue(length in 1..64 * 1024)
                        crc.update(bytes, offset, length)
                        count += length
                    }
                    override fun close() { closed = true }
                }
            }
            assertEquals(size, count)
            assertTrue(closed)
            assertEquals(fixture.get(5, TimeUnit.SECONDS).toLong(), crc.value)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun attachmentPreviewUsesTheDownloadStreamOnlyWhenExactMetadataFits() = runBlocking<Unit> {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val path = "/v1/threads/chat/turns/turn/items/source%2Fitem/attachments/file"
        val name = "report.md"
        val small = "%PDF- is literal text in this Markdown file\n".encodeToByteArray()
        val htmlName = "dashboard.html"
        val large = ByteArray(MAX_MESSAGE_FILE_PREVIEW_BYTES) { (it % 251).toByte() }
        val fileOverLimit = MAX_MESSAGE_FILE_PREVIEW_BYTES.toLong() + 1
        val rendererOverLimit = MAX_MESSAGE_MEDIA_BYTES.toLong() + 1
        val fixture = executor.submit {
            for ((file, content) in listOf(name to small, htmlName to large)) {
                server.accept().use { socket ->
                    assertTrue(readRequest(socket).startsWith("GET $path/metadata "))
                    respond(socket, payload = WireJson.encodeToString(AttachmentDownloadMetadata(file, content.size.toLong())), close = true)
                }
                server.accept().use { socket ->
                    val request = readRequest(socket)
                    assertTrue(request.startsWith("GET $path/download "))
                    assertTrue(request.contains("Authorization: Bearer synthetic-token", ignoreCase = true))
                    assertTrue(request.contains("Accept-Encoding: identity", ignoreCase = true))
                    socket.getOutputStream().apply {
                        writeDownloadHeaders(this, file, content.size)
                        write(content)
                        flush()
                    }
                }
            }
            for ((file, size) in listOf(name to fileOverLimit, "image.png" to rendererOverLimit, htmlName to rendererOverLimit)) {
                server.accept().use { socket ->
                    assertTrue(readRequest(socket).startsWith("GET $path/metadata "))
                    respond(socket, payload = WireJson.encodeToString(AttachmentDownloadMetadata(file, size)), close = true)
                }
            }
            server.soTimeout = 750
            try { server.accept().close(); fail("Oversized preview must consume no file body") }
            catch (_: SocketTimeoutException) { }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            val attachment = MessageAttachment("file", "source/item", name, "file", canOpen = true, size = 1)
            val preview = api.messageMedia("synthetic-token", "chat", "turn", attachment) {}
            assertArrayEquals(small, preview.body?.bytes)
            assertEquals("text/plain", preview.body?.mimeType)
            assertNull(preview.downloadRequired)
            val html = attachment.copy(name = htmlName)
            val filePreview = api.messageMedia("synthetic-token", "chat", "turn", html) {}
            assertArrayEquals(large, filePreview.body?.bytes)
            assertEquals("application/octet-stream", filePreview.body?.mimeType)
            assertNull(filePreview.downloadRequired)
            val image = attachment.copy(name = "image.png", kind = "image")
            val visualization = html.copy(linkTarget = "codex-visualization:${"a".repeat(64)}")
            for ((source, size) in listOf(attachment to fileOverLimit, image to rendererOverLimit, visualization to rendererOverLimit)) {
                val oversized = api.messageMedia("synthetic-token", "chat", "turn", source) {}
                assertNull(oversized.body)
                assertEquals(AttachmentDownloadMetadata(source.name, size), oversized.downloadRequired)
            }
            fixture.get(5, TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun attachmentDownloadRejectsChangedHeadersAndNeverReplaysAPartialWrite() = runBlocking<Unit> {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit {
            server.accept().use { socket ->
                assertTrue(readRequest(socket).startsWith("GET /v1/threads/chat/turns/turn/items/item/attachments/file/download "))
                val body = """{"error":"device_revoked","message":"Revoked"}""".toByteArray()
                socket.getOutputStream().apply {
                    write("HTTP/1.1 401 Unauthorized\r\nConnection: close\r\nContent-Length: ${body.size}\r\n\r\n".toByteArray())
                    write(body)
                    flush()
                }
            }
            for ((name, length) in listOf("changed.apk" to 6, "release.apk" to 7, "release.apk" to 6)) {
                server.accept().use { socket ->
                    assertTrue(readRequest(socket).startsWith("GET /v1/threads/chat/turns/turn/items/item/attachments/file/download "))
                    socket.getOutputStream().apply {
                        writeDownloadHeaders(this, name, length)
                        write(byteArrayOf(3, 1))
                        flush()
                    }
                }
            }
            server.soTimeout = 750
            try { server.accept().close(); fail("Partial file downloads must not replay") }
            catch (_: SocketTimeoutException) { }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            val metadata = AttachmentDownloadMetadata("release.apk", 6)
            val noOutput = { error("Unconfirmed destination opened") }
            val rejected = runCatching { api.saveMessageDownload("synthetic-token", "chat", "turn", "item", "file", metadata, {}, noOutput) }
            assertEquals("device_revoked", (rejected.exceptionOrNull() as ApiFailure).code)
            repeat(2) {
                val changed = runCatching { api.saveMessageDownload("synthetic-token", "chat", "turn", "item", "file", metadata, {}, noOutput) }
                assertEquals("attachment_download_changed", (changed.exceptionOrNull() as ApiFailure).code)
            }
            var closed = false
            val bytes = object : ByteArrayOutputStream() {
                override fun close() { closed = true; super.close() }
            }
            val partial = runCatching { api.saveMessageDownload("synthetic-token", "chat", "turn", "item", "file", metadata, {}) { bytes } }
            assertTrue(partial.exceptionOrNull() is ApiFailure)
            assertArrayEquals(byteArrayOf(3, 1), bytes.toByteArray())
            assertTrue(closed)
            fixture.get(5, TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    private fun writeDownloadHeaders(output: OutputStream, name: String, length: Int) {
        output.write(("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n" +
            "Content-Length: $length\r\nContent-Disposition: attachment; filename*=UTF-8''$name\r\n\r\n").toByteArray())
    }

    @Test fun workingDirectoryReadUsesTheExactThreadAndKeepsThePathUnchanged() = runBlocking<Unit> {
        val path = """D:\Проекты\child worktree"""
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 5000 }
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit {
            listOf("child" to path, "child" to null, "parent" to path, "child" to "bad\npath").forEach { (thread, directory) ->
                server.accept().use { socket ->
                    val headers = readRequest(socket)
                    assertTrue(headers.startsWith("GET /v1/threads/child/working-directory "))
                    assertTrue(headers.contains("Authorization: Bearer synthetic-token", ignoreCase = true))
                    val payload = """{"schemaVersion":1,"threadId":"$thread","workingDirectory":${WireJson.encodeToString(directory)}}"""
                    respond(socket, payload = payload, close = true)
                }
            }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            assertEquals(path, api.workingDirectory("synthetic-token", "child"))
            assertNull(api.workingDirectory("synthetic-token", "child"))
            repeat(2) {
                val result = runCatching { api.workingDirectory("synthetic-token", "child") }
                assertTrue(result.exceptionOrNull() is IllegalArgumentException)
            }
            fixture.get(5, java.util.concurrent.TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun aTruncatedResponseIsNotPublishedAndCanRecoverOnTheNextRead() = runBlocking<Unit> {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1"))
        val executor = Executors.newSingleThreadExecutor { work -> Thread(work, "truncated-read-fixture").apply { isDaemon = true } }
        val fixture = executor.submit {
            server.accept().use { socket -> readRequest(socket); respond(socket, extraLength = 20) }
            server.accept().use { socket -> readRequest(socket); respond(socket) }
        }
        try {
            val api = HttpApi("http://127.0.0.1:${server.localPort}")
            // Even valid JSON cannot be published before the declared body ends.
            val failed = runCatching { api.identity("synthetic-token") }.exceptionOrNull()
            assertTrue(failed is ApiFailure)
            assertEquals(0, (failed as ApiFailure).status)
            assertTrue("A connection truncated in the response body must recover automatically", failed.retryable)
            assertNotNull(ReadRetryBackoff().failed(failed))
            assertEquals("synthetic-server", api.identity("synthetic-token").serverId)
            fixture.get(5, java.util.concurrent.TimeUnit.SECONDS)
        } finally { server.close(); executor.shutdownNow() }
    }
    // A real reused HTTP/1 connection fails after the peer receives the request.
    // GET can reconnect; POST must retain its uncertain outcome without replay.
    @Test fun stalePooledConnectionRecoversAReadWithoutReplayingACommand() = runBlocking {
        for (command in listOf(false, true)) {
            val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 1500 }
            val requests = AtomicInteger()
            val failure = AtomicReference<Throwable>()
            val executor = Executors.newSingleThreadExecutor { work -> Thread(work, "read-reconnect-fixture").apply { isDaemon = true } }
            val fixture = executor.submit {
                try {
                    server.accept().use { socket ->
                        assertTrue(readRequest(socket).startsWith("GET /v1/session "))
                        requests.incrementAndGet(); respond(socket)
                        val request = readRequest(socket)
                        assertTrue(request.startsWith(if (command) "POST /v1/threads/chat/messages " else "GET /v1/session "))
                        requests.incrementAndGet()
                        // Closing a reused connection here loses the acknowledgement.
                    }
                    try { server.accept().use { socket ->
                        val request = readRequest(socket)
                        requests.incrementAndGet()
                        assertFalse("A command must never reconnect and replay", command)
                        assertTrue(request.startsWith("GET /v1/session ")); respond(socket)
                    } } catch (timeout: SocketTimeoutException) { if (!command) throw timeout }
                } catch (error: Throwable) { failure.set(error) }
            }
            try {
                val api = HttpApi("http://127.0.0.1:${server.localPort}")
                assertEquals("synthetic-server", api.identity("synthetic-token").serverId)
                if (command) {
                    val outcome = runCatching { api.send("synthetic-token", "chat", MessageRequest("same-operation", "Synthetic only")) }
                    assertTrue(outcome.exceptionOrNull() is ApiFailure)
                } else assertEquals("synthetic-server", api.identity("synthetic-token").serverId)
                fixture.get(5, java.util.concurrent.TimeUnit.SECONDS)
                failure.get()?.let { throw AssertionError("Socket fixture failed", it) }
                assertEquals(if (command) 2 else 3, requests.get())
            } finally { server.close(); executor.shutdownNow() }
        }
    }

    private fun readRequest(socket: Socket): String {
        socket.soTimeout = 4000
        val input = socket.getInputStream(); val headers = ByteArrayOutputStream()
        while (!headers.toString("US-ASCII").endsWith("\r\n\r\n")) {
            val next = input.read(); require(next >= 0 && headers.size() < 8192); headers.write(next)
        }
        val text = headers.toString("US-ASCII")
        val size = Regex("(?im)^Content-Length: (\\d+)\\r?$").find(text)?.groupValues?.get(1)?.toInt() ?: 0
        require(size in 0..8192)
        repeat(size) { require(input.read() >= 0) }
        return text
    }
    private fun respond(socket: Socket, extraLength: Int = 0,
        payload: String = """{"apiVersion":1,"serverId":"synthetic-server","accountEpoch":"synthetic-account","capabilities":{}}""",
        close: Boolean = false) {
        val body = payload.toByteArray()
        val connection = if (close) "Connection: close\r\n" else ""
        socket.getOutputStream().apply {
            write("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n${connection}Content-Length: ${body.size + extraLength}\r\n\r\n".toByteArray())
            write(body); flush()
        }
    }
}
