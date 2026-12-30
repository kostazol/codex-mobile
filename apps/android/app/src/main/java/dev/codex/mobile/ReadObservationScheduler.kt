package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import java.util.concurrent.atomic.AtomicBoolean

internal data class ObservationAvailability(val ready: Boolean, val connected: Boolean)

/** Read-only application coordination; individual features retain their own jobs.
 * Catalog/history own their failure feedback. failed reports identity/setup errors. */
internal interface ApplicationReads {
    fun prepare()
    suspend fun validateIdentity()
    fun begin()
    /** Independent foreground reads return the delay until their next eligible observation. */
    suspend fun refreshSecondaryReads(): Long? = null
    fun projectChats(reset: Boolean)
    suspend fun catalog(reset: Boolean)
    suspend fun history(reset: Boolean)
    /** Optional persistent SSE stream; returns false when unsupported so the scheduler falls back. */
    suspend fun observeLiveEvents(onConnected: () -> Unit, onChanged: () -> Unit): Boolean = false
    /** Optional hybrid long-poll wait; returns true when it already waited or detected a change. */
    suspend fun waitForNextCycle(): Boolean = false
    suspend fun failed(error: Exception)
}

/** Owns visibility, loop identity, first-read settlement, cadence and backoff. */
internal class ReadObservationScheduler(
    private val scope: CoroutineScope,
    private val availability: () -> ObservationAvailability,
    private val reads: ApplicationReads
) {
    private class Run(val firstRead: CompletableDeferred<Unit>?) {
        lateinit var job: Job
        var secondary: Job? = null
    }
    private var run: Run? = null
    var visible = false
        private set

    fun foreground(validateIdentity: Boolean = true, preserveHistory: Boolean = false, firstRead: CompletableDeferred<Unit>? = null) {
        visible = true
        stop()
        val available = availability()
        if (!available.ready || !available.connected) { firstRead?.complete(Unit); return }
        reads.prepare()
        val owner = Run(firstRead)
        run = owner
        owner.job = scope.launch(start = CoroutineStart.LAZY) {
            var first = true
            var initialized = false
            val retry = ReadRetryBackoff()
            val streamConnected = AtomicBoolean(false)
            val wake = Channel<Unit>(Channel.CONFLATED)
            var streamJob: Job? = null
            try {
                while (current(owner)) {
                    var primaryFailureReported = false
                    try {
                        if (!initialized && validateIdentity) {
                            reads.validateIdentity()
                            ensureCurrent(owner)
                        }
                        if (!initialized) {
                            reads.begin(); initialized = true
                            startSecondary(owner)
                        }
                        reads.projectChats(reset = first)
                        coroutineScope {
                            val catalog = async { readFailure { reads.catalog(reset = first) } }
                            val history = async { readFailure { reads.history(reset = first && !preserveHistory) } }
                            // An expected fast outage must not starve the sibling
                            // before it dispatches. Cancellation still retires both.
                            listOf(catalog.await(), history.await()).firstOrNull { it != null }?.let {
                                primaryFailureReported = true
                                throw it
                            }
                        }
                        ensureCurrent(owner)
                        firstRead?.complete(Unit)
                        first = false; retry.reset()
                        if (streamJob == null) {
                            streamJob = launch(start = CoroutineStart.UNDISPATCHED) {
                                var reconnectDelayMs = 1_000L
                                while (current(owner)) {
                                    val supported = try {
                                        reads.observeLiveEvents(
                                            onConnected = {
                                                reconnectDelayMs = 1_000L
                                                streamConnected.set(true)
                                            },
                                            onChanged = { wake.trySend(Unit) },
                                        )
                                    } catch (cancelled: CancellationException) {
                                        throw cancelled
                                    } catch (_: Exception) {
                                        true
                                    } finally {
                                        if (streamConnected.getAndSet(false)) wake.trySend(Unit)
                                    }
                                    if (!supported || !current(owner)) break
                                    delay(reconnectDelayMs)
                                    reconnectDelayMs = (reconnectDelayMs * 2).coerceAtMost(5_000L)
                                }
                            }
                        }
                        if (streamConnected.get()) {
                            withTimeoutOrNull(30_000L) { wake.receive() }
                        } else if (!reads.waitForNextCycle()) {
                            withTimeoutOrNull(5_000L) { wake.receive() }
                        }
                    } catch (error: CancellationException) {
                        throw error
                    } catch (error: Exception) {
                        if (!current(owner)) return@launch
                        // Primary owners already reported their own failures. Reporting
                        // again here can overwrite a successful sibling observation.
                        if (!primaryFailureReported) reads.failed(error)
                        firstRead?.complete(Unit)
                        val wait = retry.failed(error) ?: break
                        if (!current(owner)) break
                        delay(wait)
                    }
                }
            } finally {
                streamJob?.cancel()
                wake.close()
                firstRead?.complete(Unit)
            }
        }
        // Also settles a scope cancelled before LAZY dispatch, when finally cannot run.
        owner.job.invokeOnCompletion {
            firstRead?.complete(Unit)
            clearCompleted(owner)
        }
        owner.job.start()
    }

    private fun startSecondary(owner: Run) {
        val job = scope.launch(start = CoroutineStart.LAZY) {
            val retry = ReadRetryBackoff()
            while (current(owner)) {
                val wait = try { reads.refreshSecondaryReads()?.also { retry.reset() } }
                    catch (cancelled: CancellationException) { throw cancelled }
                    catch (error: Exception) { retry.failed(error) }
                    ?: break
                if (!current(owner)) break
                delay(wait.coerceAtLeast(1L))
            }
        }
        owner.secondary = job
        job.invokeOnCompletion { clearCompleted(owner) }
        job.start()
    }

    private fun clearCompleted(owner: Run) {
        if (run === owner && owner.job.isCompleted && owner.secondary?.isCompleted != false) run = null
    }

    fun background() { visible = false; stop() }

    fun stop(except: Job? = null) {
        val previous = run ?: return
        run = null
        previous.firstRead?.complete(Unit)
        // Revocation may originate in a catalog/history child. Retire its loop
        // without cancelling the ancestor of that child's durable cleanup.
        if (except == null || !previous.job.contains(except)) previous.job.cancel()
        previous.secondary?.let { secondary ->
            if (except == null || !secondary.contains(except)) secondary.cancel()
        }
    }

    private fun current(owner: Run) = run === owner && visible && availability().connected
    private suspend fun readFailure(read: suspend () -> Unit): Exception? = try { read(); null }
        catch (error: CancellationException) { throw error }
        catch (error: Exception) { error }
    private suspend fun ensureCurrent(owner: Run) {
        currentCoroutineContext().ensureActive()
        if (!current(owner)) throw CancellationException("Observation owner changed.")
    }
    private fun Job.contains(target: Job): Boolean = this === target || children.any { it.contains(target) }
}
