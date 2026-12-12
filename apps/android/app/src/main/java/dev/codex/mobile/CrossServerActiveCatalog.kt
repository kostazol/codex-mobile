package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withTimeoutOrNull

enum class CrossServerActiveStatus { Loading, Available, Unavailable }

data class CrossServerActiveSource(
    val origin: String,
    val chats: List<Chat> = emptyList(),
    val status: CrossServerActiveStatus = CrossServerActiveStatus.Loading,
    val activityCoverage: String? = null,
    val recent: List<Chat> = emptyList()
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

/** Reads first-page chat metadata while the switcher is visible. The caller owns the observation lifetime. */
internal class CrossServerActiveCatalog(private val read: suspend (String) -> ChatPage) {
    suspend fun refresh(origins: List<String>, updated: (CrossServerActiveSource) -> Unit) = coroutineScope {
        val connections = Semaphore(3)
        for (origin in origins.distinct()) {
            launch {
                val page = connections.withPermit { readOrigin(origin) }
                currentCoroutineContext().ensureActive()
                updated(if (page == null) CrossServerActiveSource(origin, status = CrossServerActiveStatus.Unavailable)
                    else CrossServerActiveSource(origin, page.priority.distinctBy { it.id }, CrossServerActiveStatus.Available, page.activityCoverage, page.recent))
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
