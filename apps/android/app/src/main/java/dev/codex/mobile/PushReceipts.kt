package dev.codex.mobile

import android.content.Context
import android.util.Log
import androidx.concurrent.futures.await
import androidx.work.BackoffPolicy
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.Data
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import androidx.work.workDataOf
import java.security.MessageDigest
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.Serializable

private val receiptHex = Regex("[a-f0-9]{64}")
private val receiptEvent = Regex("[a-f0-9]{64}|[a-fA-F0-9]{8}(?:-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}")
private val receiptIntent = Regex("[a-zA-Z0-9_-]{0,128}")
private const val MAX_RECEIPT_HANDOFFS = 48
private const val MAX_RECEIPT_ATTEMPTS = 6

internal fun pushSealedDigest(sealed: String): String = MessageDigest.getInstance("SHA-256")
    .digest(sealed.toByteArray(Charsets.US_ASCII)).joinToString("") { "%02x".format(it) }

@Serializable
internal enum class PushReceiptStage(val wire: String) {
    Received("received"), Posted("posted");

    val workTag get() = "push-receipt-$wire"
}

internal fun pushReceiptEventTag(intentId: String, bindingId: String, eventId: String) =
    "push-receipt-event-" + pushSealedDigest("$intentId\u0000$bindingId\u0000$eventId")

/** Cleartext work input contains only opaque routing, expiry, digest and stage. */
@Serializable
internal data class PushReceiptWork(val intentId: String, val bindingId: String, val eventId: String,
    val sealedDigest: String, val expiresAt: Long, val stage: PushReceiptStage) {
    fun valid() = receiptIntent.matches(intentId) && receiptHex.matches(bindingId) && receiptEvent.matches(eventId) &&
        receiptHex.matches(sealedDigest) && expiresAt > 0

    fun current(record: PushRecord, now: Long) =
        expiresAt > now && record.enabled && intentId == record.intentId && bindingId == record.bindingId

    fun sameInput(other: PushReceiptWork) = intentId == other.intentId && bindingId == other.bindingId &&
        eventId == other.eventId && sealedDigest == other.sealedDigest

    fun wireBody() = mapOf("bindingId" to bindingId, "eventId" to eventId, "sealedDigest" to sealedDigest, "stage" to stage.wire)

    fun inputData(profileId: String) = workDataOf("profile" to profileId, "intent" to intentId, "bindingId" to bindingId, "eventId" to eventId,
        "sealedDigest" to sealedDigest, "expiresAt" to expiresAt, "stage" to stage.wire)

    fun workName() = stage.workTag + "-" + pushSealedDigest("${pushReceiptEventTag(intentId, bindingId, eventId)}:$sealedDigest")

    fun matchingRecord(profileId: String?, bindings: List<PushUiBinding>, records: PushRecords, now: Long): PushRecord? =
        bindings.asSequence()
            .filter { profileId == null || it.profileId == profileId }
            .mapNotNull { binding -> records.record(binding.profileId).takeIf { it.matchesBinding(binding) && it.bindingId == bindingId } }
            .singleOrNull()
            ?.takeIf { current(it, now) }

    companion object {
        fun read(data: Data): PushReceiptWork? {
            val stage = PushReceiptStage.entries.firstOrNull { it.wire == data.getString("stage") } ?: return null
            return PushReceiptWork(data.getString("intent") ?: return null, data.getString("bindingId") ?: return null,
                data.getString("eventId") ?: return null, data.getString("sealedDigest") ?: return null,
                data.getLong("expiresAt", 0), stage).takeIf { it.valid() }
        }
    }
}

internal fun PushRecord.withReceiptHandoffs(receipts: List<PushReceiptWork>, now: Long = System.currentTimeMillis()) =
    copy(receiptHandoffs = (receiptHandoffs + receipts).filter { it.valid() && it.current(this, now) }.distinct().takeLast(MAX_RECEIPT_HANDOFFS))

/** The encrypted handoff remains until WorkManager durably accepts that stage. */
internal suspend fun enqueuePushReceipts(context: Context, profileId: String, receipts: List<PushReceiptWork> = emptyList()): Boolean =
    withContext(NonCancellable + Dispatchers.IO) {
        val accepted = mutableListOf<PushReceiptWork>()
        try {
            val now = System.currentTimeMillis()
            val record = PushStore.update(context, profileId) { it.withReceiptHandoffs(emptyList(), now) }
            val fresh = receipts.filter { it.valid() && it.current(record, now) }
            val recovered = record.receiptHandoffs.partition { retained -> fresh.any(retained::sameInput) }
            val required = (fresh + recovered.first).distinct()
            val pending = (required + recovered.second).distinct()
            if (pending.isEmpty()) return@withContext true
            val manager = WorkManager.getInstance(context)
            val operations = pending.mapNotNull { receipt ->
                try {
                    val request = OneTimeWorkRequestBuilder<PushReceiptWorker>()
                        .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                        .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, 30, TimeUnit.SECONDS)
                        .addTag(pushReceiptEventTag(receipt.intentId, receipt.bindingId, receipt.eventId))
                        .addTag(receipt.stage.workTag)
                        .setInputData(receipt.inputData(profileId)).build()
                    receipt to manager.enqueueUniqueWork(receipt.workName(), ExistingWorkPolicy.KEEP, request)
                } catch (_: Exception) { null }
            }
            withTimeoutOrNull(5_000) {
                for ((receipt, operation) in operations) {
                    try {
                        operation.result.await()
                        accepted += receipt
                    } catch (cancelled: CancellationException) {
                        throw cancelled
                    } catch (_: Exception) { /* Retry the handoff on a later app start or event. */ }
                }
            }
            if (accepted.size != pending.size) Log.w("PushRuntime", "Notification receipt handoff deferred")
            val committed = accepted.toSet()
            try {
                PushStore.update(context, profileId) { it.copy(receiptHandoffs = it.receiptHandoffs.filterNot(committed::contains))
                    .withReceiptHandoffs(emptyList()) }
            } catch (_: Exception) { Log.w("PushRuntime", "Could not clear committed notification receipt handoffs") }
            committed.containsAll(required)
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            Log.w("PushRuntime", "Notification receipt handoff deferred")
            false
        }
    }

internal fun retryPushReceipt(failure: ApiFailure, attempts: Int, expiresAt: Long, now: Long): Boolean =
    attempts < MAX_RECEIPT_ATTEMPTS - 1 && now < expiresAt &&
        (failure.status in setOf(408, 429) || failure.status >= 500 || failure.status == 0 && failure.retryable)

internal class PushAuthorityChanged : Exception()

class PushReceiptWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
        val receipt = PushReceiptWork.read(inputData) ?: return@withContext Result.failure()
        if (runAttemptCount >= MAX_RECEIPT_ATTEMPTS) return@withContext Result.failure()
        try {
            val bindings = EncryptedStore(applicationContext).load().pushUiBindings()
            val expected = receipt.matchingRecord(inputData.getString("profile"), bindings,
                PushStore.readRecords(applicationContext), System.currentTimeMillis()) ?: return@withContext Result.failure()
            val graph = (applicationContext as MobileApplication).graph
            graph.authorizedPush(expected, { it.matchesIntent(expected) && receipt.current(it, System.currentTimeMillis()) }) {
                pushReceipt(it, receipt)
            }
            Result.success()
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: PushAuthorityChanged) {
            Result.failure()
        } catch (failure: ApiFailure) {
            // Older servers return 404. Only a 204 is recorded as successful work.
            if (retryPushReceipt(failure, runAttemptCount, receipt.expiresAt, System.currentTimeMillis())) Result.retry() else Result.failure()
        } catch (_: Exception) {
            if (runAttemptCount < MAX_RECEIPT_ATTEMPTS - 1 && receipt.expiresAt > System.currentTimeMillis()) Result.retry() else Result.failure()
        }
    }
}
