package dev.codex.mobile

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.JsonPrimitive

internal suspend fun BridgeTransport.connectSession(token: String, id: String) { request(threadRoute(id) + "/connect", token, body = emptyMap(), budget = HttpBudget.Command) }

@Serializable
private data class SessionConnection(val connected: Boolean)

internal suspend fun BridgeTransport.connectDesktopHandoff(token: String, id: String) {
    val result = request(threadRoute(id) + "/connect?desktopHandoff=true", token, body = emptyMap(), budget = HttpBudget.Command, responseBytes = 4096)
    if (runCatching { WireJson.decodeFromString<SessionConnection>(result.text) }.getOrNull()?.connected != true)
        throw ApiFailure(502, "The PC server did not confirm the session connection.")
}

internal suspend fun BridgeTransport.composer(token: String, id: String): ComposerOptions =
    WireJson.decodeFromString(request(threadRoute(id) + "/composer", token).text)

internal suspend fun BridgeTransport.composerPrediction(token: String, id: String, turnId: String, manual: Boolean): ComposerPrediction {
    require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
    val body = buildJsonObject {
        put("turnId", JsonPrimitive(turnId))
        if (manual) put("manual", JsonPrimitive(true))
    }
    val result = request(threadRoute(id) + "/composer/prediction", token, jsonBody = body.toString(),
        budget = HttpBudget.Prediction, responseBytes = 8192)
    return WireJson.decodeFromString<ComposerPrediction>(result.text)
}

internal suspend fun BridgeTransport.newComposer(token: String): ComposerOptions =
    WireJson.decodeFromString(request("/v1/composer/new", token).text)

internal suspend fun BridgeTransport.changeSpeed(token: String, id: String, body: ComposerSpeedChange): CommandResult =
    WireJson.decodeFromString(request(threadRoute(id) + "/composer/speed", token, jsonBody = WireJson.encodeToString(body), budget = HttpBudget.Command).text)

internal suspend fun BridgeTransport.goal(token: String, id: String): GoalPage =
    WireJson.decodeFromString(request(threadRoute(id) + "/goal", token).text)

internal suspend fun BridgeTransport.mutateGoal(token: String, id: String, body: GoalMutation): CommandResult {
    val payload = kotlinx.serialization.json.buildJsonObject {
        put("operationId", kotlinx.serialization.json.JsonPrimitive(body.operationId))
        put("expectedRevision", kotlinx.serialization.json.JsonPrimitive(body.expectedRevision))
        put("action", kotlinx.serialization.json.JsonPrimitive(body.action))
        body.objective?.let { put("objective", kotlinx.serialization.json.JsonPrimitive(it)) }
    }
    return WireJson.decodeFromString(request(threadRoute(id) + "/goal", token, jsonBody = payload.toString(), budget = HttpBudget.Command).text)
}
