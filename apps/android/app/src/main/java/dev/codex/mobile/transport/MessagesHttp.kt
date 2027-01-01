package dev.codex.mobile

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive

internal suspend fun BridgeTransport.send(token: String, id: String, body: MessageRequest): CommandResult =
    WireJson.decodeFromString(request(threadRoute(id) + "/messages", token, jsonBody = WireJson.encodeToString(body), budget = HttpBudget.Command).text)

@Serializable
private data class MessageReceiptResponse(val receipt: CommandResult?)

internal suspend fun BridgeTransport.messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? = try {
    val response = request(threadRoute(id) + "/messages/receipt", token, jsonBody = WireJson.encodeToString(body), responseBytes = 4096)
    WireJson.decodeFromString<MessageReceiptResponse>(response.text).receipt
} catch (error: ApiFailure) {
    if (error.status == 404 || error.status == 501) null else throw error
}

internal suspend fun BridgeTransport.queue(token: String, id: String, revision: String?): Reply<QueuePage> {
    val result = request(threadRoute(id) + "/queue", token, revision = revision)
    return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<QueuePage>(result.text).also { validateQueuePage(it, id) })
}

internal suspend fun BridgeTransport.changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage =
    WireJson.decodeFromString<QueuePage>(request(threadRoute(id) + "/queue", token,
        jsonBody = WireJson.encodeToString(mutation), budget = HttpBudget.Command).text).also { validateQueuePage(it, id) }

internal suspend fun BridgeTransport.retryTurn(token: String, id: String, turnId: String): CommandResult =
    WireJson.decodeFromString(request(threadRoute(id) + "/retry-turn", token, body = mapOf("turnId" to turnId), budget = HttpBudget.Command).text)

internal suspend fun BridgeTransport.messageEditPreview(token: String, id: String, turnId: String, messageId: String): MessageEditPreview =
    WireJson.decodeFromString(request(threadRoute(id) + "/edit-message", token, turnId = turnId,
        messageId = messageId, responseBytes = 4096).text)

internal suspend fun BridgeTransport.editMessage(token: String, id: String, body: MessageEditRequest): CommandResult =
    WireJson.decodeFromString(request(threadRoute(id) + "/edit-message", token, jsonBody = WireJson.encodeToString(body),
        budget = HttpBudget.Command, responseBytes = 4096).text)

internal fun continuationRequest(turnId: String, afterUsageLimit: Boolean): JsonObject = JsonObject(buildMap {
    put("turnId", JsonPrimitive(turnId))
    put("continueInterrupted", JsonPrimitive(true))
    if (afterUsageLimit) put("continueAfterUsageLimit", JsonPrimitive(true))
})

internal suspend fun BridgeTransport.continueInterruptedTurn(token: String, id: String, turnId: String,
    afterUsageLimit: Boolean = false): CommandResult = WireJson.decodeFromString(request(threadRoute(id) + "/retry-turn", token,
    jsonBody = continuationRequest(turnId, afterUsageLimit).toString(), budget = HttpBudget.Command).text)

internal suspend fun BridgeTransport.stop(token: String, id: String, operationId: String): CommandResult =
    WireJson.decodeFromString(request(threadRoute(id) + "/stop", token, body = mapOf("operationId" to operationId), budget = HttpBudget.Command).text)
