package dev.codex.mobile

import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

class DictationProviderTest {
    @Test fun normalizesCodexLbAndFullEndpointUrls() {
        val cases = mapOf(
            " speech.example.com " to "https://speech.example.com/v1/audio/transcriptions",
            " https://speech.example.com " to "https://speech.example.com/v1/audio/transcriptions",
            "speech.example.com/v1" to "https://speech.example.com/v1/audio/transcriptions",
            "https://speech.example.com/v1" to "https://speech.example.com/v1/audio/transcriptions",
            "https://speech.example.com/v1/" to "https://speech.example.com/v1/audio/transcriptions",
            "https://speech.example.com/v1/audio/transcriptions" to "https://speech.example.com/v1/audio/transcriptions",
            "speech.example.com:8443/openai/" to "https://speech.example.com:8443/openai/v1/audio/transcriptions",
            "https://speech.example.com/openai/" to "https://speech.example.com/openai/v1/audio/transcriptions",
            "https://speech.example.com/openai/v1/audio/transcriptions/" to
                "https://speech.example.com/openai/v1/audio/transcriptions",
            "https://speech.example.com/openai/audio/transcriptions" to
                "https://speech.example.com/openai/audio/transcriptions",
        )
        for ((input, expected) in cases) {
            val settings = validateDictationProviderSettings(input, DEFAULT_DICTATION_PROVIDER_MODEL, " synthetic-key ")
            assertEquals(expected, settings.endpoint)
            assertEquals(settings, validateDictationProviderSettings(settings.endpoint, settings.model, settings.apiKey))
            assertEquals("gpt-4o-transcribe", settings.model)
            assertEquals("synthetic-key", settings.apiKey)
            assertFalse(settings.toString().contains("synthetic-key"))
        }
        assertNull(validateDictationProviderSettings(cases.values.first(), "custom/model", " ").apiKey)
    }

    @Test fun rejectsInvalidSettingsWithoutEchoingValues() {
        val invalid = listOf(
            "",
            "//speech.example.com",
            "https:/speech.example.com",
            "ftp://speech.example.com",
            "http://192.168.1.2:2455",
            "synthetic-key@speech.example.com",
            "speech.example.com?key=synthetic-key",
            "https://synthetic-key@speech.example.com",
            "https://@speech.example.com",
            "https://speech.example.com?key=synthetic-key",
            "https://speech.example.com#synthetic-key",
            "https://speech.example.com/invalid path",
        )
        for (url in invalid) {
            val error = runCatching { validateDictationProviderSettings(url, DEFAULT_DICTATION_PROVIDER_MODEL, null) }
                .exceptionOrNull() as DictationProviderSettingsException
            assertEquals(DictationProviderSettingsField.Endpoint, error.field)
            assertFalse(error.message.orEmpty().contains("synthetic-key"))
        }
        val localhost = "http://127.0.0.1:2455"
        assertTrue(runCatching {
            validateDictationProviderSettings(localhost, DEFAULT_DICTATION_PROVIDER_MODEL, null, allowLoopbackHttp = false)
        }.exceptionOrNull() is DictationProviderSettingsException)
        assertEquals("$localhost/v1/audio/transcriptions", validateDictationProviderSettings(
            localhost, DEFAULT_DICTATION_PROVIDER_MODEL, null, allowLoopbackHttp = true,
        ).endpoint)
        for ((model, key, expected) in listOf(
            Triple(" ", null, DictationProviderSettingsField.Model),
            Triple("test\nmodel", null, DictationProviderSettingsField.Model),
            Triple(DEFAULT_DICTATION_PROVIDER_MODEL, "synthetic-key\r\nInjected: value", DictationProviderSettingsField.ApiKey),
        )) {
            val error = runCatching { validateDictationProviderSettings("https://speech.example.com", model, key) }
                .exceptionOrNull() as DictationProviderSettingsException
            assertEquals(expected, error.field)
        }
    }

    @Test fun sendsWavInOpenAiMultipartAndReturnsProviderText() = runBlocking {
        val wav = pcmToWav(ByteArray(DICTATION_MIN_PCM_BYTES) { ((it % 11) + 32).toByte() })
        withServer({ request ->
            assertEquals("POST /forward/v1/audio/transcriptions HTTP/1.1", request.line)
            assertEquals("Bearer synthetic-provider-key", request.headers["authorization"])
            assertEquals("application/json", request.headers["accept"])
            val contentType = request.headers.getValue("content-type")
            assertTrue(contentType.startsWith("multipart/form-data; boundary="))
            val body = request.body
            assertTrue(body.contains("name=\"file\"; filename=\"dictation.wav\""))
            assertTrue(body.contains("Content-Type: audio/wav"))
            assertTrue(body.contains(wav.toString(Charsets.ISO_8859_1)))
            val parts = body.split("--" + contentType.substringAfter("boundary="))
            fun field(name: String) = parts.single { it.contains("name=\"$name\"") }
                .substringAfter("\r\n\r\n").removeSuffix("\r\n")
            assertEquals("gpt-4o-transcribe", field("model"))
            assertEquals("json", field("response_format"))
            FixtureResponse(200, """{"text":"Текст диктовки","other":"ignored"}""")
        }) { origin ->
            val settings = settings("$origin/forward", "synthetic-provider-key")
            val result = DictationProviderClient(allowLoopbackHttp = true).transcribe(settings, "part-1", wav)
            assertEquals(DictationResult("part-1", "Текст диктовки"), result)
        }
    }

    @Test fun handlesProviderFailuresWithoutRedirectsOrAutomaticUploadReplay() = runBlocking {
        val wav = pcmToWav(ByteArray(DICTATION_MIN_PCM_BYTES))
        val cases = listOf(
            Triple(302, DictationProviderFailureKind.Endpoint, false),
            Triple(401, DictationProviderFailureKind.Credentials, false),
            Triple(429, DictationProviderFailureKind.RateLimited, true),
            Triple(503, DictationProviderFailureKind.Unavailable, true),
            Triple(200, DictationProviderFailureKind.InvalidResponse, false),
        )
        for ((status, kind, retryable) in cases) {
            val requests = AtomicInteger()
            withServer({ request ->
                requests.incrementAndGet()
                assertNull(request.headers["authorization"])
                FixtureResponse(status, "private upstream content", listOf("Location: /unexpected", "Retry-After: 0"))
            }) { origin ->
                val error = runCatching {
                    DictationProviderClient(allowLoopbackHttp = true).transcribe(settings(origin), "part-1", wav)
                }.exceptionOrNull() as DictationProviderFailure
                assertEquals(kind, error.kind)
                assertEquals(retryable, error.retryable)
                assertFalse(error.message.orEmpty().contains("private upstream content"))
                assertEquals(1, requests.get())
            }
        }
    }

    private fun settings(endpoint: String, key: String? = null) =
        validateDictationProviderSettings(endpoint, DEFAULT_DICTATION_PROVIDER_MODEL, key, allowLoopbackHttp = true)

    private data class FixtureRequest(val line: String, val headers: Map<String, String>, val body: String)
    private data class FixtureResponse(val status: Int, val body: String, val headers: List<String> = emptyList())

    private suspend fun withServer(handle: (FixtureRequest) -> FixtureResponse, run: suspend (String) -> Unit) {
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1"))
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit {
            try {
                while (!server.isClosed) server.accept().use { socket ->
                    socket.soTimeout = 5000
                    val response = handle(readRequest(socket))
                    val bytes = response.body.toByteArray(Charsets.UTF_8)
                    val headers = listOf(
                        "HTTP/1.1 ${response.status} Fixture", "Content-Type: application/json",
                        "Content-Length: ${bytes.size}", "Connection: close",
                    ) + response.headers
                    socket.getOutputStream().apply {
                        write(headers.joinToString("\r\n", postfix = "\r\n\r\n").toByteArray(Charsets.US_ASCII))
                        write(bytes)
                        flush()
                    }
                }
            } catch (e: SocketException) {
                if (!server.isClosed) throw e
            }
        }
        try {
            withTimeout(10_000) { run("http://127.0.0.1:${server.localPort}") }
        } finally {
            server.close()
            executor.shutdown()
            fixture.get(6, TimeUnit.SECONDS)
        }
    }

    private fun readRequest(socket: Socket): FixtureRequest {
        val input = DataInputStream(socket.getInputStream().buffered())
        val header = ByteArrayOutputStream()
        val separator = "\r\n\r\n".toByteArray(Charsets.US_ASCII)
        var matched = 0
        while (matched < separator.size) {
            val next = input.readUnsignedByte()
            check(header.size() < 8192)
            header.write(next)
            matched = if (next == separator[matched].toInt()) matched + 1 else if (next == '\r'.code) 1 else 0
        }
        val lines = header.toString("US-ASCII").removeSuffix("\r\n\r\n").split("\r\n")
        val headers = lines.drop(1).associate { it.substringBefore(':').lowercase() to it.substringAfter(':').trim() }
        val length = headers["content-length"]?.toInt() ?: 0
        check(length in 0..16_384)
        val body = ByteArray(length).also(input::readFully)
        return FixtureRequest(lines.first(), headers, body.toString(Charsets.ISO_8859_1))
    }
}
