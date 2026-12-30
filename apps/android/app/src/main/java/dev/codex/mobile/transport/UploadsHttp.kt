package dev.codex.mobile

import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive

internal suspend fun BridgeTransport.dictationAvailable(token: String): Boolean =
    WireJson.decodeFromString<DictationStatusResponse>(request("/v1/dictation/status", token, responseBytes = 1024).text).available

internal suspend fun BridgeTransport.transcribe(token: String, operationId: String, wav: ByteArray): DictationResult = withContext(ioDispatcher) {
    require(wav.size in (DICTATION_MIN_PCM_BYTES + 44)..(DICTATION_MAX_PCM_BYTES + 44)) { "The recording exceeded its duration limit." }
    val result = request("/v1/dictation", token, body = mapOf("operationId" to operationId, "audioBase64" to java.util.Base64.getEncoder().encodeToString(wav)), budget = HttpBudget.Command)
    WireJson.decodeFromString<DictationResult>(result.text).also {
        require(it.operationId == operationId && it.text.toByteArray(Charsets.UTF_8).size <= 16 * 1024) { "The PC returned an invalid dictation response." }
    }
}

internal suspend fun BridgeTransport.uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment = withContext(ioDispatcher) {
    require(operationId.matches(Regex("[a-fA-F0-9-]{36}")))
    suspend fun post(route: String, payload: String): String {
        repeat(4) { attempt ->
            try { return request(route, token, jsonBody = payload, budget = HttpBudget.Command).text }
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

internal suspend fun BridgeTransport.cancelUpload(token: String, operationId: String) { request("/v1/attachment-transfers/$operationId/cancel", token, body = emptyMap()) }
