package dev.codex.mobile

internal suspend fun BridgeTransport.pushClientConfiguration(token: String): PushFirebaseConfig? {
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

internal suspend fun BridgeTransport.pushStatus(token: String): PushStatus = WireJson.decodeFromString(request("/v1/push", token).text)

internal suspend fun BridgeTransport.pushRegister(token: String, fcmToken: String, key: String): PushStatus =
    WireJson.decodeFromString(request("/v1/push/register", token, body = mapOf("token" to fcmToken, "key" to key), budget = HttpBudget.Command).text)

internal suspend fun BridgeTransport.pushConfirm(token: String, bindingId: String, challenge: String): PushStatus =
    WireJson.decodeFromString(request("/v1/push/confirm", token, body = mapOf("bindingId" to bindingId, "challenge" to challenge), budget = HttpBudget.Command).text)

internal suspend fun BridgeTransport.pushAction(token: String, action: String) { require(action in setOf("test", "disable")); request("/v1/push/$action", token, body = emptyMap(), budget = HttpBudget.Command) }

internal suspend fun BridgeTransport.pushReceipt(token: String, receipt: PushReceiptWork) {
    if (request("/v1/push/receipt", token, body = receipt.wireBody()).status != 204)
        throw ApiFailure(400, "Unexpected notification receipt response.")
}
