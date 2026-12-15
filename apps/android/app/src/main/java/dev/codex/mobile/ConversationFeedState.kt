package dev.codex.mobile

import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.runtime.*

internal data class FeedConnection(val origin: String, val serverId: String, val deviceId: String, val accountEpoch: String)

internal fun newestProjectSource(
    origins: List<String>,
    explicit: String?,
    sources: Map<String, CrossServerActiveSource>
): String? {
    if (explicit in origins) return explicit
    val available = origins.mapNotNull { origin ->
        sources[origin]?.takeIf { it.status == CrossServerActiveStatus.Available }
    }
    return available.maxByOrNull { source ->
        (source.chats.asSequence() + source.recent.asSequence()).map { it.updatedAt }
            .filter { it > 0L }.maxOrNull() ?: 0L
    }?.origin ?: origins.firstOrNull()
}

internal data class FeedFolder(val origin: String, val project: Project, val chats: FeedInput = FeedInput())
internal class FeedProjects(origin: String, query: String, initialPcIndex: Int = 0) {
    val filterScroll = LazyListState(firstVisibleItemIndex = initialPcIndex)
    var origin by mutableStateOf(origin)
    var query by mutableStateOf(query)
    val lists = mutableMapOf<Pair<FeedConnection, String>, ProjectFeedPage>()
}

internal class ConversationFeedState {
    var selected by mutableStateOf<String?>(null)
    var projects by mutableStateOf<FeedProjects?>(null)
    var folder by mutableStateOf<FeedFolder?>(null)
    val chats = FeedInput()
    val filterScroll = LazyListState()
    val sources = mutableStateMapOf<String, CrossServerActiveSource>()
    val sourceIdentities = mutableMapOf<String, FeedConnection>()

    fun openProjects(origin: String?, savedOrder: List<String>, query: String = "") {
        if (origin != null) {
            folder = null
            projects = FeedProjects(origin, query, savedOrder.indexOf(origin).coerceAtLeast(0))
        }
    }

    fun back(): Boolean {
        val input = folder?.chats ?: chats
        when {
            (folder != null || projects == null) && input.remote != null -> input.remote = null
            (folder != null || projects == null) && input.searching -> input.closeSearch()
            folder != null -> folder = null
            projects != null -> projects = null
            else -> return false
        }
        return true
    }
}

internal class FeedInput {
    var searching by mutableStateOf(false)
    var focusSearch by mutableStateOf(false)
    var query by mutableStateOf("")
    var remote by mutableStateOf<SearchFeedPage?>(null)
    val history = mutableMapOf<FeedConnection, ChatFeedPage>()
    val views = mutableMapOf<Triple<FeedConnection?, String, Boolean>, FeedScroll>()

    fun showSearch() {
        searching = true
        focusSearch = true
    }

    fun closeSearch() {
        searching = false
        focusSearch = false
        changeQuery("")
    }

    fun changeQuery(text: String) {
        query = text.take(160)
        remote = null
        views.keys.removeAll { it.second.isNotEmpty() && it.second != query }
    }
}

internal class FeedScroll {
    val list = LazyListState()
    var sections: ChatSections? = null
}

internal class ChatFeedPage {
    var page by mutableStateOf<ChatPage?>(null)
    var error by mutableStateOf(false)
    var next by mutableStateOf<String?>(null)
    var fetch by mutableIntStateOf(0)
    var busy by mutableStateOf(false)
    var settledFetch = -1
}

internal class ProjectFeedPage {
    var page by mutableStateOf<ProjectPage?>(null)
    var error by mutableStateOf(false)
    var next by mutableStateOf<String?>(null)
    var fetch by mutableIntStateOf(0)
    var busy by mutableStateOf(false)
    var settledFetch = -1
    val scroll = LazyListState()
}

internal enum class FeedSearchError { Incomplete, Offline, Unsupported }
internal class SearchFeedPage(val connection: FeedConnection, val query: String) {
    var page by mutableStateOf<ChatPage?>(null)
    var error by mutableStateOf<FeedSearchError?>(null)
    var cursor by mutableStateOf<String?>(null)
    var fetch by mutableIntStateOf(0)
    var busy by mutableStateOf(false)
    var settledFetch = -1
}

internal fun appendChatFeed(current: ChatPage?, page: ChatPage): ChatPage {
    if (current == null) return page
    val priority = (current.priority + page.priority).distinctBy(Chat::id)
    val activeIds = priority.mapTo(hashSetOf(), Chat::id)
    val recent = (current.recent + page.recent).distinctBy(Chat::id).filterNot { it.id in activeIds }
    return page.copy(priority = priority, recent = recent)
}
