package dev.codex.mobile

import kotlinx.serialization.Serializable
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

@Serializable data class PushStatus(val configured: Boolean, val hostId: String, val bindingId: String, val active: Boolean, val registeredAt: Long? = null, val lastError: String? = null)
@Serializable data class PushPayload(val v: Int, val kind: String, val threadId: String?, val eventId: String, val serverId: String, val expiresAt: Long,
    val threadTitle: String? = null, val occurredAt: Long? = null, val turnId: String? = null,
    val questionId: String? = null, val targetEventId: String? = null, val accountEpoch: String? = null)

@Serializable internal data class PushFirebaseConfig(
    val applicationId: String,
    val apiKey: String,
    val projectId: String,
    val senderId: String,
) {
    val valid get() = senderId.matches(Regex("[0-9]{1,32}")) &&
        applicationId.matches(Regex("1:$senderId:android:[A-Za-z0-9_-]{1,96}")) &&
        apiKey.matches(Regex("[A-Za-z0-9_-]{20,128}")) &&
        projectId.matches(Regex("[a-z][a-z0-9-]{4,28}[a-z0-9]"))
}

@Serializable internal data class PushClientConfiguration(val firebase: PushFirebaseConfig? = null)

internal data class PushPredictionTap(val eventId: String, val accountEpoch: String?, val expiresAt: Long?)

private val completionEventId = Regex("[a-f0-9]{64}")

internal fun completionPushEventForTap(profileId: String?, pathSegments: List<String>, seen: List<String>): String? {
    if (profileId == null || pathSegments.size != 2 || pathSegments.first() != profileId) return null
    return pathSegments.last().takeIf { completionEventId.matches(it) && it in seen }
}

internal fun completionPushEventId(threadId: String, turnId: String): String =
    sha256("completed:$threadId:$turnId".encodeToByteArray())

internal fun isCompletionPushEvent(eventId: String, threadId: String, turnId: String): Boolean =
    eventId == completionPushEventId(threadId, turnId)

internal sealed interface PushNavigation {
    data object Defer : PushNavigation
    data object Ignore : PushNavigation
    data class Open(val threadId: String) : PushNavigation
    data class Switch(val origin: String, val threadId: String) : PushNavigation
}

internal fun ScreenState.pushNavigation(serverId: String?, deviceId: String?, threadId: String?,
    profileId: String? = null, bindings: List<PushUiBinding> = emptyList()): PushNavigation {
    if (!privateStateRestored) return PushNavigation.Defer
    if (threadId == null || !threadId.matches(Regex("[A-Za-z0-9_-]{1,128}"))) return PushNavigation.Ignore
    val paired = pushUiBinding()
    if (paired != null && paired.serverId == serverId && paired.deviceId == deviceId &&
        (profileId == paired.profileId || profileId == null && savedServers.size <= 1 && serverSelectionGeneration == 0))
        return PushNavigation.Open(threadId)
    if (profileId == null) return PushNavigation.Ignore
    val target = bindings.singleOrNull {
        it.serverUrl != paired?.serverUrl && it.serverId == serverId && it.deviceId == deviceId && it.profileId == profileId
    } ?: return PushNavigation.Ignore
    return PushNavigation.Switch(target.serverUrl, threadId)
}

internal fun decodePush(key: String, bindingId: String, eventId: String, sealed: String, serverId: String, now: Long): PushPayload {
    require(sealed.length in 40..3000 && bindingId.matches(Regex("[a-f0-9]{64}")) && eventId.matches(Regex("[A-Za-z0-9_-]{1,128}")))
    val bytes = Base64.getUrlDecoder().decode(sealed)
    require(bytes.size > 28)
    val cipher = Cipher.getInstance("AES/GCM/NoPadding")
    cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(Base64.getUrlDecoder().decode(key), "AES"), GCMParameterSpec(128, bytes.copyOfRange(0, 12)))
    cipher.updateAAD("codex-mobile-push-v1:$bindingId:$eventId".toByteArray())
    val payload = WireJson.decodeFromString<PushPayload>(cipher.doFinal(bytes.copyOfRange(12, bytes.size)).toString(Charsets.UTF_8))
    require(payload.v == 1 && payload.serverId == serverId && payload.eventId == eventId && payload.kind in setOf("completed", "input", "test", "dismiss"))
    // A fresh server-issued one-hour TTL can appear slightly longer on a phone
    // whose clock is behind. Permit bounded skew, never an already expired event.
    require(payload.expiresAt > now && payload.expiresAt <= now + 3_600_000 + 120_000)
    require(payload.threadId?.matches(Regex("[A-Za-z0-9_-]{1,128}")) == true || payload.kind == "test" && payload.threadId == null)
    require(payload.threadTitle == null || payload.threadTitle.toByteArray(Charsets.UTF_8).size <= 240)
    require(payload.occurredAt == null || payload.occurredAt > 0 && payload.occurredAt <= now + 120_000 && payload.expiresAt - payload.occurredAt in 1..3_600_000)
    require(payload.accountEpoch == null || payload.accountEpoch.length in 1..512 && payload.accountEpoch.none(Char::isISOControl))
    require(payload.turnId == null || payload.turnId.matches(Regex("[A-Za-z0-9_-]{1,128}")))
    require(payload.questionId == null || payload.kind == "input" && payload.turnId != null &&
        payload.questionId.length in 1..512 && payload.questionId.none(Char::isISOControl))
    if (payload.kind == "dismiss") {
        val target = requireNotNull(payload.targetEventId)
        require(target.matches(Regex("[A-Za-z0-9_-]{1,128}")) && payload.eventId == pushDismissEventId(target))
    } else require(payload.targetEventId == null)
    return payload
}

internal fun pushDismissEventId(targetEventId: String): String = sha256("dismiss:$targetEventId".encodeToByteArray())

/** Source metadata first; old outbox events can still identify a cached chat. */
internal fun pushChatTitle(payload: PushPayload, saved: SavedState): String? {
    val id = payload.threadId ?: return null
    val catalogs = listOfNotNull(saved.catalog) + saved.projectCatalogs.values.map { it.page }
    val cached = saved.selectedChatSummary?.takeIf { it.id == id }?.title
        ?: catalogs.asSequence().flatMap { (it.priority + it.recent).asSequence() }.firstOrNull { it.id == id }?.title
    return sequenceOf(payload.threadTitle, cached).filterNotNull()
        .map { it.replace(Regex("[\\p{Cc}\\u202a-\\u202e\\u2066-\\u2069]"), " ").replace(Regex("\\s+"), " ").trim().take(240) }
        .firstOrNull { it.isNotBlank() && it != "Chat" && it != "Untitled chat" }
}
