package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withTimeoutOrNull

enum class DictationServerStatus { Available, Unavailable, Unknown, Legacy }

data class DictationProviderUiState(
    val endpoint: String = "",
    val model: String = DEFAULT_DICTATION_PROVIDER_MODEL,
    val hasApiKey: Boolean = false
)

internal fun interface DictationTranscriber {
    suspend fun transcribe(operationId: String, wav: ByteArray): DictationResult
}

internal class DictationRouteFailure(kind: DictationProblemKind, message: String, val retryable: Boolean = true) :
    IllegalStateException(message), DictationProblemFailure {
    override val problem = DictationProblem(kind)
}

internal fun preferredDictationServer(statuses: Map<String, DictationServerStatus>): String? =
    statuses.entries.firstOrNull { it.value == DictationServerStatus.Available }?.key
        ?: statuses.entries.firstOrNull { it.value == DictationServerStatus.Legacy }?.key

internal class DictationRouting(
    private val inspect: suspend (String) -> DictationServerStatus,
    private val server: (String) -> DictationTranscriber,
    private val fallback: () -> DictationTranscriber?
) {
    suspend fun observe(origins: List<String>, stopAtPreferred: Boolean = false): Map<String, DictationServerStatus> = coroutineScope {
        val reads = Semaphore(3)
        val pending = origins.distinct().associateWith { origin ->
            async { reads.withPermit { status(origin) } }
        }
        val preferred = pending.entries.firstOrNull()
        if (stopAtPreferred && preferred?.value?.await() == DictationServerStatus.Available) {
            pending.values.forEach { it.cancel() }
            return@coroutineScope mapOf(preferred.key to DictationServerStatus.Available)
        }
        pending.mapValues { (_, result) -> result.await() }
    }

    fun select(statuses: Map<String, DictationServerStatus>): DictationTranscriber {
        preferredDictationServer(statuses)?.let { return server(it) }
        if (DictationServerStatus.Unknown in statuses.values)
            throw DictationRouteFailure(DictationProblemKind.ServersUnverified, "The app could not verify dictation on every saved server.")
        return fallback() ?: throw DictationRouteFailure(
            DictationProblemKind.ProviderSetup, "Set up a transcription provider in Settings → Dictation."
        )
    }

    private suspend fun status(origin: String): DictationServerStatus = try {
        withTimeoutOrNull(20_000L) { inspect(origin) } ?: DictationServerStatus.Unknown
    } catch (_: CancellationException) {
        currentCoroutineContext().ensureActive()
        DictationServerStatus.Unknown
    } catch (_: Exception) {
        DictationServerStatus.Unknown
    }
}
