package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/** Owns provider credentials, server probes and the captured transcription route. */
internal class DictationRouteCoordinator(
    private val sessions: SessionRepository,
    private val scope: CoroutineScope,
    private val state: MutableStateFlow<ScreenState>,
    private val readSaved: () -> SavedState,
    private val currentServer: () -> Int,
    private val dictationProviderStore: DictationProviderStore?,
    private val dictationProviderClient: DictationProviderClient?
) {
    private val saved get() = readSaved()
    private val serverSelectionGeneration get() = currentServer()
    val provider get() = dictationProviderSettings.toUiState()

    fun clear() { dictationStatusJob?.cancel() }

    private val dictationProviderGate = Mutex()
    private var dictationProviderSettings: DictationProviderSettings? = null
    private var dictationStatusJob: Job? = null
    private val dictationRouting = DictationRouting(
        inspect = { origin ->
            try {
                sessions.authorizedOnWithIdentity(origin) { token, identity ->
                    if (!identity.capabilities.dictation) DictationServerStatus.Unavailable
                    else try {
                        if (dictationAvailable(token)) DictationServerStatus.Available else DictationServerStatus.Unavailable
                    } catch (error: ApiFailure) {
                        if (error.status == 404) DictationServerStatus.Legacy else throw error
                    }
                }
            } catch (error: ApiFailure) {
                if (error.code == "codex_account_missing") DictationServerStatus.Unavailable else throw error
            }
        },
        server = ::serverDictation,
        fallback = ::providerDictation
    )

    internal fun refreshDictationServers() {
        if (!state.value.privateStateRestored || dictationStatusJob?.isActive == true) return
        dictationStatusJob = scope.launch(start = CoroutineStart.LAZY) {
            state.update { it.copy(dictationCapabilitiesBusy = true) }
            try { observeDictationServers() }
            finally {
                if (dictationStatusJob == currentCoroutineContext()[Job])
                    state.update { it.copy(dictationCapabilitiesBusy = false) }
            }
        }
        dictationStatusJob?.start()
    }

    private suspend fun observeDictationServers(stopAtPreferred: Boolean = false): Map<String, DictationServerStatus> {
        val generation = serverSelectionGeneration
        val origins = saved.serverOrigins()
        val results = dictationRouting.observe(origins.sortedBy { it != saved.serverUrl }, stopAtPreferred)
        if (generation == serverSelectionGeneration) state.update { current ->
            current.copy(dictationServerStatuses = if (results.size == origins.size) results else current.dictationServerStatuses + results)
        }
        return results
    }

    suspend fun resolveDictation(): DictationTranscriber {
        val owner = sessions.captureOwner()
        val statuses = observeDictationServers(stopAtPreferred = true)
        owner()
        return dictationRouting.select(statuses)
    }

    suspend fun prepareDictationCapture() {
        val statuses = state.value.dictationServerStatuses
        val availabilityKnown = statuses.isNotEmpty() && statuses.values.all { it == DictationServerStatus.Unavailable }
        if (dictationProviderSettings == null && (saved.session?.capabilities?.dictation != true || availabilityKnown))
            resolveDictation()
    }

    private fun serverDictation(origin: String): DictationTranscriber {
        val activeOrigin = saved.serverUrl
        val source = sessions.captureServer(origin)
        return DictationTranscriber { id, wav ->
            try {
                source.authorized { transcribe(it, id, wav) }
            } catch (error: ApiFailure) {
                if (error.status != 401 || origin == activeOrigin) throw error
                throw DictationRouteFailure(DictationProblemKind.DictationServerConnection,
                    "The selected dictation server requires pairing.", retryable = false)
            } catch (_: CancellationException) {
                currentCoroutineContext().ensureActive()
                throw DictationRouteFailure(DictationProblemKind.DictationServerConnection,
                    "The selected dictation server changed.", retryable = false)
            }
        }
    }

    fun providerDictation(): DictationTranscriber? {
        val settings = dictationProviderSettings ?: return null
        val client = dictationProviderClient ?: return null
        return DictationTranscriber { id, wav ->
            if (dictationProviderSettings != settings)
                throw DictationRouteFailure(DictationProblemKind.ProviderChanged, "The dictation provider changed.", retryable = false)
            client.transcribe(settings, id, wav)
        }
    }

    private fun DictationProviderSettings?.toUiState() =
        this?.let { DictationProviderUiState(it.endpoint, it.model, it.apiKey != null) } ?: DictationProviderUiState()

    suspend fun restoreDictationProvider() = dictationProviderGate.withLock {
        try { dictationProviderSettings = dictationProviderStore?.load() }
        catch (error: CancellationException) { throw error }
        catch (_: Exception) { dictationProviderSettings = null }
    }

    internal suspend fun saveDictationProvider(endpoint: String, model: String, newApiKey: String?): Boolean =
        updateDictationProvider {
            val validated = validateDictationProviderSettings(endpoint, model, newApiKey)
            val priorKey = dictationProviderSettings?.takeIf { it.endpoint == validated.endpoint }?.apiKey
            validated.copy(apiKey = validated.apiKey ?: priorKey)
        }

    internal suspend fun clearDictationProvider(): Boolean = updateDictationProvider { null }

    private suspend fun updateDictationProvider(change: () -> DictationProviderSettings?): Boolean {
        val store = dictationProviderStore ?: return false
        return dictationProviderGate.withLock {
            try {
                val next = change()
                withContext(NonCancellable) {
                    store.save(next)
                    dictationProviderSettings = next
                    state.update { it.copy(dictationProvider = next.toUiState()) }
                }
                true
            } catch (error: CancellationException) {
                throw error
            } catch (_: Exception) {
                false
            }
        }
    }
}
