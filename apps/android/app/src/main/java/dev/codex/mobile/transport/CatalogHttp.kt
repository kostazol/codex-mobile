package dev.codex.mobile

import kotlinx.coroutines.delay
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.JsonTransformingSerializer
import kotlinx.serialization.json.jsonObject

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

internal suspend fun BridgeTransport.chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
    val result = readCatalogPage(cursor, revision) { request("/v1/threads", token, cursor = cursor, revision = it) }
    return if (result.unchanged) Reply(notModified = true) else Reply(decodeWireChatPage(result.text).also { require(it.schemaVersion == 1) })
}

internal suspend fun BridgeTransport.lookupChats(token: String, ids: List<String>): ChatPage {
    val valid = Regex("[a-zA-Z0-9_-]{1,128}")
    require(ids.size in 1..50 && ids.distinct().size == ids.size && ids.all { it.matches(valid) })
    return decodeChatLookup(request("/v1/threads/lookup?ids=${ids.joinToString(",")}", token).text, ids)
}

internal suspend fun BridgeTransport.searchChats(token: String, query: String, projectId: String?, projectless: Boolean,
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

internal suspend fun BridgeTransport.projects(token: String, cursor: String?, revision: String?, query: String?): Reply<ProjectPage> {
    val result = request("/v1/projects", token, cursor = cursor, revision = revision, query = query)
    return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<ProjectPage>(result.text).also { require(it.schemaVersion == 1) })
}

internal suspend fun BridgeTransport.projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String?, revision: String?): Reply<ChatPage> {
    require(projectId != null || projectless)
    val result = readCatalogPage(cursor, revision) {
        request("/v1/threads", token, cursor = cursor, revision = it, projectId = projectId, projectless = projectless)
    }
    return if (result.unchanged) Reply(notModified = true) else Reply(decodeWireChatPage(result.text).also { require(it.schemaVersion == 1) })
}

internal suspend fun BridgeTransport.branch(token: String, id: String, request: BranchRequest): CreateThreadResult {
    require(id.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && request.turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
    val result = WireJson.decodeFromString<CreateThreadResult>(this.request("/v1/threads/$id/branch", token, jsonBody = WireJson.encodeToString(request), budget = HttpBudget.Command).text)
    require(result.operationId == request.operationId && result.action == "branch" && result.status in setOf("accepted", "uncertain"))
    result.thread?.let { require(it.id != id && it.id.matches(Regex("[a-zA-Z0-9_-]{1,128}"))) }
    if (result.status == "accepted") require(result.thread != null)
    return result
}

internal suspend fun BridgeTransport.renameThread(token: String, id: String, request: RenameThreadRequest): CommandResult {
    require(id.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && validChatName(request.name))
    val result = WireJson.decodeFromString<CommandResult>(this.request("/v1/threads/$id/name", token,
        jsonBody = WireJson.encodeToString(request), budget = HttpBudget.Command).text)
    require(result.operationId == request.operationId && result.action == "settings" && result.status in setOf("accepted", "uncertain"))
    return result
}

internal suspend fun BridgeTransport.createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
    require((request.projectId != null) != request.projectless)
    require(request.projectId == null || request.projectId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
    require(request.fromThreadId == null || request.fromThreadId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
    val result = WireJson.decodeFromString<CreateThreadResult>(this.request("/v1/threads", token, jsonBody = WireJson.encodeToString(request), budget = HttpBudget.Command).text)
    require(result.operationId == request.operationId && result.action == "create" && result.status in setOf("accepted", "uncertain"))
    if (result.status == "accepted") require(result.thread?.let { it.id.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && it.projectId == request.projectId && (!request.projectless || it.project == null) } == true)
    return result
}
