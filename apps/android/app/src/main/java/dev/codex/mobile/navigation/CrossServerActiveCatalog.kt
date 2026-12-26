package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withTimeoutOrNull
import java.util.concurrent.atomic.AtomicLong

enum class CrossServerActiveStatus { Loading, Available, Unavailable }

data class CrossServerActiveSource(
    val origin: String,
    val chats: List<Chat> = emptyList(),
    val status: CrossServerActiveStatus = CrossServerActiveStatus.Loading,
    val activityCoverage: String? = null,
    val recent: List<Chat> = emptyList(),
    val refreshing: Boolean = false
)

internal data class QuickServerChatRows(val active: List<Pair<String, Chat>>, val recent: List<Pair<String, Chat>>)

internal fun quickServerChatRows(
    sources: List<CrossServerActiveSource>,
    recentLimit: Int = 10,
    matches: (Pair<String, Chat>) -> Boolean = { true }
): QuickServerChatRows {
    val available = sources.filter { it.status == CrossServerActiveStatus.Available }
    val active = available.flatMap { source -> source.chats.map { source.origin to it } }
        .sortedBy { (_, chat) -> when (chat.phase) { "waiting" -> 0; "running" -> 1; else -> 2 } }
        .distinctBy { (origin, chat) -> origin to chat.id }
    val activeKeys = active.mapTo(hashSetOf()) { (origin, chat) -> origin to chat.id }
    val recent = available.flatMap { source -> source.recent.map { source.origin to it } }
        .sortedByDescending { (_, chat) -> chat.updatedAt }
        .distinctBy { (origin, chat) -> origin to chat.id }
        .filterNot { (origin, chat) -> (origin to chat.id) in activeKeys }
        .filter(matches)
        .take(recentLimit)
    return QuickServerChatRows(active.filter(matches), recent)
}

internal fun ChatPage?.asFeedSource(origin: String): CrossServerActiveSource =
    if (this == null) CrossServerActiveSource(origin, status = CrossServerActiveStatus.Unavailable)
    else CrossServerActiveSource(origin, priority.distinctBy(Chat::id), CrossServerActiveStatus.Available, activityCoverage, recent, refreshing)

/** The selected PC also publishes its SSE/long-poll first page. Order by read start,
 * so a delayed periodic response cannot undo a more recent selection update. */
internal class CrossServerActiveCatalog(private val read: suspend (String) -> ChatPage) {
    private val sequence = AtomicLong()
    private val permits = Semaphore(3)
    private data class Update(val key: FeedConnection, val request: Long, val page: ChatPage)
    private val live = MutableSharedFlow<Update>(extraBufferCapacity = 1,
        onBufferOverflow = kotlinx.coroutines.channels.BufferOverflow.DROP_OLDEST)

    fun beginRead(): Long = sequence.incrementAndGet()
    fun publish(key: FeedConnection, request: Long, page: ChatPage) { live.tryEmit(Update(key, request, page)) }

    suspend fun observe(connections: List<FeedConnection>, updated: (FeedConnection, ChatPage?) -> Unit) = coroutineScope {
        val keys = connections.associateBy(FeedConnection::origin)
        val last = mutableMapOf<FeedConnection, Long>()
        fun apply(key: FeedConnection, request: Long, page: ChatPage?) {
            if (request <= (last[key] ?: 0L)) return
            last[key] = request
            updated(key, page)
        }
        launch(start = CoroutineStart.UNDISPATCHED) {
            live.collect { if (keys[it.key.origin] == it.key) apply(it.key, it.request, it.page) }
        }
        poll(keys.keys, continuous = true) { origin, request, page -> apply(keys.getValue(origin), request, page) }
    }

    suspend fun refresh(origins: List<String>, updated: (CrossServerActiveSource) -> Unit) =
        poll(origins, continuous = false) { origin, _, page -> updated(page.asFeedSource(origin)) }

    private suspend fun poll(origins: Collection<String>, continuous: Boolean,
        updated: (String, Long, ChatPage?) -> Unit) = coroutineScope {
        for (origin in origins.distinct()) {
            launch {
                do {
                    val (request, page) = permits.withPermit { beginRead() to readOrigin(origin) }
                    currentCoroutineContext().ensureActive()
                    updated(origin, request, page)
                    if (continuous) delay(5_000)
                } while (continuous)
            }
        }
    }

    private suspend fun readOrigin(origin: String): ChatPage? = try {
        withTimeoutOrNull(10_000L) { read(origin) }
    } catch (_: CancellationException) {
        // Losing one saved pairing during observation is local to that source.
        // Cancellation of the switcher itself must still stop all work.
        currentCoroutineContext().ensureActive()
        null
    } catch (_: Exception) {
        null
    }
}
