package dev.codex.mobile

import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.intOrNull

internal suspend fun BridgeTransport.pair(secret: String, operationId: String): Session =
    WireJson.decodeFromString(request("/v1/auth/pair", body = mapOf("secret" to secret, "deviceName" to "Android", "operationId" to operationId)).text)

@Serializable private data class AddressProofReply(val proof: String)

internal suspend fun BridgeTransport.addressProof(deviceId: String, challenge: String): String {
    val reply = try {
        request("/v1/auth/address-proof", body = mapOf("deviceId" to deviceId, "challenge" to challenge), responseBytes = 2048)
    } catch (failure: ApiFailure) {
        if (failure.status in setOf(404, 405, 501) || failure.code == "unauthorized") {
            throw ApiFailure(failure.status, FAILURE_ADDRESS_PROOF_UNSUPPORTED, code = "address_proof_unsupported")
        }
        throw failure
    }
    return WireJson.decodeFromString<AddressProofReply>(reply.text).proof
}

internal suspend fun BridgeTransport.refresh(token: String, operationId: String): Session =
    WireJson.decodeFromString(request("/v1/auth/refresh", body = mapOf("refreshToken" to token, "operationId" to operationId)).text)

internal suspend fun BridgeTransport.identity(token: String): Identity =
    WireJson.decodeFromString(request("/v1/session", token).text)

internal suspend fun BridgeTransport.logout(token: String) { request("/v1/auth/logout", token, body = emptyMap()) }

internal suspend fun BridgeTransport.desktopStatus(token: String): DesktopApplicationStatus =
    WireJson.decodeFromString(request("/v1/desktop", token).text)

internal suspend fun BridgeTransport.startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult =
    WireJson.decodeFromString(request("/v1/desktop/start", token, jsonBody = WireJson.encodeToString(request), budget = HttpBudget.Command).text)

internal suspend fun BridgeTransport.computerReachability(): ComputerReachability = try {
    withTimeoutOrNull(5_000) { probeComputer() } ?: ComputerReachability.Unreachable
} catch (error: ApiFailure) {
    if (error.status == 0) ComputerReachability.Unreachable else ComputerReachability.Unverified
}

private suspend fun BridgeTransport.probeComputer(): ComputerReachability {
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

private suspend fun BridgeTransport.reachabilityRequest(route: String) =
    request(route, budget = HttpBudget.Probe, responseBytes = 1024, rawHttpErrors = true)

private fun HttpReply.probeBody() = runCatching { WireJson.parseToJsonElement(text) as? JsonObject }.getOrNull()

internal suspend fun BridgeTransport.sessionStatus(token: String, id: String): SessionStatusPage =
    WireJson.decodeFromString<SessionStatusPage>(request(threadRoute(id) + "/status", token).text).also {
        require(it.schemaVersion == 1 && it.threadId == id && it.limits.size <= 8 &&
            (it.context.usedPercent == null || it.context.usedPercent.isFinite() && it.context.usedPercent in 0.0..100.0)) {
            "Invalid session status from the PC."
        }
        require(it.limits.all { bucket ->
            listOfNotNull(bucket.primary, bucket.secondary).all { window ->
                window.remainingPercent.isFinite() && window.remainingPercent in 0.0..100.0
            }
        }) { "Invalid account usage from the PC." }
    }

@Serializable
private data class WorkingDirectoryResponse(val schemaVersion: Int, val threadId: String, val workingDirectory: String? = null)

internal suspend fun BridgeTransport.workingDirectory(token: String, id: String): String? {
    val response = request(threadRoute(id) + "/working-directory", token, responseBytes = 256 * 1024)
    val result = WireJson.decodeFromString<WorkingDirectoryResponse>(response.text)
    require(result.schemaVersion == 1 && result.threadId == id)
    return result.workingDirectory?.also { path ->
        require(path.isNotBlank() && path.length <= 32767 && path.none { it.isISOControl() })
    }
}
