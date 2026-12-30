package dev.codex.mobile

import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.Request
import okio.BufferedSource

// The Bridge returns four booleans. Leave room for forward-compatible fields,
// but bound a missing line ending and an endless sequence of short fields separately.
private const val LIVE_LINE_BYTES = 16 * 1024L
private const val LIVE_EVENT_BYTES = 64 * 1024

private fun BridgeTransport.eventsRequest(token: String, threadId: String?, catalogRevision: String?,
    historyRevision: String?, activityRevision: String?, timeoutMs: Int? = null): Request {
    require(threadId == null || threadId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
    val route = if (timeoutMs == null) "/v1/events/stream" else "/v1/events/wait"
    val url = (base + route).toHttpUrl().newBuilder().apply {
        if (threadId != null) addQueryParameter("threadId", threadId)
        if (catalogRevision != null) addQueryParameter("catalogRevision", catalogRevision)
        if (historyRevision != null) addQueryParameter("historyRevision", historyRevision)
        if (activityRevision != null) addQueryParameter("activityRevision", activityRevision)
        if (timeoutMs != null) addQueryParameter("timeoutMs", timeoutMs.coerceIn(1_000, 25_000).toString())
    }.build()
    return Request.Builder().url(url).header("Authorization", "Bearer $token").apply {
        if (timeoutMs == null) {
            header("Accept", "text/event-stream")
            header("Cache-Control", "no-cache")
        }
    }.build()
}

internal suspend fun BridgeTransport.waitForChanges(token: String, threadId: String?, catalogRevision: String?,
    historyRevision: String?, activityRevision: String?, timeoutMs: Int): LiveWaitResult {
    val request = eventsRequest(token, threadId, catalogRevision, historyRevision, activityRevision, timeoutMs)
    return exchange(request, HttpBudget.LiveWait) { response ->
        if (response.code != 200) throw ApiFailure(response.code, "Live wait unavailable.", response.code >= 500 || response.code == 429)
        WireJson.decodeFromString<LiveWaitResult>(response.boundedText(LIVE_EVENT_BYTES))
    }
}

internal suspend fun BridgeTransport.streamEvents(token: String, threadId: String?, catalogRevision: String?,
    historyRevision: String?, activityRevision: String?,
    onConnected: () -> Unit, onEvent: suspend (LiveWaitResult) -> Unit) {
    val request = eventsRequest(token, threadId, catalogRevision, historyRevision, activityRevision)
    val owner = currentCoroutineContext().minusKey(Job)
    exchange(request, HttpBudget.Stream) { response ->
        if (response.code != 200) throw ApiFailure(response.code, "Live event stream unavailable.", response.code >= 500 || response.code == 429)
        if (!response.header("Content-Type").orEmpty().substringBefore(';').trim().equals("text/event-stream", ignoreCase = true))
            throw ApiFailure(502, "Unexpected live stream content type.", retryable = true)
        val source = response.body?.source() ?: throw ApiFailure(502, "Empty live event stream.", retryable = true)
        source.readEvents(
            connected = { withContext(owner) { onConnected() } },
            changed = { result -> withContext(owner) { onEvent(result) } }
        )
    }
}

private suspend fun BufferedSource.readEvents(connected: suspend () -> Unit, changed: suspend (LiveWaitResult) -> Unit) {
    var first = true
    var eventBytes = 0L
    var name: String? = null
    val data = StringBuilder()
    while (true) {
        currentCoroutineContext().ensureActive()
        val end = indexOf('\n'.code.toByte(), 0, LIVE_LINE_BYTES + 1)
        if (end < 0) {
            if (buffer.size > LIVE_LINE_BYTES)
                throw ApiFailure(502, "Live event line exceeded the mobile byte limit.", code = "live_event_too_large")
            return // EOF cannot dispatch an incomplete event.
        }
        eventBytes += end + 1
        if (eventBytes > LIVE_EVENT_BYTES)
            throw ApiFailure(502, "Live event exceeded the mobile byte limit.", code = "live_event_too_large")
        val line = readUtf8(end).removeSuffix("\r")
        skip(1)
        if (first) {
            first = false
            connected()
        }
        when {
            line.isEmpty() -> {
                if (name == "reset") return
                if ((name == null || name == "changed") && data.isNotEmpty()) {
                    val result = WireJson.decodeFromString<LiveWaitResult>(data.toString())
                    if (result.changed) changed(result)
                }
                eventBytes = 0
                name = null
                data.setLength(0)
            }
            line.startsWith("event:") -> name = line.substring(6).trim()
            line.startsWith("data:") -> {
                if (data.isNotEmpty()) data.append('\n')
                data.append(line.substring(5).trimStart())
            }
        }
    }
}
