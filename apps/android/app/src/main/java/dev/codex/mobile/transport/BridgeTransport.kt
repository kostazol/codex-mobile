package dev.codex.mobile

import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.job
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.contentOrNull
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.Response
import okio.BufferedSink

private fun desktopRequiredAction(value: JsonElement?): String? =
    (value as? JsonPrimitive)?.takeIf { it.isString }?.content?.takeIf { it == "adapt_pc_server" }

internal fun transportFailure(error: IOException): ApiFailure = ApiFailure(0, when (error) {
    is java.net.SocketTimeoutException, is java.io.InterruptedIOException -> FAILURE_TIMEOUT
    is java.net.UnknownHostException -> FAILURE_DNS
    is javax.net.ssl.SSLException -> FAILURE_TLS
    else -> FAILURE_OFFLINE
}, !permanentTransportFailure(error))

private fun permanentTransportFailure(error: IOException): Boolean {
    val certificate = generateSequence<Throwable>(error) { it.cause }.take(12).any {
        it is java.security.cert.CertificateException || it is java.security.cert.CertPathValidatorException
    }
    // Pinned OkHttp reports a truncated fixed-length body as this protocol error.
    // The real-socket regression keeps that EOF distinct from malformed HTTP.
    val invalidProtocol = error is java.net.ProtocolException && error.message != "unexpected end of stream"
    return certificate || error is javax.net.ssl.SSLPeerUnverifiedException || invalidProtocol
}

fun validateServerUrl(input: String, debug: Boolean): String {
    val url = input.trim().toHttpUrl()
    require(url.username.isEmpty() && url.password.isEmpty() && url.query == null && url.fragment == null && url.encodedPath == "/") { "Enter only the server origin, such as https://mobile.example.com" }
    require(url.isHttps || (debug && url.host in setOf("127.0.0.1", "localhost", "10.0.2.2"))) { "A valid HTTPS server is required." }
    return url.toString().trimEnd('/')
}

internal enum class HttpBudget { Default, Probe, Command, Prediction, Download, LiveWait, Stream }

internal data class HttpReply(val text: String, val unchanged: Boolean, val status: Int)

private const val DEFAULT_BYTES = 128 * 1024

// An automatic HTTP follow-up (including 503 Retry-After: 0) must not send command bytes again.
private class JsonPost(text: String) : RequestBody() {
    private val bytes = text.toByteArray(Charsets.UTF_8)
    override fun contentType() = "application/json; charset=utf-8".toMediaType()
    override fun contentLength() = bytes.size.toLong()
    override fun isOneShot() = true
    override fun writeTo(sink: BufferedSink) { sink.write(bytes) }
}

/** Limit the decoded stream, including gzip and chunked bodies. A truncated fixed-length
 * response must fail even when the bytes received so far form valid JSON. */
internal fun Response.boundedText(limit: Int, tooLarge: String = "Response exceeded the mobile byte limit."): String {
    val source = body?.source() ?: return ""
    if (source.request(limit.toLong() + 1)) throw ApiFailure(502, tooLarge)
    return source.readUtf8(source.buffer.size)
}

internal fun Response.failure(text: String, fallback: String = "Operation failed ($code)."): ApiFailure {
    val error = runCatching { WireJson.parseToJsonElement(text) as? JsonObject }.getOrNull()
    fun field(name: String) = error?.get(name) as? JsonPrimitive
    return ApiFailure(code, field("message")?.contentOrNull ?: fallback,
        field("retryable")?.booleanOrNull ?: (code >= 500), field("error")?.contentOrNull,
        desktopRequiredAction(error?.get("requiredAction")))
}

/** One connection pool per Bridge. Route code chooses a budget, never a retry policy. */
internal class BridgeTransport(serverUrl: String, val ioDispatcher: CoroutineDispatcher,
    val computationDispatcher: CoroutineDispatcher) {
    val base = validateServerUrl(serverUrl, BuildConfig.ALLOW_LOOPBACK_HTTP)
    private val client = OkHttpClient.Builder().connectTimeout(6, TimeUnit.SECONDS).readTimeout(12, TimeUnit.SECONDS)
        .callTimeout(15, TimeUnit.SECONDS).retryOnConnectionFailure(false).followRedirects(false).followSslRedirects(false).build()
    // Reconnect a stale pooled socket only for GET. POST acknowledgements remain
    // uncertain on transport loss and retain their explicit operation handling.
    private val readClient = client.newBuilder().retryOnConnectionFailure(true).build()
    private val reachabilityClient by lazy {
        readClient.newBuilder().connectTimeout(2, TimeUnit.SECONDS).readTimeout(2, TimeUnit.SECONDS)
            .callTimeout(3, TimeUnit.SECONDS).build()
    }
    // Keep the per-read timeout, but let healthy large downloads run to completion.
    private val downloadClient = client.newBuilder().callTimeout(0, TimeUnit.SECONDS).build()

    private val predictionClient = client.newBuilder().readTimeout(42, TimeUnit.SECONDS).callTimeout(42, TimeUnit.SECONDS).build()
    private val longPollClient = readClient.newBuilder().readTimeout(30, TimeUnit.SECONDS).callTimeout(35, TimeUnit.SECONDS).build()
    private val sseClient = readClient.newBuilder().readTimeout(45, TimeUnit.SECONDS).callTimeout(0, TimeUnit.SECONDS).build()
    // Settings, owner revalidation and dispatch are sequential acknowledgements.
    // Keep observation budgets short and never replay a command on transport loss.
    private val commandClient = client.newBuilder().readTimeout(50, TimeUnit.SECONDS).callTimeout(55, TimeUnit.SECONDS).build()

    // Synchronous OkHttp calls bypass Dispatcher limits. Preserve the existing per-host
    // bound on finite requests, while an open event subscription has its own lifetime.
    private val requests = Semaphore(client.dispatcher.maxRequestsPerHost)

    private fun clientFor(request: Request, budget: HttpBudget): OkHttpClient {
        val selected = when (budget) {
            HttpBudget.Default -> if (request.method == "GET") readClient else client
            HttpBudget.Probe -> reachabilityClient
            HttpBudget.Command -> commandClient
            HttpBudget.Prediction -> predictionClient
            HttpBudget.Download -> downloadClient
            HttpBudget.LiveWait -> longPollClient
            HttpBudget.Stream -> sseClient
        }
        check(request.method == "GET" || !selected.retryOnConnectionFailure)
        return selected
    }

    suspend fun <T> exchange(request: Request, budget: HttpBudget, read: suspend (Response) -> T): T {
        suspend fun execute(): T = withContext(ioDispatcher) {
            val call = clientFor(request, budget).newCall(request)
            // Cancellation must close a blocking read even after headers. A child Job
            // receives cancellation immediately, without dispatching to the busy IO thread.
            val lifetime = Job(currentCoroutineContext().job)
            lifetime.invokeOnCompletion { cause -> if (cause != null) call.cancel() }
            try {
                ensureActive()
                call.execute().use { response ->
                    ensureActive()
                    val result = read(response)
                    ensureActive()
                    result
                }
            } catch (error: IOException) {
                ensureActive()
                throw transportFailure(error)
            } finally {
                lifetime.complete()
            }
        }
        return if (budget == HttpBudget.Stream) execute() else requests.withPermit { execute() }
    }

    suspend fun request(route: String, token: String? = null, body: Map<String, String>? = null,
        cursor: String? = null, revision: String? = null, jsonBody: String? = null,
        projectId: String? = null, projectless: Boolean = false, turnId: String? = null,
        itemId: String? = null, budget: HttpBudget = HttpBudget.Default, query: String? = null,
        responseBytes: Int = DEFAULT_BYTES, rawHttpErrors: Boolean = false, messageId: String? = null,
        method: String = if (body != null || jsonBody != null) "POST" else "GET"): HttpReply {
        require(projectId == null || !projectless)
        val url = (base + route).toHttpUrl().newBuilder().apply {
            if (cursor != null) addQueryParameter("cursor", cursor)
            if (!query.isNullOrBlank()) addQueryParameter("q", query)
            if (projectId != null) addQueryParameter("projectId", projectId)
            if (projectless) addQueryParameter("projectless", "true")
            if (turnId != null) addQueryParameter("turnId", turnId)
            if (itemId != null) addQueryParameter("itemId", itemId)
            if (messageId != null) addQueryParameter("messageId", messageId)
        }.build()
        val builder = Request.Builder().url(url)
        if (token != null) builder.header("Authorization", "Bearer $token")
        if (revision != null) builder.header("If-None-Match", "\"$revision\"")
        val payload = jsonBody ?: body?.let { JsonObject(it.mapValues { item -> JsonPrimitive(item.value) }).toString() }
        builder.method(method, payload?.let(::JsonPost))
        return exchange(builder.build(), budget) { response ->
            val code = response.code
            if (code == 304 || code == 204) return@exchange HttpReply("", code == 304, code)
            if (!rawHttpErrors && !response.isSuccessful) throw response.failure(response.boundedText(DEFAULT_BYTES))
            val text = try {
                response.boundedText(responseBytes)
            } catch (error: ApiFailure) {
                if (!rawHttpErrors) throw error
                // An oversized anonymous probe supplies no valid identification.
                ""
            }
            HttpReply(text, false, code)
        }
    }
}

internal fun threadRoute(id: String): String {
    require(id.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
    return "/v1/threads/$id"
}
