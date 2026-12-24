package dev.codex.mobile

import android.Manifest
import android.app.Application
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.work.*
import com.google.firebase.FirebaseApp
import com.google.firebase.FirebaseOptions
import com.google.firebase.messaging.FirebaseMessaging
import com.google.firebase.messaging.FirebaseMessagingService
import com.google.firebase.messaging.RemoteMessage
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.decodeFromJsonElement
import java.io.File
import java.security.KeyStore
import java.security.MessageDigest
import java.security.SecureRandom
import java.time.Instant
import java.time.LocalTime
import java.time.ZoneId
import java.util.Base64
import java.util.UUID
import java.util.concurrent.TimeUnit
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

internal const val PUSH_VERIFICATION_WINDOW_MS = 625_000L
internal const val PUSH_LOCAL_POST_MAX_ATTEMPTS = 6
private const val PUSH_PROFILE_EXTRA = "pushProfile"
internal fun retryLocalPushPost(attempt: Int) = attempt in 0 until PUSH_LOCAL_POST_MAX_ATTEMPTS - 1
internal class InvalidPushEvent(cause: Exception) : Exception("Invalid notification event.", cause)
internal class PushStateReadFailure(val intentId: String?, cause: Exception, val profileId: String? = null) :
    Exception("Notification state is temporarily unavailable.", cause)
internal enum class LocalPushFailure { Ignore, Retry, Exhausted }
internal fun localPushFailure(error: Exception?, attempt: Int) = when {
    error is InvalidPushEvent -> LocalPushFailure.Ignore
    retryLocalPushPost(attempt) -> LocalPushFailure.Retry
    else -> LocalPushFailure.Exhausted
}

/** Routing and existing ciphertext only; keys and decrypted chat data stay out of WorkManager. */
internal data class PushPostRetry(val intentId: String?, val bindingId: String, val eventId: String, val sealed: String,
    val profileId: String? = null) {
    fun deliveryData() = mapOf("kind" to "event", "bindingId" to bindingId, "eventId" to eventId, "sealed" to sealed)
    fun workName() = "push-local-post-" + MessageDigest.getInstance("SHA-256")
        .digest("${intentId?.let { "known:$it" } ?: "unknown"}\u0000$bindingId\u0000$eventId\u0000$sealed".toByteArray()).joinToString("") { "%02x".format(it) }
}
internal fun boundedPushRetry(data: Map<String, String>, intentId: String?, profileId: String? = null): PushPostRetry? {
    val binding = data["bindingId"] ?: return null; val event = data["eventId"] ?: return null; val sealed = data["sealed"] ?: return null
    if (data["kind"] != "event" || !binding.matches(Regex("[a-f0-9]{64}")) || !event.matches(Regex("[A-Za-z0-9_-]{1,128}")) || !sealed.matches(Regex("[A-Za-z0-9_-]{40,3000}"))) return null
    return PushPostRetry(intentId, binding, event, sealed, profileId)
}

internal fun readPushChannels(manager: NotificationManager,
    completedId: String = PushChannel.Completed.id, inputId: String = PushChannel.Input.id) = PushChannelState(
    completed = manager.getNotificationChannel(completedId)?.importance != NotificationManager.IMPORTANCE_NONE,
    input = manager.getNotificationChannel(inputId)?.importance != NotificationManager.IMPORTANCE_NONE)

private fun NotificationManager.blockedPushChannelId(category: PushChannel, selectedId: String): String? =
    listOf(category.id, selectedId).firstOrNull { getNotificationChannel(it)?.importance == NotificationManager.IMPORTANCE_NONE }

@Serializable internal data class PushRecord(val enabled: Boolean = false, val serverUrl: String = "", val serverId: String = "", val deviceId: String = "", val key: String = "", val hostId: String = "", val bindingId: String = "", val active: Boolean = false, val seen: List<String> = emptyList(), val error: Boolean = false, val intentId: String = "", val disablePending: Boolean = false, val verificationExpiresAt: Long = 0, val registrationRequired: Boolean = false, val statusUnavailable: Boolean = false, val testError: Boolean = false, val registrationPending: Boolean = false, val deliveryProblem: Boolean = false,
    val receiptHandoffs: List<PushReceiptWork> = emptyList(),
    val firebase: PushFirebaseConfig? = null,
    val firebaseConfigurationChecked: Boolean = false,
    val firebaseConfigurationReadFailed: Boolean = false,
    val lifecycle: PushLifecycleState = PushLifecycleState()) {
    val profileId get() = pushProfileId(serverUrl, serverId, deviceId)

    fun enableFor(binding: PushUiBinding, nextIntent: String, now: Long = System.currentTimeMillis(), newKey: () -> String): PushRecord {
        val same = serverId == binding.serverId && deviceId == binding.deviceId && serverUrl == binding.serverUrl
        if (same && enabled && key.isNotBlank()) return this
        // A previous challenge may have been discarded while delivery was off.
        // A fresh key asks the BFF for a new enrollment even if the FCM token is unchanged.
        return PushRecord(enabled = true, serverUrl = binding.serverUrl, serverId = binding.serverId,
            deviceId = binding.deviceId, key = newKey(), seen = if (same) seen else emptyList(), intentId = nextIntent,
            verificationExpiresAt = now + PUSH_VERIFICATION_WINDOW_MS, registrationPending = true,
            firebase = firebase?.takeIf { same }, firebaseConfigurationChecked = same && firebaseConfigurationChecked,
            lifecycle = if (same) lifecycle else PushLifecycleState())
    }

    fun withFirebase(binding: PushUiBinding, configuration: PushFirebaseConfig?, nextIntent: String, now: Long): PushRecord {
        val current = if (matchesBinding(binding)) this else PushRecord(serverUrl = binding.serverUrl,
            serverId = binding.serverId, deviceId = binding.deviceId)
        val existingConfiguration = current.firebase == configuration &&
            (current.firebaseConfigurationChecked || !current.enabled)
        val migratingRegistration = !current.firebaseConfigurationChecked && configuration != null
        if (existingConfiguration || migratingRegistration) {
            return current.copy(firebase = configuration, firebaseConfigurationChecked = true, firebaseConfigurationReadFailed = false)
        }
        val registering = current.enabled && configuration != null
        return current.copy(firebase = configuration, firebaseConfigurationChecked = true, firebaseConfigurationReadFailed = false,
            hostId = "", bindingId = "", active = false, registrationPending = registering, registrationRequired = false,
            verificationExpiresAt = if (registering) now + PUSH_VERIFICATION_WINDOW_MS else 0L,
            intentId = nextIntent, error = false, statusUnavailable = false, deliveryProblem = false, testError = false,
            receiptHandoffs = emptyList())
    }

    fun matchesBinding(binding: PushUiBinding) = serverUrl == binding.serverUrl && serverId == binding.serverId && deviceId == binding.deviceId

    fun matchesActionTarget(binding: PushUiBinding, expectedIntentId: String?) =
        (this == PushRecord() || matchesBinding(binding)) && (expectedIntentId == null || expectedIntentId == intentId)

    fun readyForTest() = enabled && active && !registrationPending && hostId.isNotBlank() && bindingId.isNotBlank()

    fun matchesConfirmedRegistration(status: PushStatus) =
        readyForTest() && status.active && status.hostId == hostId && status.bindingId == bindingId

    fun needsRegistration(now: Long) = enabled && !active && (error || registrationRequired || verificationExpiresAt > 0 && now >= verificationExpiresAt)

    fun retryFor(binding: PushUiBinding, nextIntent: String, now: Long, newKey: () -> String): PushRecord {
        if (!matchesBinding(binding) || !needsRegistration(now)) return this
        return copy(key = newKey(), hostId = "", bindingId = "", active = false, error = false,
            registrationRequired = false, statusUnavailable = false, testError = false,
            verificationExpiresAt = now + PUSH_VERIFICATION_WINDOW_MS, intentId = nextIntent, disablePending = false, registrationPending = true,
            receiptHandoffs = emptyList())
    }

    fun checkedStatus(status: PushStatus, registering: Boolean = false, confirming: Boolean = false): PushRecord {
        val deliveryProblem = status.lastError in setOf("push_relay_unavailable", "push_outbox_full", "delivery_uncertain")
        // The server may still have the previous key while an explicit retry
        // has not reached it. A GET cannot acknowledge this new local key.
        if (status.active && registrationPending && !registering && !confirming) return copy(statusUnavailable = false, deliveryProblem = deliveryProblem)
        if (status.active && !registering && !confirming && (hostId != status.hostId || bindingId != status.bindingId))
            return copy(active = false, registrationRequired = true, statusUnavailable = false, deliveryProblem = deliveryProblem)
        if (status.active) return copy(active = true, error = false, registrationRequired = false,
            statusUnavailable = false, verificationExpiresAt = 0, registrationPending = false, hostId = status.hostId, bindingId = status.bindingId, deliveryProblem = deliveryProblem)
        // registeredAt precedes the bounded relay call. Keep its complete
        // ten-minute challenge window plus the 25-second PC HTTP allowance.
        val until = status.registeredAt?.let { it + PUSH_VERIFICATION_WINDOW_MS } ?: verificationExpiresAt
        return copy(active = false, registrationRequired = !registering && (registrationRequired || active || until == 0L),
            statusUnavailable = false, verificationExpiresAt = until, registrationPending = if (registering) false else registrationPending,
            hostId = if (registering) status.hostId else hostId, bindingId = if (registering) status.bindingId else bindingId, deliveryProblem = deliveryProblem)
    }

    fun matchesIntent(other: PushRecord) =
        intentId == other.intentId && enabled == other.enabled && key == other.key &&
            serverUrl == other.serverUrl && serverId == other.serverId && deviceId == other.deviceId

    fun resolveAction(action: String): String? = when (action) {
        "register", "disable" -> when {
            enabled -> "register"
            disablePending || (action == "disable" && intentId.isEmpty()) -> "disable"
            else -> null
        }
        "confirm", "test", "status" -> action.takeIf { enabled }
        else -> null
    }
}

@Serializable internal data class PushRecords(val records: Map<String, PushRecord> = emptyMap()) {
    fun record(profileId: String) = records[profileId] ?: PushRecord()

    fun withRecord(profileId: String, value: PushRecord): PushRecords {
        if (value == PushRecord()) return copy(records = records - profileId)
        require(value.profileId == profileId)
        return copy(records = records + (profileId to value))
    }
}

/** The public FCM Android registration API uses the default Firebase app. */
internal fun selectedPushFirebase(records: Collection<PushRecord>, running: PushFirebaseConfig? = null): PushFirebaseConfig? {
    val eligible = records.filter { it.enabled && it.firebase?.valid == true }
    return eligible.firstOrNull { it.firebase == running }?.firebase
        ?: eligible.sortedWith(compareByDescending<PushRecord> { it.active }.thenBy { it.profileId }).firstOrNull()?.firebase
}

internal fun decodePushRecords(plaintext: String): PushRecords {
    val payload = WireJson.parseToJsonElement(plaintext) as JsonObject
    if ("records" in payload) return WireJson.decodeFromJsonElement(payload)
    val legacy = WireJson.decodeFromJsonElement<PushRecord>(payload)
    if (legacy.serverUrl.isEmpty() || legacy.serverId.isEmpty() || legacy.deviceId.isEmpty()) return PushRecords()
    return PushRecords().withRecord(legacy.profileId, legacy)
}

internal fun SavedState.savedPushActionBinding(target: PushUiBinding): PushUiBinding? =
    pushUiBindings().singleOrNull {
        it.serverUrl == target.serverUrl && it.serverId == target.serverId && it.deviceId == target.deviceId
    }

/** Separate encrypted storage keeps Push work independent of chat state writes. */
internal object PushStore {
    private const val maxBytes = 2 * 1024 * 1024
    private fun file(context: Context) = AtomicPrivateFile(File(context.noBackupFilesDir, "push-v1.bin"))
    private fun key(): SecretKey {
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getKey("codex-mobile-push-v1", null) as? SecretKey)?.let { return it }
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
            init(KeyGenParameterSpec.Builder("codex-mobile-push-v1", KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT).setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).setKeySize(256).build())
        }.generateKey()
    }
    private fun readAll(context: Context): PushRecords {
        val input = file(context).openRead() ?: return PushRecords()
        val bytes = input.use {
            require(it.channel.size() in 29L..maxBytes.toLong())
            it.readBytes()
        }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding"); cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, bytes.copyOfRange(0, 12)))
        return decodePushRecords(cipher.doFinal(bytes.copyOfRange(12, bytes.size)).toString(Charsets.UTF_8))
    }
    @Synchronized fun read(context: Context, profileId: String?) = if (profileId == null) PushRecord() else readAll(context).record(profileId)
    @Synchronized fun readRecords(context: Context): PushRecords = readAll(context)

    @Synchronized fun update(context: Context, profileId: String, change: (PushRecord) -> PushRecord): PushRecord {
        val records = readAll(context)
        val previous = records.record(profileId)
        val value = change(previous)
        if (value == previous) return value
        val file = file(context)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding"); cipher.init(Cipher.ENCRYPT_MODE, key())
        val bytes = cipher.iv + cipher.doFinal(WireJson.encodeToString(records.withRecord(profileId, value)).toByteArray())
        require(bytes.size <= maxBytes)
        file.write(bytes)
        PushRuntime.changes.value += 1
        return value
    }
}

class MobileApplication : Application() {
    internal val graph by lazy { MobileGraph(this) }
    override fun onCreate() { super.onCreate(); PushRuntime.start(this) }
}

internal object PushRuntime {
    val changes = MutableStateFlow(0)
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val intentLock = Mutex()
    internal val workLock = Mutex()
    // Main-scope, per-profile event-triggered rechecks. Android's notification
    // manager can expose a newly posted/canceled notification asynchronously.
    private val noticeSweeps = mutableMapOf<String, Boolean>()
    fun start(context: Context) = connectionsChanged(context)

    fun connectionsChanged(context: Context, tokenChanged: Boolean = false) = scope.launch {
        var enabled = emptySet<String>()
        updateIntent {
            val saved = EncryptedStore(context).load()
            val profiles = saved.pushUiBindings()
            val records = savedRecords(context, profiles)
            enabled = records.filter { it.enabled }.mapTo(mutableSetOf()) { it.profileId }
            refreshFirebaseAndNotices(context, records)
            (listOf(saved) + saved.inactiveServers).forEach { profile ->
                val binding = profile.pushUiBinding() ?: return@forEach
                val record = records.firstOrNull { it.matchesBinding(binding) && it.enabled } ?: return@forEach
                clearResolvedNotices(context, record, profile.session?.accountEpoch)
                scheduleResolvedNoticeSweep(context, record.profileId)
            }
            for (profile in profiles) {
                val record = records.firstOrNull { it.matchesBinding(profile) }
                if (record?.enabled == true || record?.disablePending == true) {
                    schedule(context, profile.profileId, append = tokenChanged, intentId = record.intentId)
                } else if (record?.firebaseConfigurationChecked != true) {
                    schedule(context, profile.profileId, "discover")
                }
            }
        }
        for (profileId in enabled) enqueuePushReceipts(context.applicationContext, profileId)
    }

    fun forget(context: Context, binding: PushUiBinding) = scope.launch {
        updateIntent {
            PushStore.update(context, binding.profileId) { PushRecord() }
            refreshFirebaseAndNotices(context)
        }
    }

    private fun clearRetiredNotices(context: Context, enabled: Set<String>) {
        val manager = context.getSystemService(NotificationManager::class.java)
        manager.activeNotifications.forEach { notice ->
            if (PushChannel.entries.none { it.owns(notice.notification.channelId) }) return@forEach
            val owner = notice.notification.extras.getString(PUSH_PROFILE_EXTRA)
            if (owner == null || owner !in enabled) manager.cancel(notice.tag, notice.id)
        }
    }

    private fun clearResolvedNotices(context: Context, record: PushRecord, accountEpoch: String?) {
        if (accountEpoch == null) return
        val manager = context.getSystemService(NotificationManager::class.java)
        val resolved = manager.activeNotifications.mapNotNull { notice ->
            if (notice.tag != record.profileId || PushChannel.entries.none { it.owns(notice.notification.channelId) }) return@mapNotNull null
            val extras = notice.notification.extras
            if (extras.getString(PUSH_PROFILE_EXTRA) != record.profileId) return@mapNotNull null
            val identity = PushNoticeIdentity.readFrom(extras)
            val retired = if (identity != null) {
                identity.accountEpoch != accountEpoch || record.lifecycle.isRetired(identity)
            } else {
                // Pre-upgrade completion notices lack the full extras. A
                // uniquely matched previously posted completion hash suffices.
                record.lifecycle.accountEpoch == accountEpoch && PushChannel.Completed.owns(notice.notification.channelId) &&
                    record.seen.singleOrNull { it.hashCode() == notice.id }?.let { event ->
                        record.lifecycle.viewedCompletions.any { it.eventId == event }
                    } == true
            }
            if (retired) notice to identity else null
        }
        val exact = resolved.mapNotNull { (_, identity) -> identity?.takeIf { it.accountEpoch == accountEpoch } }
        if (exact.isNotEmpty()) {
            // Retain exact event tombstones as well as read evidence before
            // canceling active notices. Later question snapshots cannot undo
            // the already established retirement of this actual event.
            val latest = PushStore.update(context, record.profileId) { value ->
                if (!value.matchesIntent(record) || value.bindingId != record.bindingId) value
                else value.copy(lifecycle = exact.fold(value.lifecycle.forAccount(accountEpoch)) { lifecycle, identity ->
                    lifecycle.dismiss(identity.threadId, identity.eventId)
                })
            }
            if (!latest.matchesIntent(record) || latest.bindingId != record.bindingId) return
        }
        resolved.forEach { (notice, _) -> manager.cancel(notice.tag, notice.id) }
    }

    private fun scheduleResolvedNoticeSweep(context: Context, profileId: String) = scope.launch {
        if (profileId in noticeSweeps) { noticeSweeps[profileId] = true; return@launch }
        val app = context.applicationContext
        try {
            do {
                noticeSweeps[profileId] = false
                for (wait in listOf(250L, 1750L)) {
                    delay(wait)
                    updateIntent {
                        val saved = EncryptedStore(app).load()
                        val profile = (listOf(saved) + saved.inactiveServers).singleOrNull { it.pushUiBinding()?.profileId == profileId }
                            ?: return@updateIntent
                        val binding = requireNotNull(profile.pushUiBinding())
                        val latest = PushStore.read(app, profileId)
                        if (latest.enabled && latest.matchesBinding(binding)) clearResolvedNotices(app, latest, profile.session?.accountEpoch)
                    }
                }
            } while (noticeSweeps[profileId] == true)
        } finally { noticeSweeps.remove(profileId) }
    }

    fun historyViewed(context: Context, binding: PushUiBinding, accountEpoch: String?, page: HistoryPage) =
        updateLifecycle(context, binding, accountEpoch) { it.historyViewed(page) }

    fun messageAccepted(context: Context, binding: PushUiBinding, accountEpoch: String?, threadId: String, completedTurnIds: List<String>) =
        updateLifecycle(context, binding, accountEpoch) { it.messageAccepted(threadId, completedTurnIds) }

    fun questionsObserved(context: Context, binding: PushUiBinding, accountEpoch: String?, page: QuestionPage) =
        updateLifecycle(context, binding, accountEpoch) { it.questionsObserved(page) }

    fun questionAnswered(context: Context, binding: PushUiBinding, accountEpoch: String?, threadId: String, questionId: String, turnId: String) =
        updateLifecycle(context, binding, accountEpoch) { it.questionAnswered(threadId, questionId, turnId) }

    private fun updateLifecycle(context: Context, binding: PushUiBinding, accountEpoch: String?, change: (PushLifecycleState) -> PushLifecycleState) = scope.launch {
        if (accountEpoch == null) return@launch
        val app = context.applicationContext
        updateIntent {
            val saved = EncryptedStore(app).load()
            if ((listOf(saved) + saved.inactiveServers).none { it.pushUiBinding()?.profileId == binding.profileId &&
                    it.session?.accountEpoch == accountEpoch }) return@updateIntent
            var changed = false
            val record = PushStore.update(app, binding.profileId) { latest ->
                if (!latest.enabled || !latest.matchesBinding(binding)) latest
                else latest.copy(lifecycle = change(latest.lifecycle.forAccount(accountEpoch))).also { changed = it != latest }
            }
            if (record.enabled) {
                clearResolvedNotices(app, record, accountEpoch)
                if (changed) scheduleResolvedNoticeSweep(app, record.profileId)
            }
        }
    }

    private fun savedRecords(context: Context, profiles: List<PushUiBinding>): List<PushRecord> {
        val records = PushStore.readRecords(context)
        return profiles.mapNotNull { binding ->
            records.records[binding.profileId]?.takeIf { it.matchesBinding(binding) }
        }
    }

    private suspend fun refreshFirebaseAndNotices(context: Context) =
        refreshFirebaseAndNotices(context, savedRecords(context, EncryptedStore(context).load().pushUiBindings()))

    private fun refreshFirebaseAndNotices(context: Context, records: List<PushRecord>): FirebaseMessaging? {
        val enabled = records.filter { it.enabled && (!it.firebaseConfigurationChecked || it.firebase != null) }
            .mapTo(mutableSetOf()) { it.profileId }
        clearRetiredNotices(context, enabled)
        return configureFirebase(context, selectedPushFirebase(records, currentFirebaseConfiguration(context)))
    }

    private suspend fun updateIntent(block: suspend () -> Unit) {
        intentLock.withLock {
            withContext(Dispatchers.IO) {
                try {
                    block()
                } catch (error: kotlinx.coroutines.CancellationException) {
                    throw error
                } catch (error: Exception) {
                    android.util.Log.w("PushRuntime", "Could not update notification settings")
                }
            }
        }
    }
    internal fun currentFirebaseConfiguration(context: Context): PushFirebaseConfig? =
        defaultFirebase(context)?.options?.let { options ->
            PushFirebaseConfig(options.applicationId, options.apiKey.orEmpty(), options.projectId.orEmpty(), options.gcmSenderId.orEmpty())
        }

    private fun defaultFirebase(context: Context) = FirebaseApp.getApps(context).firstOrNull { it.name == FirebaseApp.DEFAULT_APP_NAME }

    private fun configureFirebase(context: Context, configuration: PushFirebaseConfig?): FirebaseMessaging? {
        val app = defaultFirebase(context)
        val current = currentFirebaseConfiguration(context)
        if (app != null && configuration != current) {
            FirebaseMessaging.getInstance().isAutoInitEnabled = false
            if (configuration != null) app.delete()
        }
        if (configuration == null) return null
        if (configuration != current) {
            FirebaseApp.initializeApp(context, FirebaseOptions.Builder().setApplicationId(configuration.applicationId)
                .setApiKey(configuration.apiKey).setGcmSenderId(configuration.senderId).setProjectId(configuration.projectId).build())
        }
        return FirebaseMessaging.getInstance().also { if (!it.isAutoInitEnabled) it.isAutoInitEnabled = true }
    }
    fun permitted(context: Context) = (Build.VERSION.SDK_INT < 33 || ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED) && NotificationManagerCompat.from(context).areNotificationsEnabled()
    private fun settings(context: Context) = context.getSharedPreferences("push-display", Context.MODE_PRIVATE)

    fun vibration(context: Context): PushVibration {
        val key = settings(context).getString("vibration", null)
        return PushVibration.entries.firstOrNull { it.key == key } ?: PushVibration.System
    }

    fun setVibration(context: Context, vibration: PushVibration) {
        settings(context).edit().putString("vibration", vibration.key).apply()
    }

    fun quietHours(context: Context): PushQuietHours {
        val saved = settings(context).all
        val defaults = PushQuietHours()
        val start = readQuietHour(saved["quiet-hours-start"], defaults.start)
        val end = readQuietHour(saved["quiet-hours-end"], defaults.end)
        return PushQuietHours(saved["quiet-hours-enabled"] == true && start != end, start, end)
    }

    private fun readQuietHour(saved: Any?, default: LocalTime): LocalTime {
        if (saved !is String) return default
        return runCatching { LocalTime.parse(saved) }.getOrDefault(default)
    }

    fun setQuietHours(context: Context, hours: PushQuietHours) {
        require(!hours.enabled || hours.start != hours.end)
        settings(context).edit().putBoolean("quiet-hours-enabled", hours.enabled)
            .putString("quiet-hours-start", hours.start.toString())
            .putString("quiet-hours-end", hours.end.toString()).apply()
    }

    fun channelState(context: Context, vibration: PushVibration = vibration(context)): PushChannelState {
        val manager = context.getSystemService(NotificationManager::class.java)
        val legacy = readPushChannels(manager)
        val selected = readPushChannels(manager, PushChannel.Completed.channelId(vibration), PushChannel.Input.channelId(vibration))
        val enabled = PushChannelState(legacy.completed && selected.completed, legacy.input && selected.input)
        if (vibration == PushVibration.Silent) return enabled
        val quiet = (PushChannel.entries - enabled.blocked.toSet()).filter { category ->
            val channel = manager.getNotificationChannel(category.channelId(vibration))
            if (channel != null) channel.importance < NotificationManager.IMPORTANCE_DEFAULT || !channel.shouldVibrate()
            else manager.getNotificationChannel(category.id)?.let { it.importance < NotificationManager.IMPORTANCE_DEFAULT } == true
        }
        return enabled.copy(quiet = quiet)
    }

    fun channelSettingsId(context: Context, category: PushChannel, vibration: PushVibration): String {
        val id = category.channelId(vibration)
        val manager = context.getSystemService(NotificationManager::class.java)
        manager.blockedPushChannelId(category, id)?.let { return it }
        channels(context, vibration)
        return id
    }

    private fun postNotice(context: Context, id: Int, notice: Notification) {
        if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            throw SecurityException("Notification permission is not granted.")
        val profileId = requireNotNull(notice.extras.getString(PUSH_PROFILE_EXTRA))
        NotificationManagerCompat.from(context).notify(profileId, id, notice)
    }
    fun channels(context: Context, vibration: PushVibration = vibration(context)) {
        val manager = context.getSystemService(NotificationManager::class.java)
        val missing = PushChannel.entries.mapNotNull { category ->
            val id = category.channelId(vibration)
            if (manager.getNotificationChannel(id) != null) return@mapNotNull null
            val legacy = manager.getNotificationChannel(category.id)
            val importance = legacy?.importance?.takeUnless { it == NotificationManager.IMPORTANCE_NONE }
                ?: if (category == PushChannel.Input) NotificationManager.IMPORTANCE_HIGH else NotificationManager.IMPORTANCE_DEFAULT
            val title = context.getString(R.string.push_vibration_channel, context.getString(category.label), context.getString(vibration.label))
            NotificationChannel(id, title, importance).apply {
                if (legacy != null) {
                    setSound(legacy.sound, legacy.audioAttributes)
                    setShowBadge(legacy.canShowBadge())
                    enableLights(legacy.shouldShowLights())
                    lightColor = legacy.lightColor
                }
                when (vibration) {
                    PushVibration.System -> enableVibration(true)
                    PushVibration.Short -> vibrationPattern = longArrayOf(0, 150)
                    PushVibration.Double -> vibrationPattern = longArrayOf(0, 120, 100, 120)
                    PushVibration.Long -> vibrationPattern = longArrayOf(0, 700)
                    PushVibration.Silent -> setSound(null, audioAttributes)
                }
            }
        }
        if (missing.isNotEmpty()) manager.createNotificationChannels(missing)
    }
    fun schedule(context: Context, profileId: String, action: String = "register", bindingId: String = "", challenge: String = "", append: Boolean = false, intentId: String? = null) {
        val request = OneTimeWorkRequestBuilder<PushRegistrationWorker>().setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
            .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, 30, TimeUnit.SECONDS)
            .setInputData(workDataOf("profile" to profileId, "action" to action, "binding" to bindingId, "challenge" to challenge, "intent" to intentId)).build()
        WorkManager.getInstance(context).enqueueUniqueWork("push-$action-$profileId", if (append || action == "confirm") ExistingWorkPolicy.APPEND_OR_REPLACE else ExistingWorkPolicy.KEEP, request)
    }
    fun enable(context: Context, state: ScreenState) {
        state.pushUiBinding()?.let { enable(context, it) }
    }

    private suspend fun savedActionBinding(context: Context, target: PushUiBinding) =
        EncryptedStore(context).load().savedPushActionBinding(target)

    private fun changeIntent(context: Context, binding: PushUiBinding, expectedIntentId: String?,
        change: (PushRecord) -> PushRecord): PushRecord? {
        var admitted: PushRecord? = null
        PushStore.update(context, binding.profileId) { current ->
            if (!current.matchesActionTarget(binding, expectedIntentId)) current
            else change(current).also { admitted = it }
        }
        return admitted
    }

    fun enable(context: Context, binding: PushUiBinding, expectedIntentId: String? = null) = scope.launch {
        updateIntent {
            if (!permitted(context)) return@updateIntent
            val saved = savedActionBinding(context, binding) ?: return@updateIntent
            val configuration = PushStore.read(context, saved.profileId).firebase?.takeIf { it.valid } ?: return@updateIntent
            val current = selectedPushFirebase(savedRecords(context, EncryptedStore(context).load().pushUiBindings()),
                currentFirebaseConfiguration(context))
            if (current != null && current != configuration) return@updateIntent
            val record = changeIntent(context, saved, expectedIntentId) { old ->
                old.enableFor(saved, UUID.randomUUID().toString()) {
                    Base64.getUrlEncoder().withoutPadding().encodeToString(ByteArray(32).also { SecureRandom().nextBytes(it) })
                }
            } ?: return@updateIntent
            channels(context)
            refreshFirebaseAndNotices(context)
            schedule(context, saved.profileId, append = true, intentId = record.intentId)
        }
    }
    fun retry(context: Context, binding: PushUiBinding, expectedIntentId: String? = null) = scope.launch {
        updateIntent {
            if (!permitted(context)) return@updateIntent
            val saved = savedActionBinding(context, binding) ?: return@updateIntent
            if (PushStore.read(context, saved.profileId).firebase?.valid != true) return@updateIntent
            val nextIntent = UUID.randomUUID().toString()
            val updated = changeIntent(context, saved, expectedIntentId) { old ->
                old.retryFor(saved, nextIntent, System.currentTimeMillis()) {
                    Base64.getUrlEncoder().withoutPadding().encodeToString(ByteArray(32).also { SecureRandom().nextBytes(it) })
                }
            } ?: return@updateIntent
            if (updated.intentId == nextIntent) schedule(context, saved.profileId, append = true, intentId = nextIntent)
        }
    }
    fun disable(context: Context, binding: PushUiBinding, expectedIntentId: String? = null) = scope.launch {
        updateIntent {
            val saved = savedActionBinding(context, binding) ?: return@updateIntent
            val record = changeIntent(context, saved, expectedIntentId) {
                if (!it.enabled) it else it.copy(enabled = false, active = false, intentId = UUID.randomUUID().toString(),
                    disablePending = true, receiptHandoffs = emptyList())
            } ?: return@updateIntent
            refreshFirebaseAndNotices(context)
            if (record.disablePending) schedule(context, saved.profileId, append = true, intentId = record.intentId)
        }
    }

    fun sendTest(context: Context, binding: PushUiBinding, expectedIntentId: String) = scope.launch {
        updateIntent {
            if (!canPostTest(context)) return@updateIntent
            val saved = savedActionBinding(context, binding) ?: return@updateIntent
            val record = PushStore.read(context, saved.profileId)
            if (record.firebase?.valid == true && record.matchesActionTarget(saved, expectedIntentId) && record.readyForTest())
                schedule(context, saved.profileId, "test", intentId = record.intentId)
        }
    }

    fun canPostTest(context: Context) = permitted(context) && channelState(context).completed
    suspend fun received(context: Context, data: Map<String, String>,
        post: (Int, Notification) -> Unit = { id, notice -> postNotice(context, id, notice) },
        defer: (PushPostRetry) -> Unit = { scheduleLocalPost(context, it) },
        read: (suspend (Context) -> PushRecord)? = null,
        canPost: (Context) -> Boolean = ::permitted,
        now: () -> Long = System::currentTimeMillis,
        handoff: (suspend (List<PushReceiptWork>) -> Boolean)? = null) {
        val receipts = mutableListOf<PushReceiptWork>()
        var profileId: String? = null
        val retry = try {
            intentLock.withLock {
                if (data["bindingId"].isNullOrEmpty()) return@withLock null
                val saved = readSaved(context)
                val (profile, record) = deliveryTarget(context, saved, data["bindingId"], read) ?: return@withLock null
                profileId = record.profileId
                receiveCurrent(context, profile, record, data, post, read, canPost, now, receipts)
            }
        } catch (error: PushStateReadFailure) {
            // Only events can be retained for validation after the state recovers.
            if (data["kind"] != "event") throw error
            boundedPushRetry(data, error.intentId, error.profileId) ?: throw InvalidPushEvent(IllegalArgumentException("Invalid notification envelope."))
        } finally {
            // Wait only for the WorkManager transaction, outside the intent lock.
            if (receipts.isNotEmpty()) {
                if (handoff != null) handoff(receipts)
                else enqueuePushReceipts(context.applicationContext, requireNotNull(profileId), receipts)
            }
        }
        if (retry != null) defer(retry)
    }

    fun scheduleLocalPost(context: Context, retry: PushPostRetry) {
        val request = OneTimeWorkRequestBuilder<PushLocalPostWorker>()
            .setInitialDelay(5, TimeUnit.SECONDS).setBackoffCriteria(BackoffPolicy.EXPONENTIAL, 30, TimeUnit.SECONDS)
            .setInputData(workDataOf("intent" to retry.intentId, "bindingId" to retry.bindingId, "eventId" to retry.eventId,
                "sealed" to retry.sealed, "profile" to retry.profileId)).build()
        // Wait for durable DB admission only, never for worker execution. This
        // method is called on the FCM/worker IO path after intentLock is released.
        WorkManager.getInstance(context).enqueueUniqueWork(retry.workName(), ExistingWorkPolicy.KEEP, request).result.get(10, TimeUnit.SECONDS)
    }

    suspend fun retryNotification(context: Context, retry: PushPostRetry,
        read: (suspend (Context) -> PushRecord)? = null,
        post: (Int, Notification) -> Unit = { id, notice -> postNotice(context, id, notice) }): Boolean {
        val receipts = mutableListOf<PushReceiptWork>()
        var profileId: String? = null
        var admitted = true
        val complete = try {
            intentLock.withLock {
                val saved = readSaved(context)
                val (profile, record) = deliveryTarget(context, saved, retry.bindingId, read) ?: return@withLock true
                if (retry.profileId != null && retry.profileId != record.profileId ||
                    retry.intentId != null && retry.intentId != record.intentId) return@withLock true
                profileId = record.profileId
                receiveCurrent(context, profile, record, retry.deliveryData(), post, read, ::permitted, System::currentTimeMillis, receipts) == null
            }
        } finally {
            if (receipts.isNotEmpty()) admitted = enqueuePushReceipts(context.applicationContext, requireNotNull(profileId), receipts)
        }
        return complete && admitted
    }

    private suspend fun readSaved(context: Context): SavedState {
        return try {
            EncryptedStore(context).load()
        } catch (error: kotlinx.coroutines.CancellationException) {
            throw error
        } catch (error: Exception) {
            throw PushStateReadFailure(null, error)
        }
    }

    private suspend fun readRecord(context: Context, profileId: String,
        read: (suspend (Context) -> PushRecord)?, intentId: String? = null): PushRecord {
        return try {
            read?.invoke(context) ?: PushStore.read(context, profileId)
        } catch (error: kotlinx.coroutines.CancellationException) {
            throw error
        } catch (error: Exception) {
            throw PushStateReadFailure(intentId, error, profileId)
        }
    }

    private suspend fun deliveryTarget(context: Context, saved: SavedState, bindingId: String?,
        read: (suspend (Context) -> PushRecord)?): Pair<SavedState, PushRecord>? {
        val records = if (read != null) null else try {
            PushStore.readRecords(context)
        } catch (error: Exception) {
            throw PushStateReadFailure(null, error)
        }
        // Trust a relay binding only inside a currently saved, enabled local pairing.
        // A binding that identifies more than one profile cannot choose a destination.
        return (listOf(saved) + saved.inactiveServers).mapNotNull { profile ->
            val binding = profile.pushUiBinding() ?: return@mapNotNull null
            val record = records?.record(binding.profileId) ?: readRecord(context, binding.profileId, read)
            if (record.enabled && (!record.firebaseConfigurationChecked || record.firebase != null) &&
                record.bindingId == bindingId && record.matchesBinding(binding)) profile to record else null
        }.singleOrNull()
    }

    private suspend fun receiveCurrent(context: Context, saved: SavedState, record: PushRecord,
        data: Map<String, String>, post: (Int, Notification) -> Unit, read: (suspend (Context) -> PushRecord)?,
        canPost: (Context) -> Boolean, now: () -> Long, receipts: MutableList<PushReceiptWork>): PushPostRetry? {
        val profileId = record.profileId
        if (data["kind"] == "enrollment") {
            if (data["hostId"] == record.hostId && data["challenge"]?.matches(Regex("[A-Za-z0-9_-]{43}")) == true)
                schedule(context, profileId, "confirm", record.bindingId, data.getValue("challenge"), intentId = record.intentId)
            return null
        }
        if (data["kind"] != "event") return null
        // Pairing, expiry and authentication errors remain outside the local
        // post retry boundary. Every queued attempt must decrypt and validate anew.
        val payload = try {
            decodePush(record.key, record.bindingId, data["eventId"].orEmpty(), data["sealed"].orEmpty(), record.serverId, now())
        } catch (error: kotlinx.coroutines.CancellationException) {
            throw error
        } catch (error: Exception) {
            throw InvalidPushEvent(error)
        }
        val current = readRecord(context, profileId, read, record.intentId)
        if (!current.matchesIntent(record) || current.bindingId != record.bindingId) return null
        val accountEpoch = saved.session?.accountEpoch ?: return null
        if (payload.accountEpoch != null && payload.accountEpoch != accountEpoch) return null
        val received = PushReceiptWork(record.intentId, record.bindingId, payload.eventId,
            pushSealedDigest(data.getValue("sealed")), payload.expiresAt, PushReceiptStage.Received).takeIf { it.valid() }
        if (received != null) {
            receipts += received
            try { PushStore.update(context, profileId) { it.withReceiptHandoffs(receipts) } }
            catch (_: Exception) { android.util.Log.w("PushRuntime", "Could not retain notification receipt handoff") }
        }
        suspend fun accountCurrent(): Boolean {
            val currentSaved = readSaved(context)
            return (listOf(currentSaved) + currentSaved.inactiveServers).any { profile ->
                profile.pushUiBinding()?.let(record::matchesBinding) == true && profile.session?.accountEpoch == accountEpoch
            }
        }
        val identity = payload.noticeIdentity(accountEpoch)
        try {
            if (payload.kind == "dismiss" || identity?.let(current.lifecycle::isRetired) == true) {
                // A control must settle even if the notification channel or
                // global posting permission is currently disabled. Persist
                // first so a delayed original or a crash cannot undo it.
                if (!accountCurrent() || now() >= payload.expiresAt) return null
                val target = payload.targetEventId ?: payload.eventId
                val latest = PushStore.update(context, profileId) { value ->
                    if (!value.matchesIntent(record) || value.bindingId != record.bindingId) value
                    else value.copy(lifecycle = value.lifecycle.forAccount(accountEpoch).dismiss(requireNotNull(payload.threadId), target))
                }
                if (latest.matchesIntent(record) && latest.bindingId == record.bindingId) {
                    clearResolvedNotices(context, latest, accountEpoch)
                    scheduleResolvedNoticeSweep(context, profileId)
                }
                return null
            }
            if (payload.eventId in current.seen || !canPost(context)) return null
            val category = if (payload.kind == "input") PushChannel.Input else PushChannel.Completed
            val vibration = vibration(context)
            val channelId = category.channelId(vibration)
            val manager = context.getSystemService(NotificationManager::class.java)
            if (manager.blockedPushChannelId(category, channelId) != null) return null
            channels(context, vibration)
            if (!canPost(context) || manager.getNotificationChannel(channelId) == null ||
                manager.blockedPushChannelId(category, channelId) != null) return null
            if (!accountCurrent()) return null
            val latest = readRecord(context, profileId, read, record.intentId)
            if (!latest.matchesIntent(record) || latest.bindingId != record.bindingId || payload.eventId in latest.seen ||
                identity?.let(latest.lifecycle::isRetired) == true) return null
            val postingTime = now()
            if (postingTime >= payload.expiresAt) return null
            val localTime = Instant.ofEpochMilli(postingTime).atZone(ZoneId.systemDefault()).toLocalTime()
            val silent = quietHours(context).isQuietAt(localTime)
            val notice = notification(context, payload, record, saved, channelId, silent)
            post(payload.eventId.hashCode(), notice)
            // Android accepted the post call. Visibility and dismissal are unobserved.
            if (received != null) receipts += received.copy(stage = PushReceiptStage.Posted)
            // A failed build/post never consumes the event. Reposting after a receipt
            // write failure uses the same ID and Android's only-alert-once hint.
            PushStore.update(context, profileId) { latest ->
                if (!latest.matchesIntent(record) || latest.bindingId != record.bindingId || payload.eventId in latest.seen) latest
                else latest.copy(seen = (latest.seen + payload.eventId).takeLast(256)).withReceiptHandoffs(receipts)
            }
            return null
        } catch (error: kotlinx.coroutines.CancellationException) {
            throw error
        } catch (_: Exception) {
            android.util.Log.w("PushRuntime", "Notification post deferred")
            return PushPostRetry(record.intentId, record.bindingId, payload.eventId, data.getValue("sealed"), profileId)
        }
    }

    private fun notification(context: Context, payload: PushPayload, record: PushRecord, saved: SavedState,
        channelId: String, silent: Boolean): Notification {
        val reason = context.getString(when (payload.kind) { "input" -> R.string.push_input; "test" -> R.string.push_test; else -> R.string.push_completed })
        val title = if (payload.threadId == null) reason else pushChatTitle(payload, saved)
            ?: context.getString(R.string.push_chat_fallback, payload.threadId.takeLast(8))
        val intent = Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            .setData(android.net.Uri.parse("codex-mobile-push://event/${record.profileId}/${payload.eventId}"))
            .putExtra("pushServer", record.serverId).putExtra("pushThread", payload.threadId).putExtra("pushDevice", record.deviceId)
            .putExtra(PUSH_PROFILE_EXTRA, record.profileId)
            .putExtra("pushKind", payload.kind)
            .putExtra("pushAccountEpoch", saved.session?.accountEpoch)
            .putExtra("pushExpiresAt", payload.expiresAt)
        val pending = PendingIntent.getActivity(context, payload.eventId.hashCode(), intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        return NotificationCompat.Builder(context, channelId)
            .setSmallIcon(R.drawable.ic_notification).setContentTitle(title).setSubText(saved.serverName ?: record.serverUrl)
            .setContentText(if (payload.threadId == null) context.getString(R.string.push_open_chat) else reason)
            .setStyle(NotificationCompat.BigTextStyle().setBigContentTitle(title).bigText(if (payload.threadId == null) context.getString(R.string.push_open_chat) else reason))
            .setWhen(payload.occurredAt ?: payload.expiresAt - 3_600_000).setShowWhen(true)
            .addExtras(android.os.Bundle().apply {
                putString(PUSH_PROFILE_EXTRA, record.profileId)
                payload.noticeIdentity(saved.session?.accountEpoch)?.writeTo(this)
            })
            .setContentIntent(pending).setAutoCancel(payload.kind == "test").setOnlyAlertOnce(true).setSilent(silent)
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE).build()
    }

    suspend fun recordClientConfiguration(context: Context, binding: PushUiBinding, configuration: PushFirebaseConfig?): PushRecord =
        intentLock.withLock {
            if (savedActionBinding(context, binding) == null) throw PushAuthorityChanged()
            val record = PushStore.update(context, binding.profileId) {
                it.withFirebase(binding, configuration, UUID.randomUUID().toString(), System.currentTimeMillis())
            }
            refreshFirebaseAndNotices(context)
            record
        }

    suspend fun reportClientConfigurationReadFailure(context: Context, binding: PushUiBinding) = intentLock.withLock {
        if (savedActionBinding(context, binding) == null) return@withLock
        PushStore.update(context, binding.profileId) {
            val current = if (it.matchesBinding(binding)) it else
                PushRecord(serverUrl = binding.serverUrl, serverId = binding.serverId, deviceId = binding.deviceId)
            if (current.firebaseConfigurationChecked) current else current.copy(firebaseConfigurationReadFailed = true)
        }
    }

    suspend fun messagingForRegistration(context: Context, record: PushRecord): FirebaseMessaging? = intentLock.withLock {
        val profiles = EncryptedStore(context).load().pushUiBindings()
        val current = PushStore.read(context, record.profileId)
        if (profiles.none(record::matchesBinding) || !current.matchesIntent(record) || current.firebase == null) return@withLock null
        val selected = selectedPushFirebase(savedRecords(context, profiles), currentFirebaseConfiguration(context))
        if (current.firebase != selected) return@withLock null
        configureFirebase(context, selected)
    }
}

class MobileMessagingService : FirebaseMessagingService() {
    override fun onNewToken(token: String) { PushRuntime.connectionsChanged(this, tokenChanged = true) }
    override fun onMessageReceived(message: RemoteMessage) { runCatching { runBlocking((application as MobileApplication).graph.execution.io) { PushRuntime.received(this@MobileMessagingService, message.data) } } }
}

/** Local notification delivery only: no network constraint, relay call or registration mutation. */
class PushLocalPostWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
        val retry = boundedPushRetry(mapOf("kind" to "event", "bindingId" to inputData.getString("bindingId").orEmpty(),
            "eventId" to inputData.getString("eventId").orEmpty(), "sealed" to inputData.getString("sealed").orEmpty()),
            inputData.getString("intent"), inputData.getString("profile"))
            ?: return@withContext Result.success()
        try {
            if (PushRuntime.retryNotification(applicationContext, retry)) Result.success()
            else failed()
        } catch (error: kotlinx.coroutines.CancellationException) {
            throw error
        } catch (error: Exception) {
            failed(error)
        }
    }
    private fun failed(error: Exception? = null): Result = when (localPushFailure(error, runAttemptCount)) {
        LocalPushFailure.Ignore -> Result.success()
        LocalPushFailure.Retry -> Result.retry()
        LocalPushFailure.Exhausted -> { android.util.Log.w("PushRuntime", "Notification post retry exhausted"); Result.failure() }
    }
}

class PushRegistrationWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
        PushRuntime.workLock.withLock { reconcile() }
    }

    private suspend fun reconcile(): Result {
        val context = applicationContext
        var attempted: PushRecord? = null
        var attemptedAction: String? = null
        try {
            val profiles = EncryptedStore(context).load().pushUiBindings()
            val expectedProfile = inputData.getString("profile")
            val binding = (if (expectedProfile == null) profiles.singleOrNull() else profiles.singleOrNull { it.profileId == expectedProfile })
                ?: return Result.success()
            val profileId = binding.profileId
            val stored = PushStore.read(context, profileId)
            val requested = inputData.getString("action") ?: "register"
            val graph = (context as MobileApplication).graph
            suspend fun loadConfiguration(): PushRecord {
                val configuration = try {
                    graph.pushClientConfiguration(binding)
                } catch (authority: PushAuthorityChanged) {
                    throw authority
                } catch (cancelled: kotlinx.coroutines.CancellationException) {
                    throw cancelled
                } catch (error: Exception) {
                    PushRuntime.reportClientConfigurationReadFailure(context, binding)
                    throw error
                }
                return PushRuntime.recordClientConfiguration(context, binding, configuration)
            }
            if (requested == "discover") {
                val updated = loadConfiguration()
                if (updated.enabled && updated.firebase != null && updated.firebase != stored.firebase)
                    PushRuntime.schedule(context, profileId, append = true, intentId = updated.intentId)
                return Result.success()
            }
            if (!stored.matchesBinding(binding)) return Result.success()
            val expectedIntent = inputData.getString("intent")
            if (expectedIntent != null && expectedIntent != stored.intentId) return Result.success()
            val action = stored.resolveAction(requested) ?: return Result.success()
            val record = if (action == "register") loadConfiguration() else stored
            if (action == "register") {
                if (!record.enabled || record.firebase == null) return Result.success()
                if (!record.matchesIntent(stored)) {
                    PushRuntime.schedule(context, profileId, append = true, intentId = record.intentId)
                    return Result.success()
                }
            } else if (action != "disable" && action != "status" && record.firebase?.valid != true) {
                return Result.success()
            }
            if (action == "test" && (!record.readyForTest() || !PushRuntime.canPostTest(context)))
                return Result.success()
            attempted = record
            attemptedAction = action
            suspend fun <T> pairedRequest(block: suspend HttpApi.(String) -> T) =
                graph.authorizedPush(record, { it.matchesIntent(record) }, block)
            val remote = pairedRequest { pushStatus(it) }
            if (!PushStore.read(context, profileId).matchesIntent(record)) return Result.success()
            if (action == "disable") {
                if (remote.configured) pairedRequest { pushAction(it, "disable") }
                PushStore.update(context, profileId) { if (it.matchesIntent(record)) it.copy(disablePending = false, error = false) else it }
                return Result.success()
            }
            if (action == "status") {
                PushStore.update(context, profileId) { if (it.matchesIntent(record)) it.checkedStatus(remote) else it }
                return Result.success()
            }
            if (!PushRuntime.permitted(context)) return Result.success()
            if (action == "test") {
                if (!record.matchesConfirmedRegistration(remote)) {
                    PushStore.update(context, profileId) { if (it.matchesIntent(record)) it.checkedStatus(remote) else it }
                    return Result.success()
                }
                graph.authorizedPush(record, {
                    it.matchesIntent(record) && it.matchesConfirmedRegistration(remote) && PushRuntime.canPostTest(context)
                }) { pushAction(it, "test") }
                PushStore.update(context, profileId) { if (it.matchesIntent(record)) it.copy(testError = false) else it }
                return Result.success()
            }
            val status = if (action == "confirm") {
                if (inputData.getString("binding") != record.bindingId) return Result.success()
                pairedRequest { pushConfirm(it, record.bindingId, inputData.getString("challenge").orEmpty()) }
            } else {
                val messaging = PushRuntime.messagingForRegistration(context, record) ?: return Result.success()
                PushStore.update(context, profileId) { current -> if (current.matchesIntent(record)) current.copy(hostId = remote.hostId, bindingId = remote.bindingId) else current }
                val token = suspendCancellableCoroutine<String> { continuation ->
                    messaging.token.addOnCompleteListener { task ->
                        if (!continuation.isActive) return@addOnCompleteListener
                        if (task.isSuccessful) continuation.resume(task.result)
                        else continuation.resumeWithException(task.exception ?: IllegalStateException("FCM unavailable"))
                    }
                }
                if (!PushStore.read(context, profileId).matchesIntent(record)) return Result.success()
                pairedRequest { pushRegister(it, token, record.key) }
            }
            PushStore.update(context, profileId) { current -> if (current.matchesIntent(record)) current.checkedStatus(status, registering = action == "register", confirming = action == "confirm").copy(error = false, testError = false) else current }
            return Result.success()
        } catch (_: PushAuthorityChanged) {
            return Result.success()
        } catch (error: Exception) {
            if (error is kotlinx.coroutines.CancellationException) throw error
            val record = attempted
            if (record != null && runCatching {
                    !PushStore.update(context, record.profileId) {
                        if (!it.matchesIntent(record)) it
                        else when (attemptedAction) {
                            "status" -> it.copy(statusUnavailable = true)
                            "test" -> it.copy(testError = true)
                            else -> it.copy(error = true)
                        }
                    }.matchesIntent(record)
                }.getOrDefault(false)) return Result.success()
            // A finished retry cycle must let later intents on the work chain run.
            return if (runAttemptCount < 4) Result.retry() else Result.success()
        }
    }
}
