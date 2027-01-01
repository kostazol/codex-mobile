package dev.codex.mobile

import kotlinx.serialization.Serializable

@Serializable data class UsageLimitContinuation(val threadId: String, val turnId: String, val status: String, val resetAt: Long? = null)
@Serializable data class UsageLimitContinuationResponse(val continuation: UsageLimitContinuation?)
@Serializable data class UsageLimitAutoSettings(val enabled: Boolean)

private const val USAGE_LIMIT_AUTO_SETTINGS_ROUTE = "/v1/settings/usage-limit-continuation"

internal suspend fun BridgeTransport.usageLimitAutoSettings(token: String): UsageLimitAutoSettings =
    WireJson.decodeFromString(request(USAGE_LIMIT_AUTO_SETTINGS_ROUTE, token, responseBytes = 4096).text)

internal suspend fun BridgeTransport.setUsageLimitAutoSettings(token: String, enabled: Boolean): UsageLimitAutoSettings =
    WireJson.decodeFromString(request(USAGE_LIMIT_AUTO_SETTINGS_ROUTE, token,
        jsonBody = WireJson.encodeToString(UsageLimitAutoSettings(enabled)), budget = HttpBudget.Command,
        responseBytes = 4096, method = "PUT").text)

internal suspend fun BridgeTransport.usageLimitContinuation(token: String, id: String): UsageLimitContinuationResponse =
    decodeUsageLimitContinuation(request(threadRoute(id) + "/usage-limit-continuation", token, responseBytes = 4096).text, id)

internal suspend fun BridgeTransport.setUsageLimitContinuation(token: String, id: String, turnId: String,
    enabled: Boolean): UsageLimitContinuationResponse {
    val route = threadRoute(id) + "/usage-limit-continuation"
    val response = if (enabled) request(route, token, body = mapOf("turnId" to turnId), budget = HttpBudget.Command,
        responseBytes = 4096, method = "PUT")
    else request(route, token, turnId = turnId, budget = HttpBudget.Command, responseBytes = 4096, method = "DELETE")
    return decodeUsageLimitContinuation(response.text, id)
}

private fun decodeUsageLimitContinuation(json: String, id: String): UsageLimitContinuationResponse =
    WireJson.decodeFromString<UsageLimitContinuationResponse>(json).also { page ->
        require(page.continuation == null || page.continuation.threadId == id) { "Unexpected continuation thread." }
    }
