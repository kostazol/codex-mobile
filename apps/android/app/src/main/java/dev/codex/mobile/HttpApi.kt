package dev.codex.mobile

import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.coroutines.delay
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.JsonTransformingSerializer
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.Call
import okhttp3.Callback
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.OutputStream
import java.net.URLDecoder
import java.util.concurrent.TimeUnit
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

private object WireChatPage : JsonTransformingSerializer<ChatPage>(ChatPage.serializer()) {
    override fun transformDeserialize(element: JsonElement): JsonElement {
        val page = element.jsonObject.toMutableMap()
        for (group in listOf("priority", "recent")) {
            val rows = page[group] as? JsonArray ?: continue
            page[group] = JsonArray(rows.map { item ->
                val row = item.jsonObject
                JsonObject(row + ("projectMembershipKnown" to JsonPrimitive(
                    row["projectId"] == JsonNull && (row["project"] == null || row["project"] == JsonNull)
                )))
            })
        }
        return JsonObject(page)
    }
}

internal fun decodeWireChatPage(body: String): ChatPage = WireJson.decodeFromString(WireChatPage, body).also {
    require(it.catalogState == null || it.catalogState == "current" || it.refreshing)
}

internal suspend fun <T> readCatalogPage(cursor: String?, revision: String?, get: suspend (String?) -> T): T {
    try {
        return get(revision)
    } catch (error: ApiFailure) {
        if (cursor != null || error.status != 409 || error.code != "source_changed" || !error.retryable) throw error
        // The authorized view changed mid-read. Let the new source settle and request a full head.
        delay(500)
        return get(null)
    }
}

/** Optional metadata-only lookup. A failed or unsupported read must never mean an empty catalog. */
internal interface ChatLookupApi {
    suspend fun lookupChats(token: String, ids: List<String>): ChatPage
}

internal fun decodeChatLookup(body: String, ids: List<String>): ChatPage = decodeWireChatPage(body).also { page ->
    require(page.schemaVersion == 1 && !page.refreshing && page.priority.isEmpty() && page.nextCursor == null && page.searchCoverage == null)
    require(page.recent.all { it.id in ids } && page.recent.distinctBy(Chat::id).size == page.recent.size)
}

private fun desktopRequiredAction(value: JsonElement?): String? =
    (value as? JsonPrimitive)?.takeIf { it.isString }?.content?.takeIf { it == "adapt_pc_server" }

internal fun transportFailure(error: IOException): ApiFailure = ApiFailure(0, when (error) {
    is java.net.SocketTimeoutException, is java.io.InterruptedIOException -> "The PC server request timed out. Retry after checking its connection. Your draft has been kept."
    is java.net.UnknownHostException -> "The server address could not be resolved. Check the network and server address. Your draft has been kept."
    is javax.net.ssl.SSLException -> "A secure connection to the PC server could not be established. Check the server certificate and phone clock. Your draft has been kept."
    else -> "Connection unavailable. Your draft has been kept."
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

class HttpApi(serverUrl: String, private val ioDispatcher: CoroutineDispatcher,
    private val computationDispatcher: CoroutineDispatcher = MobileExecution().computation) : MobileApi, ChatLookupApi {
    override suspend fun desktopStatus(token: String): DesktopApplicationStatus = WireJson.decodeFromString(request("/v1/desktop", token).text)
    override suspend fun waitForChanges(token: String, threadId: String?, catalogRevision: String?,
        historyRevision: String?, activityRevision: String?, timeoutMs: Int): LiveWaitResult {
        require(threadId == null || threadId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        val clamped = timeoutMs.coerceIn(1_000, 25_000)
        val url = (base + "/v1/events/wait").toHttpUrl().newBuilder().apply {
            if (threadId != null) addQueryParameter("threadId", threadId)
            if (catalogRevision != null) addQueryParameter("catalogRevision", catalogRevision)
            if (historyRevision != null) addQueryParameter("historyRevision", historyRevision)
            if (activityRevision != null) addQueryParameter("activityRevision", activityRevision)
            addQueryParameter("timeoutMs", clamped.toString())
        }.build()
        val call = longPollClient.newCall(Request.Builder().url(url).header("Authorization", "Bearer $token").build())
        val text = suspendCancellableCoroutine<String> { continuation ->
            continuation.invokeOnCancellation { call.cancel() }
            call.enqueue(object : Callback {
                override fun onFailure(call: Call, e: IOException) {
                    if (continuation.isActive) continuation.resumeWithException(transportFailure(e))
                }
                override fun onResponse(call: Call, response: Response) {
                    response.use { res ->
                        if (res.code != 200) {
                            if (continuation.isActive) continuation.resumeWithException(ApiFailure(res.code, "Live wait unavailable.", res.code >= 500 || res.code == 429))
                            return
                        }
                        val body = res.body?.string().orEmpty()
                        if (continuation.isActive) continuation.resume(body)
                    }
                }
            })
        }
        return WireJson.decodeFromString(text)
    }
    override suspend fun streamEvents(token: String, threadId: String?, catalogRevision: String?,
        historyRevision: String?, activityRevision: String?,
        onConnected: () -> Unit, onEvent: suspend (LiveWaitResult) -> Unit): Unit = coroutineScope {
        require(threadId == null || threadId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        val url = (base + "/v1/events/stream").toHttpUrl().newBuilder().apply {
            if (threadId != null) addQueryParameter("threadId", threadId)
            if (catalogRevision != null) addQueryParameter("catalogRevision", catalogRevision)
            if (historyRevision != null) addQueryParameter("historyRevision", historyRevision)
            if (activityRevision != null) addQueryParameter("activityRevision", activityRevision)
        }.build()
        val request = Request.Builder().url(url)
            .header("Authorization", "Bearer $token")
            .header("Accept", "text/event-stream")
            .header("Cache-Control", "no-cache")
            .build()
        val call = sseClient.newCall(request)
        val ownerContext = currentCoroutineContext().minusKey(Job)
        // Socket reads can block even as the owning chat is cancelled.
        val cancellation = launch(start = CoroutineStart.UNDISPATCHED) {
            try { awaitCancellation() } finally { call.cancel() }
        }
        try {
            withContext(ioDispatcher) {
                call.execute().use { res ->
                    if (res.code != 200) {
                        throw ApiFailure(res.code, "Live event stream unavailable.", res.code >= 500 || res.code == 429)
                    }
                    val contentType = res.header("Content-Type").orEmpty()
                    if (!contentType.contains("text/event-stream", ignoreCase = true)) {
                        throw ApiFailure(502, "Unexpected live stream content type.", retryable = true)
                    }
                    val source = res.body?.source() ?: throw ApiFailure(502, "Empty live event stream.", retryable = true)
                    var connectedSignaled = false
                    var eventName: String? = null
                    val data = StringBuilder()
                    while (true) {
                        ensureActive()
                        val line = source.readUtf8Line() ?: break
                        if (!connectedSignaled) {
                            connectedSignaled = true
                            withContext(ownerContext) { onConnected() }
                        }
                        if (line.isEmpty()) {
                            val payload = data.toString()
                            val currentEvent = eventName
                            eventName = null
                            data.setLength(0)
                            if (currentEvent == "reset") break
                            if ((currentEvent == null || currentEvent == "changed") && payload.isNotEmpty()) {
                                val parsed = WireJson.decodeFromString<LiveWaitResult>(payload)
                                if (parsed.changed) withContext(ownerContext) { onEvent(parsed) }
                            }
                            continue
                        }
                        if (line.startsWith(":")) continue
                        when {
                            line.startsWith("event:") -> eventName = line.substring(6).trim()
                            line.startsWith("data:") -> {
                                if (data.isNotEmpty()) data.append('\n')
                                data.append(line.substring(5).trimStart())
                            }
                        }
                    }
                }
            }
        } catch (error: IOException) {
            ensureActive()
            throw transportFailure(error)
        } finally {
            cancellation.cancel()
            call.cancel()
        }
    }
    override suspend fun startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult = WireJson.decodeFromString(request("/v1/desktop/start", token, jsonBody = WireJson.encodeToString(request), httpClient = commandClient).text)
    constructor(serverUrl: String) : this(serverUrl, MobileExecution().io)
    override suspend fun branch(token: String, id: String, request: BranchRequest): CreateThreadResult {
        require(id.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && request.turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        val result = WireJson.decodeFromString<CreateThreadResult>(this.request("/v1/threads/$id/branch", token, jsonBody = WireJson.encodeToString(request), httpClient = commandClient).text)
        require(result.operationId == request.operationId && result.action == "branch" && result.status in setOf("accepted", "uncertain"))
        result.thread?.let { require(it.id != id && it.id.matches(Regex("[a-zA-Z0-9_-]{1,128}"))) }
        if (result.status == "accepted") require(result.thread != null)
        return result
    }
    override suspend fun renameThread(token: String, id: String, request: RenameThreadRequest): CommandResult {
        require(id.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && validChatName(request.name))
        val result = WireJson.decodeFromString<CommandResult>(this.request("/v1/threads/$id/name", token,
            jsonBody = WireJson.encodeToString(request), httpClient = commandClient).text)
        require(result.operationId == request.operationId && result.action == "settings" && result.status in setOf("accepted", "uncertain"))
        return result
    }
    override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
        require((request.projectId != null) != request.projectless)
        require(request.projectId == null || request.projectId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        require(request.fromThreadId == null || request.fromThreadId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        val result = WireJson.decodeFromString<CreateThreadResult>(this.request("/v1/threads", token, jsonBody = WireJson.encodeToString(request), httpClient = commandClient).text)
        require(result.operationId == request.operationId && result.action == "create" && result.status in setOf("accepted", "uncertain"))
        if (result.status == "accepted") require(result.thread?.let { it.id.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && it.projectId == request.projectId && (!request.projectless || it.project == null) } == true)
        return result
    }
    private val base = validateServerUrl(serverUrl, BuildConfig.ALLOW_LOOPBACK_HTTP)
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
    private val dictationClient = client.newBuilder().readTimeout(50, TimeUnit.SECONDS).callTimeout(55, TimeUnit.SECONDS).build()
    private val predictionClient = client.newBuilder().readTimeout(42, TimeUnit.SECONDS).callTimeout(42, TimeUnit.SECONDS).build()
    private val longPollClient = readClient.newBuilder().readTimeout(30, TimeUnit.SECONDS).callTimeout(35, TimeUnit.SECONDS).build()
    private val sseClient = readClient.newBuilder().readTimeout(45, TimeUnit.SECONDS).callTimeout(0, TimeUnit.SECONDS).build()
    // Settings, owner revalidation and dispatch are sequential acknowledgements.
    // Keep observation budgets short and never replay a command on transport loss.
    private val commandClient = client.newBuilder().readTimeout(50, TimeUnit.SECONDS).callTimeout(55, TimeUnit.SECONDS).build()
    private data class Raw(val text: String, val unchanged: Boolean, val status: Int)
    private suspend fun request(route: String, token: String? = null, body: Map<String, String>? = null, cursor: String? = null, revision: String? = null, jsonBody: String? = null, projectId: String? = null, projectless: Boolean = false, turnId: String? = null, itemId: String? = null, httpClient: OkHttpClient = client, query: String? = null, responseBytes: Int = 128 * 1024, rawHttpErrors: Boolean = false, messageId: String? = null): Raw {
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
        if (payload != null) builder.post(payload.toRequestBody("application/json".toMediaType()))
        val transport = if (payload == null && httpClient === client) readClient else httpClient
        val call = transport.newCall(builder.build())
        return suspendCancellableCoroutine { continuation ->
            continuation.invokeOnCancellation { call.cancel() }
            call.enqueue(object : Callback {
                override fun onFailure(call: Call, e: IOException) { if (continuation.isActive) continuation.resumeWithException(transportFailure(e)) }
                override fun onResponse(call: Call, response: Response) {
                    response.use {
                        try {
                            if (response.code == 304 || response.code == 204) { if (continuation.isActive) continuation.resume(Raw("", response.code == 304, response.code)); return }
                            val out = ByteArrayOutputStream()
                            val limit = if (rawHttpErrors || response.isSuccessful) responseBytes else 128 * 1024
                            response.body?.byteStream()?.use { stream ->
                                val buffer = ByteArray(minOf(8192, limit + 1))
                                while (true) {
                                    val count = stream.read(buffer, 0, minOf(buffer.size, limit - out.size() + 1))
                                    if (count == -1) break
                                    if (out.size() + count > limit) {
                                        if (!rawHttpErrors) throw ApiFailure(502, "Response exceeded the mobile byte limit.")
                                        if (continuation.isActive) continuation.resume(Raw("", false, response.code))
                                        return
                                    }
                                    out.write(buffer, 0, count)
                                }
                            }
                            val text = out.toString("UTF-8")
                            if (!response.isSuccessful && !rawHttpErrors) {
                                val error = runCatching { WireJson.parseToJsonElement(text).jsonObject }.getOrNull()
                                throw ApiFailure(response.code, error?.get("message")?.jsonPrimitive?.content ?: "Operation failed (${response.code}).", error?.get("retryable")?.jsonPrimitive?.booleanOrNull ?: (response.code >= 500), error?.get("error")?.jsonPrimitive?.content,
                                    desktopRequiredAction(error?.get("requiredAction")))
                            }
                            if (continuation.isActive) continuation.resume(Raw(text, false, response.code))
                        } catch (error: Exception) { if (continuation.isActive) continuation.resumeWithException(if (error is IOException) transportFailure(error) else error) }
                    }
                }
            })
        }
    }

    override suspend fun computerReachability(): ComputerReachability = try {
        withTimeoutOrNull(5_000) { probeComputer() } ?: ComputerReachability.Unreachable
    } catch (error: ApiFailure) {
        if (error.status == 0) ComputerReachability.Unreachable else ComputerReachability.Unverified
    }

    private suspend fun probeComputer(): ComputerReachability {
        val health = reachabilityRequest("/healthz")
        if (health.status == 200) {
            val body = health.probeBody()
            val ok = (body?.get("ok") as? JsonPrimitive)?.takeUnless { it.isString }?.booleanOrNull
            val version = (body?.get("apiVersion") as? JsonPrimitive)?.takeUnless { it.isString }?.intOrNull
            if (ok == true && version != null) {
                return if (version == 1) ComputerReachability.Reachable else ComputerReachability.Unverified
            }
            if (ok == false && version == 1) return ComputerReachability.Unreachable
        }

        // Some mobile origins expose /v1/ through a proxy that omits /healthz.
        // The exact anonymous Bridge denial arrives before native source admission.
        val session = reachabilityRequest("/v1/session")
        if (session.status in 502..504) return ComputerReachability.Unreachable
        if (session.status == 401) {
            val body = session.probeBody() ?: return ComputerReachability.Unverified
            if (body["error"] == JsonPrimitive("unauthorized") &&
                body["message"] == JsonPrimitive("A valid device access token is required.") &&
                body["retryable"] == JsonPrimitive(false)) return ComputerReachability.Reachable
        }
        return ComputerReachability.Unverified
    }

    private suspend fun reachabilityRequest(route: String) =
        request(route, httpClient = reachabilityClient, responseBytes = 1024, rawHttpErrors = true)

    private fun Raw.probeBody() = runCatching { WireJson.parseToJsonElement(text) as? JsonObject }.getOrNull()

    internal suspend fun pushClientConfiguration(token: String): PushFirebaseConfig? {
        val response = try {
            request("/v1/push/client-config", token, responseBytes = 2048)
        } catch (error: ApiFailure) {
            if (error.status == 404 && error.code == null) return null
            throw error
        }
        return WireJson.decodeFromString<PushClientConfiguration>(response.text).firebase?.also {
            if (!it.valid) throw ApiFailure(502, "The PC returned invalid notification settings.")
        }
    }

    suspend fun pushStatus(token: String): PushStatus = WireJson.decodeFromString(request("/v1/push", token).text)
    suspend fun pushRegister(token: String, fcmToken: String, key: String): PushStatus = WireJson.decodeFromString(request("/v1/push/register", token, body = mapOf("token" to fcmToken, "key" to key), httpClient = commandClient).text)
    suspend fun pushConfirm(token: String, bindingId: String, challenge: String): PushStatus = WireJson.decodeFromString(request("/v1/push/confirm", token, body = mapOf("bindingId" to bindingId, "challenge" to challenge), httpClient = commandClient).text)
    suspend fun pushAction(token: String, action: String) { require(action in setOf("test", "disable")); request("/v1/push/$action", token, body = emptyMap(), httpClient = commandClient) }
    internal suspend fun pushReceipt(token: String, receipt: PushReceiptWork) {
        if (request("/v1/push/receipt", token, body = receipt.wireBody()).status != 204)
            throw ApiFailure(400, "Unexpected notification receipt response.")
    }
    override suspend fun sessionStatus(token: String, id: String): SessionStatusPage = WireJson.decodeFromString<SessionStatusPage>(request(threadRoute(id) + "/status", token).text).also {
        require(it.schemaVersion == 1 && it.threadId == id && it.limits.size <= 8 && (it.context.usedPercent == null || it.context.usedPercent.isFinite() && it.context.usedPercent in 0.0..100.0)) { "Invalid session status from the PC." }
        require(it.limits.all { bucket -> listOfNotNull(bucket.primary, bucket.secondary).all { window -> window.remainingPercent.isFinite() && window.remainingPercent in 0.0..100.0 } }) { "Invalid account usage from the PC." }
    }
    @Serializable
    private data class WorkingDirectoryResponse(val schemaVersion: Int, val threadId: String, val workingDirectory: String? = null)

    override suspend fun workingDirectory(token: String, id: String): String? {
        val response = request(threadRoute(id) + "/working-directory", token, responseBytes = 256 * 1024)
        val result = WireJson.decodeFromString<WorkingDirectoryResponse>(response.text)
        require(result.schemaVersion == 1 && result.threadId == id)
        return result.workingDirectory?.also { path ->
            require(path.isNotBlank() && path.length <= 32767 && path.none { it.isISOControl() })
        }
    }
    override suspend fun pair(secret: String, operationId: String): Session = WireJson.decodeFromString(request("/v1/auth/pair", body = mapOf("secret" to secret, "deviceName" to "Android", "operationId" to operationId)).text)
    override suspend fun refresh(token: String, operationId: String): Session = WireJson.decodeFromString(request("/v1/auth/refresh", body = mapOf("refreshToken" to token, "operationId" to operationId)).text)
    override suspend fun identity(token: String): Identity = WireJson.decodeFromString(request("/v1/session", token).text)
    override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
        val result = readCatalogPage(cursor, revision) { request("/v1/threads", token, cursor = cursor, revision = it) }
        return if (result.unchanged) Reply(notModified = true) else Reply(decodeWireChatPage(result.text).also { require(it.schemaVersion == 1) })
    }
    override suspend fun lookupChats(token: String, ids: List<String>): ChatPage {
        val valid = Regex("[a-zA-Z0-9_-]{1,128}")
        require(ids.size in 1..50 && ids.distinct().size == ids.size && ids.all { it.matches(valid) })
        return decodeChatLookup(request("/v1/threads/lookup?ids=${ids.joinToString(",")}", token).text, ids)
    }
    override suspend fun searchChats(token: String, query: String, projectId: String?, projectless: Boolean,
        cursor: String?): ChatPage {
        require(query.isNotBlank())
        val result = readCatalogPage(cursor, null) {
            request("/v1/threads", token, cursor = cursor, query = query, projectId = projectId, projectless = projectless)
        }
        val page = decodeWireChatPage(result.text)
        if (page.searchCoverage == null) throw ApiFailure(501, "Update the PC backend to search chat history.")
        require(page.schemaVersion == 1 && when (page.searchCoverage) {
            "partial" -> !page.nextCursor.isNullOrBlank() && page.nextCursor != cursor
            "complete", "incomplete" -> page.nextCursor == null
            else -> false
        })
        return page
    }
    override suspend fun scheduledTasks(token: String): ScheduledTaskList =
        WireJson.decodeFromString<ScheduledTaskList>(request("/v1/automations", token, responseBytes = 1024 * 1024).text).also { list ->
            require(list.tasks.size <= 256 && list.tasks.all { validScheduledId(it.id) } &&
                list.tasks.distinctBy { it.id }.size == list.tasks.size)
        }

    override suspend fun scheduledTask(token: String, id: String, cursor: String?): ScheduledTaskDetailPage {
        require(validScheduledId(id))
        val page = WireJson.decodeFromString<ScheduledTaskDetailPage>(
            request("/v1/automations/$id", token, cursor = cursor, responseBytes = 512 * 1024).text)
        require(page.task.id == id && page.runs.size <= 20 && page.runs.all {
            validScheduledId(it.chat.id) && it.chat.automationId == id
        })
        return page
    }

    override suspend fun changeScheduledTask(token: String, request: ScheduledTaskRequest): CreateThreadResult {
        val response = this.request("/v1/automations", token, jsonBody = WireJson.encodeToString(request), httpClient = commandClient)
        val result = WireJson.decodeFromString<CreateThreadResult>(response.text)
        val run = request.action == "run"
        require(result.operationId == request.operationId && result.status in setOf("accepted", "uncertain"))
        require(result.action == (if (run) "create" else "settings"))
        if (run && result.status == "accepted") require(result.thread?.let {
            validScheduledId(it.id) && it.automationId == request.taskId
        } == true)
        return result
    }

    override suspend fun projects(token: String, cursor: String?, revision: String?, query: String?): Reply<ProjectPage> {
        val result = request("/v1/projects", token, cursor = cursor, revision = revision, query = query)
        return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<ProjectPage>(result.text).also { require(it.schemaVersion == 1) })
    }
    override suspend fun projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String?, revision: String?): Reply<ChatPage> {
        require(projectId != null || projectless)
        val result = readCatalogPage(cursor, revision) {
            request("/v1/threads", token, cursor = cursor, revision = it, projectId = projectId, projectless = projectless)
        }
        return if (result.unchanged) Reply(notModified = true) else Reply(decodeWireChatPage(result.text).also { require(it.schemaVersion == 1) })
    }
    override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
        val result = request(threadRoute(id) + "/activity?view=compact", token, revision = revision)
        return if (result.unchanged) Reply(notModified = true) else withContext(computationDispatcher) { Reply(WireJson.decodeFromString<ActivityPage>(result.text).also {
            require(it.schemaVersion == 1 && it.threadId == id && it.items.isEmpty() && !it.truncated && result.text.toByteArray(Charsets.UTF_8).size <= 64 * 1024) {
                "The PC returned an invalid compact activity page."
            }
            it.failure?.let { failure ->
                require(failure.turnId == it.turnId && failure.turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
            }
            require(it.participants.size <= 20 && it.participants.all { participant -> participant.agent.parentThreadId == id && participant.agent.id != id && participant.agent.readOnly })
        }) }
    }
    override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
        require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        val result = request(threadRoute(id) + "/turns/$turnId/events?view=desktop", token, cursor = cursor, revision = revision, responseBytes = HISTORY_RESPONSE_BYTES)
        return if (result.unchanged) Reply(notModified = true) else withContext(computationDispatcher) {
            Reply(WireJson.decodeFromString<TimelinePage>(result.text).also { validateTimeline(it, id, turnId); require(it.grouped && it.groupId == null) })
        }
    }
    override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
        require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && groupId.matches(Regex("[a-f0-9]{64}")))
        val result = request(threadRoute(id) + "/turns/$turnId/groups/$groupId", token, cursor = cursor, responseBytes = HISTORY_RESPONSE_BYTES)
        return withContext(computationDispatcher) {
            Reply(WireJson.decodeFromString<TimelinePage>(result.text).also { validateTimeline(it, id, turnId); require(it.grouped && it.groupId == groupId) })
        }
    }
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
        val result = request(threadRoute(id) + "/turns?view=desktop", token, cursor = cursor, revision = revision, responseBytes = HISTORY_RESPONSE_BYTES)
        return if (result.unchanged) Reply(notModified = true) else withContext(computationDispatcher) { Reply(WireJson.decodeFromString<HistoryPage>(result.text).also { page ->
            require(page.schemaVersion == 1 && page.threadId == id && page.turns.size <= 10)
            page.turns.forEach { turn ->
                val outline = requireNotNull(turn.outline) { "The PC returned a turn without its history outline." }
                require(outline.grouped && outline.groupId == null && turn.activity.isEmpty() && !turn.activityTruncated) {
                    "The PC returned an invalid grouped history turn."
                }
                validateTimeline(outline, id, turn.id)
                turn.messages.forEach(::validateMessageAttachments)
            }
        }) }
    }
    private fun mediaRequest(token: String, id: String, turnId: String, itemId: String, attachmentId: String,
        action: String): Request.Builder {
        threadRoute(id)
        require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        require(itemId.isNotBlank() && itemId.length <= 512 && itemId.none(Char::isISOControl))
        require(attachmentId.matches(Regex("[a-zA-Z0-9_-]{1,64}")))
        val url = base.toHttpUrl().newBuilder().addPathSegment("v1").addPathSegment("threads").addPathSegment(id)
            .addPathSegment("turns").addPathSegment(turnId).addPathSegment("items").addPathSegment(itemId)
            .addPathSegment("attachments").addPathSegment(attachmentId).addPathSegment(action)
        return Request.Builder().url(url.build()).header("Authorization", "Bearer $token")
    }

    override suspend fun messageMedia(token: String, id: String, turnId: String, attachment: MessageAttachment,
        requireActive: () -> Unit): MessageMediaState {
        requireActive()
        val metadata = messageDownloadMetadata(token, id, turnId, attachment.itemId, attachment.id)
        requireActive()
        if (metadata.sizeBytes > attachment.previewByteLimit()) return MessageMediaState(downloadRequired = metadata)
        val size = metadata.sizeBytes.toInt()
        // Transfer directly into the retained buffer after the shared download
        // reader validates the headers against the bounded metadata.
        val destination = object : ByteArrayOutputStream(size) {
            fun bytes(): ByteArray {
                check(count == size)
                return buf
            }
        }
        val streamClient = if (size > MAX_MESSAGE_MEDIA_BYTES) downloadClient else readClient
        transferMessageDownload(streamClient, token, id, turnId, attachment.itemId, attachment.id, metadata, requireActive) { destination }
        requireActive()
        val bytes = destination.bytes()
        val mime = withContext(computationDispatcher) { previewMediaMime(attachment, metadata.name, bytes) }
        return MessageMediaState(body = MessageMediaBody(bytes, mime))
    }

    override suspend fun messageDownloadMetadata(token: String, id: String, turnId: String, itemId: String,
        attachmentId: String): AttachmentDownloadMetadata {
        val request = mediaRequest(token, id, turnId, itemId, attachmentId, "metadata").build()
        return downloadResponse(readClient.newCall(request)) { response ->
            if (response.code != 200) throw downloadResponseFailure(response)
            val body = downloadResponseText(response, 4096)
            val metadata = runCatching { WireJson.decodeFromString<AttachmentDownloadMetadata>(body) }.getOrNull()
            if (metadata == null || !validDownloadName(metadata.name) || metadata.sizeBytes < 0)
                throw ApiFailure(502, "The PC returned invalid attachment metadata.")
            metadata
        }
    }

    override suspend fun systemMessageDownload(token: String, id: String, turnId: String, itemId: String,
        attachmentId: String): SystemMessageDownloadRequest {
        val request = mediaRequest(token, id, turnId, itemId, attachmentId, "download-ticket").build()
        return downloadResponse(readClient.newCall(request)) { response ->
            if (response.code != 200) throw downloadResponseFailure(response)
            val reply = runCatching { WireJson.decodeFromString<SystemDownloadTicket>(downloadResponseText(response, 4096)) }.getOrNull()
            if (reply == null || !validDownloadName(reply.name) || reply.sizeBytes < 0 ||
                !reply.ticket.matches(Regex("[a-zA-Z0-9_-]{32,128}"))) {
                throw ApiFailure(502, "The PC returned an invalid download ticket.")
            }
            val url = mediaRequest(token, id, turnId, itemId, attachmentId, "system-download").build().url.toString()
            SystemMessageDownloadRequest(url, reply.ticket, AttachmentDownloadMetadata(reply.name, reply.sizeBytes))
        }
    }

    @kotlinx.serialization.Serializable
    private class SystemDownloadTicket(val name: String, val sizeBytes: Long, val ticket: String)

    override suspend fun saveMessageDownload(token: String, id: String, turnId: String, itemId: String, attachmentId: String,
        metadata: AttachmentDownloadMetadata, requireActive: () -> Unit, openOutput: () -> OutputStream) =
        transferMessageDownload(downloadClient, token, id, turnId, itemId, attachmentId, metadata, requireActive, openOutput)

    private suspend fun transferMessageDownload(httpClient: OkHttpClient, token: String, id: String, turnId: String,
        itemId: String, attachmentId: String,
        metadata: AttachmentDownloadMetadata, requireActive: () -> Unit, openOutput: () -> OutputStream) {
        val request = mediaRequest(token, id, turnId, itemId, attachmentId, "download")
            .header("Accept-Encoding", "identity").build()
        downloadResponse(httpClient.newCall(request)) { response ->
            requireActive()
            if (response.code != 200) throw downloadResponseFailure(response)
            if (downloadHeaderName(response) != metadata.name || downloadHeaderSize(response) != metadata.sizeBytes) throw downloadChanged()
            val body = response.body ?: throw downloadChanged()
            val input = body.byteStream()
            requireActive()
            openOutput().use { output ->
                val buffer = ByteArray(64 * 1024)
                var copied = 0L
                while (true) {
                    requireActive()
                    val count = input.read(buffer)
                    if (count < 0) break
                    if (count > metadata.sizeBytes - copied) throw downloadChanged()
                    requireActive()
                    output.write(buffer, 0, count)
                    copied += count
                }
                if (copied != metadata.sizeBytes) throw ApiFailure(502, "The attachment transfer ended early.")
                requireActive()
            }
        }
    }

    private suspend fun <T> downloadResponse(call: Call, read: (Response) -> T): T =
        suspendCancellableCoroutine { continuation ->
            continuation.invokeOnCancellation { call.cancel() }
            call.enqueue(object : Callback {
                override fun onFailure(call: Call, e: IOException) {
                    if (continuation.isActive) continuation.resumeWithException(transportFailure(e))
                }
                override fun onResponse(call: Call, response: Response) {
                    try {
                        val result = response.use {
                            if (!continuation.isActive) throw CancellationException("Attachment download cancelled.")
                            read(it)
                        }
                        if (continuation.isActive) continuation.resume(result)
                    } catch (error: Exception) {
                        if (continuation.isActive) continuation.resumeWithException(if (error is IOException) transportFailure(error) else error)
                    }
                }
            })
        }

    private fun downloadResponseFailure(response: Response): ApiFailure {
        val text = downloadResponseText(response, 16 * 1024)
        val error = runCatching { WireJson.parseToJsonElement(text).jsonObject }.getOrNull()
        fun field(name: String) = error?.get(name) as? JsonPrimitive
        return ApiFailure(response.code, field("message")?.contentOrNull ?: "Attachment download failed (${response.code}).",
            field("retryable")?.booleanOrNull ?: (response.code >= 500), field("error")?.contentOrNull,
            desktopRequiredAction(error?.get("requiredAction")))
    }

    private fun downloadResponseText(response: Response, limit: Int): String {
        val out = ByteArrayOutputStream()
        val stream = response.body?.byteStream() ?: return ""
        val buffer = ByteArray(4096)
        while (true) {
            val count = stream.read(buffer)
            if (count < 0) break
            if (count > limit - out.size()) throw ApiFailure(502, "The attachment metadata response was too large.")
            out.write(buffer, 0, count)
        }
        return out.toString("UTF-8")
    }

    private fun downloadHeaderSize(response: Response): Long? {
        if (response.header("Transfer-Encoding") != null ||
            response.headers("Content-Encoding").any { !it.equals("identity", ignoreCase = true) }) return null
        return response.headers("Content-Length").singleOrNull()?.toLongOrNull()
            ?.takeIf { it >= 0 && it == response.body?.contentLength() }
    }

    private fun downloadHeaderName(response: Response): String? {
        val encoded = response.headers("Content-Disposition").singleOrNull()
            ?.substringAfter("; filename*=UTF-8''", "")?.takeIf { it.length in 1..1920 } ?: return null
        return runCatching { URLDecoder.decode(encoded.replace("+", "%2B"), "UTF-8") }.getOrNull()?.takeIf(::validDownloadName)
    }

    private fun validDownloadName(name: String) = name.isNotBlank() && name.length <= MAX_ATTACHMENT_NAME_LENGTH &&
        name.none { it.isISOControl() || it == '/' || it == '\\' }
    override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> {
        val result = request(threadRoute(id) + "/subagents", token, cursor = cursor, revision = revision)
        return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<SubagentPage>(result.text).also {
            require(it.schemaVersion == 1 && it.threadId == id && it.agents.size <= 20 && result.text.toByteArray(Charsets.UTF_8).size <= 64 * 1024)
            require(it.agents.all { agent -> agent.parentThreadId == id && agent.id != id && agent.readOnly })
        })
    }
    override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
        val result = request(threadRoute(id) + "/activity/detail", token, revision = revision, turnId = turnId, itemId = itemId)
        return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<ActivityDetail>(result.text).also {
            require(it.schemaVersion == 1 && it.threadId == id && it.turnId == turnId && it.itemId == itemId && result.text.toByteArray(Charsets.UTF_8).size <= 64 * 1024)
        })
    }
    override suspend fun logout(token: String) { request("/v1/auth/logout", token, body = emptyMap()) }
    private fun threadRoute(id: String): String { require(id.matches(Regex("[a-zA-Z0-9_-]{1,128}"))); return "/v1/threads/$id" }
    override suspend fun goal(token: String, id: String): GoalPage = WireJson.decodeFromString(request(threadRoute(id) + "/goal", token).text)
    override suspend fun mutateGoal(token: String, id: String, body: GoalMutation): CommandResult {
        val payload = kotlinx.serialization.json.buildJsonObject {
            put("operationId", kotlinx.serialization.json.JsonPrimitive(body.operationId))
            put("expectedRevision", kotlinx.serialization.json.JsonPrimitive(body.expectedRevision))
            put("action", kotlinx.serialization.json.JsonPrimitive(body.action))
            body.objective?.let { put("objective", kotlinx.serialization.json.JsonPrimitive(it)) }
        }
        return WireJson.decodeFromString(request(threadRoute(id) + "/goal", token, jsonBody = payload.toString(), httpClient = commandClient).text)
    }
    override suspend fun connectSession(token: String, id: String) { request(threadRoute(id) + "/connect", token, body = emptyMap(), httpClient = commandClient) }
    @Serializable
    private data class SessionConnection(val connected: Boolean)

    override suspend fun connectDesktopHandoff(token: String, id: String) {
        val result = request(threadRoute(id) + "/connect?desktopHandoff=true", token, body = emptyMap(), httpClient = commandClient, responseBytes = 4096)
        if (runCatching { WireJson.decodeFromString<SessionConnection>(result.text) }.getOrNull()?.connected != true)
            throw ApiFailure(502, "The PC server did not confirm the session connection.")
    }
    override suspend fun composer(token: String, id: String): ComposerOptions = WireJson.decodeFromString(request(threadRoute(id) + "/composer", token).text)
    override suspend fun composerPrediction(token: String, id: String, turnId: String, manual: Boolean): ComposerPrediction {
        require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        val body = buildJsonObject {
            put("turnId", JsonPrimitive(turnId))
            if (manual) put("manual", JsonPrimitive(true))
        }
        val result = request(threadRoute(id) + "/composer/prediction", token, jsonBody = body.toString(),
            httpClient = predictionClient, responseBytes = 8192)
        return WireJson.decodeFromString<ComposerPrediction>(result.text)
    }
    override suspend fun newComposer(token: String): ComposerOptions = WireJson.decodeFromString(request("/v1/composer/new", token).text)
    override suspend fun changeSpeed(token: String, id: String, body: ComposerSpeedChange): CommandResult = WireJson.decodeFromString(request(threadRoute(id) + "/composer/speed", token, jsonBody = WireJson.encodeToString(body), httpClient = commandClient).text)
    override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
        val result = request(threadRoute(id) + "/questions", token, revision = revision)
        return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<QuestionPage>(result.text).also {
            require(it.schemaVersion == 1 && it.threadId == id && it.questions.size <= 12 && it.questions.all { question -> question.options.size <= 12 })
            require(it.pendingNativeTurnId?.matches(Regex("[a-zA-Z0-9_-]{1,128}")) != false)
            require(it.questions.filter { question -> question.choicesOnly }.all { question ->
                question.options.isNotEmpty() && question.options.all { option -> option.isNotBlank() && option.length <= 4000 } &&
                    question.options.distinct().size == question.options.size
            })
        })
    }
    override suspend fun observeQuestions(token: String, id: String, turnId: String) {
        require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        val result = request(threadRoute(id) + "/questions/observe", token, body = mapOf("turnId" to turnId),
            httpClient = commandClient, responseBytes = 4096)
        if (result.status != 204) throw ApiFailure(502, "The PC server did not confirm question observation.")
    }
    override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult = WireJson.decodeFromString(request(threadRoute(id) + "/questions/respond", token, jsonBody = WireJson.encodeToString(body), httpClient = commandClient).text)
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult = WireJson.decodeFromString(request(threadRoute(id) + "/messages", token, jsonBody = WireJson.encodeToString(body), httpClient = commandClient).text)
    @Serializable
    private data class MessageReceiptResponse(val receipt: CommandResult?)

    override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? = try {
        val response = request(threadRoute(id) + "/messages/receipt", token, jsonBody = WireJson.encodeToString(body), responseBytes = 4096)
        WireJson.decodeFromString<MessageReceiptResponse>(response.text).receipt
    } catch (error: ApiFailure) {
        if (error.status == 404 || error.status == 501) null else throw error
    }
    override suspend fun queue(token: String, id: String, revision: String?): Reply<QueuePage> {
        val result = request(threadRoute(id) + "/queue", token, revision = revision)
        return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<QueuePage>(result.text).also { validateQueuePage(it, id) })
    }
    override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage = WireJson.decodeFromString<QueuePage>(request(threadRoute(id) + "/queue", token, jsonBody = WireJson.encodeToString(mutation), httpClient = commandClient).text).also {
        validateQueuePage(it, id)
    }
    override suspend fun retryTurn(token: String, id: String, turnId: String): CommandResult =
        WireJson.decodeFromString(request(threadRoute(id) + "/retry-turn", token, body = mapOf("turnId" to turnId), httpClient = commandClient).text)
    override suspend fun messageEditPreview(token: String, id: String, turnId: String, messageId: String): MessageEditPreview =
        WireJson.decodeFromString(request(threadRoute(id) + "/edit-message", token, turnId = turnId,
            messageId = messageId, responseBytes = 4096).text)
    override suspend fun editMessage(token: String, id: String, body: MessageEditRequest): CommandResult =
        WireJson.decodeFromString(request(threadRoute(id) + "/edit-message", token, jsonBody = WireJson.encodeToString(body),
            httpClient = commandClient, responseBytes = 4096).text)
    override suspend fun continueInterruptedTurn(token: String, id: String, turnId: String): CommandResult =
        WireJson.decodeFromString(request(threadRoute(id) + "/retry-turn", token,
            jsonBody = JsonObject(mapOf("turnId" to JsonPrimitive(turnId), "continueInterrupted" to JsonPrimitive(true))).toString(),
            httpClient = commandClient).text)
    override suspend fun stop(token: String, id: String, operationId: String): CommandResult = WireJson.decodeFromString(request(threadRoute(id) + "/stop", token, body = mapOf("operationId" to operationId), httpClient = commandClient).text)
    override suspend fun dictationAvailable(token: String): Boolean =
        WireJson.decodeFromString<DictationStatusResponse>(request("/v1/dictation/status", token, responseBytes = 1024).text).available
    override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult = withContext(ioDispatcher) {
        require(wav.size in (DICTATION_MIN_PCM_BYTES + 44)..(DICTATION_MAX_PCM_BYTES + 44)) { "The recording exceeded its duration limit." }
        val result = request("/v1/dictation", token, body = mapOf("operationId" to operationId, "audioBase64" to java.util.Base64.getEncoder().encodeToString(wav)), httpClient = dictationClient)
        WireJson.decodeFromString<DictationResult>(result.text).also {
            require(it.operationId == operationId && it.text.toByteArray(Charsets.UTF_8).size <= 16 * 1024) { "The PC returned an invalid dictation response." }
        }
    }
    override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment = withContext(ioDispatcher) {
        require(operationId.matches(Regex("[a-fA-F0-9-]{36}")))
        suspend fun post(route: String, payload: String): String {
            repeat(4) { attempt ->
                try { return request(route, token, jsonBody = payload, httpClient = commandClient).text }
                catch (error: ApiFailure) { if (attempt == 3 || error.status !in setOf(0, 429, 502, 503, 504)) throw error; delay(300L * (attempt + 1)) }
            }
            error("Unreachable")
        }
        val route = "/v1/attachment-transfers/$operationId"
        val metadata = JsonObject(mapOf("operationId" to JsonPrimitive(operationId), "name" to JsonPrimitive(source.name.take(MAX_ATTACHMENT_NAME_LENGTH)), "mimeType" to JsonPrimitive(source.mimeType), "size" to (source.size?.let(::JsonPrimitive) ?: kotlinx.serialization.json.JsonNull)))
        val start = WireJson.decodeFromString<UploadOffset>(post("/v1/attachment-transfers", metadata.toString()))
        transferAttachment(source, start, chunk = { offset, bytes ->
            val payload = JsonObject(mapOf("offset" to JsonPrimitive(offset), "dataBase64" to JsonPrimitive(java.util.Base64.getEncoder().encodeToString(bytes))))
            WireJson.decodeFromString<UploadOffset>(post("$route/chunks", payload.toString())).offset
        }, complete = { size, digest ->
            WireJson.decodeFromString<Attachment>(post("$route/complete", JsonObject(mapOf("size" to JsonPrimitive(size), "sha256" to JsonPrimitive(digest))).toString()))
        }, progress = progress)
    }
    override suspend fun cancelUpload(token: String, operationId: String) { request("/v1/attachment-transfers/$operationId/cancel", token, body = emptyMap()) }
}
