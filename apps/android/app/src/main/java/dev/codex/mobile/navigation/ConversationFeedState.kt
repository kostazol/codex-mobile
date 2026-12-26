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

internal class FeedFolder(val connection: FeedConnection, initial: Project) {
    val origin get() = connection.origin
    val chats = FeedInput()
    var project by mutableStateOf(initial)
}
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
    val catalogs = mutableStateMapOf<FeedConnection, FeedRead>()

    fun retainConnections(active: Set<FeedConnection>) {
        catalogs.keys.retainAll(active)
        chats.history.keys.retainAll(active)
        chats.views.keys.removeAll { it.first != null && it.first !in active }
        if (chats.remote?.connection !in active) chats.remote = null
        if (folder?.connection !in active) folder = null
        projects?.lists?.keys?.removeAll { it.first !in active }
    }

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

internal open class FeedWindow {
    var page by mutableStateOf<ChatPage?>(null)
    var fetch by mutableIntStateOf(0)
    var busy by mutableStateOf(false)
    var settledFetch by mutableIntStateOf(-1)
    private var depth = 1
    private var firstCursor: String? = null
    private var firstRevision: String? = null
    // Revision of the unfiltered catalog when this window's first request started.
    // A live update can arrive while a search or a continuation is still loading.
    var sourceRevision: String? = null
        private set
    var next by mutableStateOf<String?>(null)
    private var restarting = false
    val continued get() = depth > 1
    var observed = false

    fun accept(result: ChatPage, append: Boolean, source: String? = null) {
        page = appendChatFeed(page.takeIf { append }, result)
        depth = if (append) depth + 1 else 1
        if (!append) {
            firstCursor = result.nextCursor
            firstRevision = result.revision
            sourceRevision = source
        }
        observed = false
    }

    fun restartExpiredPage(failure: Exception): Boolean {
        if (next == null) return false
        if (this is SearchFeedPage) {
            if (failure !is ApiFailure || failure.status != 409 || failure.code != "thread_search_expired") return false
        } else if (!failure.isCatalogExpired()) return false
        next = null
        restarting = true
        fetch++
        return true
    }

    /** After expiry, rebuild up to the requested page with fresh cursors before replacing the list. */
    suspend fun requestedPage(read: suspend (String?) -> ChatPage): Pair<ChatPage, ChatPage> {
        val first = read(next)
        if (restarting) return first to refreshScope(first, includeNext = true, read = read)
        // A changed generation can leave a retained tail beyond the five-page
        // background budget. Skip overlapping pages on explicit continuation only.
        val previous = page ?: return first to first
        val start = next ?: return first to first
        val shown = (previous.priority + previous.recent).mapTo(hashSetOf(), Chat::id)
        val visited = hashSetOf(start)
        var result = first
        while (result.nextCursor != null && (result.priority + result.recent).all { it.id in shown }) {
            val cursor = checkNotNull(result.nextCursor)
            check(visited.size <= depth && visited.add(cursor))
            result = appendChatFeed(result, read(cursor))
        }
        return first to result
    }

    fun publishRequested(first: ChatPage, result: ChatPage, source: String?) {
        if (!restarting) accept(result, next != null, source)
        else {
            depth++
            publishRefresh(first, result, source)
            restarting = false
            observed = false
        }
    }

    /** Indexed head revisions cover the whole catalog. Cursor bytes also include
     * issuance time. Search cursors belong to one query execution. */
    suspend fun refreshScope(first: ChatPage, includeNext: Boolean = false, read: suspend (String) -> ChatPage): ChatPage {
        val previous = page ?: return first
        val target = if (includeNext) depth + 1 else depth
        if (target == 1 || first.nextCursor == null) return first
        if (!includeNext && this is ChatFeedPage && first.revision == firstRevision &&
            (first.catalogState == "current" || first.nextCursor == firstCursor))
            return previous.refreshHead(first, continued = true)
        var prefix = first
        val visited = hashSetOf<String>()
        // Bound unattended network work even if many pages have been opened.
        val budget = if (includeNext) target else target.coerceAtMost(5)
        for (index in 1 until budget) {
            val cursor = prefix.nextCursor ?: return prefix
            check(visited.add(cursor))
            prefix = appendChatFeed(prefix, read(cursor))
        }
        if (budget == target || prefix.nextCursor == null) return prefix
        return previous.refreshHead(prefix, continued = true).copy(
            nextCursor = prefix.nextCursor, searchCoverage = prefix.searchCoverage)
    }

    fun publishRefresh(first: ChatPage, updated: ChatPage, source: String? = null) {
        sourceRevision = source
        val previous = page
        if (updated.refreshing && updated.priority.isEmpty() && updated.recent.isEmpty() &&
            previous != null && (previous.priority.isNotEmpty() || previous.recent.isNotEmpty())) {
            page = previous.copy(catalogState = updated.catalogState, nextCursor = null)
            firstCursor = null
            firstRevision = null
            return
        }
        page = updated
        firstCursor = first.nextCursor
        firstRevision = first.revision
        if (first.nextCursor == null) depth = 1
    }
}

internal class ChatFeedPage : FeedWindow() {
    var error by mutableStateOf<FeedProblem?>(null)
}

internal class ProjectFeedPage {
    var page by mutableStateOf<ProjectPage?>(null)
    var unavailablePins by mutableStateOf(emptySet<String>())
    var error by mutableStateOf<FeedProblem?>(null)
    var next by mutableStateOf<String?>(null)
    var fetch by mutableIntStateOf(0)
    var busy by mutableStateOf(false)
    var settledFetch by mutableIntStateOf(-1)
    var observed = false
    val scroll = LazyListState()
}

internal fun visibleProjects(pins: List<Project>, page: ProjectPage?, query: String): List<Project> {
    val fresh = page?.projects.orEmpty().associateBy(Project::id)
    val pinned = pins.mapNotNull { saved ->
        fresh[saved.id] ?: saved.takeIf { (page == null || page.nextCursor != null) && it.name.contains(query, true) }
    }
    return (pinned + fresh.values).distinctBy(Project::id)
}

internal class SearchFeedPage(val connection: FeedConnection, val query: String) : FeedWindow() {
    var error by mutableStateOf<FeedProblem?>(null)
}

internal fun appendChatFeed(current: ChatPage?, page: ChatPage): ChatPage {
    if (current == null) return page
    val priority = (current.priority + page.priority).distinctBy(Chat::id)
    val activeIds = priority.mapTo(hashSetOf(), Chat::id)
    val recent = (current.recent + page.recent).distinctBy(Chat::id).filterNot { it.id in activeIds }
    return page.copy(priority = priority, recent = recent,
        catalogState = if (current.refreshing) current.catalogState else page.catalogState)
}

/** Rebuild the first page, preserving independently loaded rows and their continuation.
 * A fresh, exhausted source replaces the entire previous window. */
internal fun ChatPage.refreshHead(head: ChatPage, continued: Boolean): ChatPage {
    if (!continued || head.nextCursor == null) return head
    val active = head.priority.mapTo(hashSetOf(), Chat::id)
    val rows = (head.recent + recent).distinctBy(Chat::id).filterNot { it.id in active }
    return head.copy(recent = rows, nextCursor = nextCursor, searchCoverage = searchCoverage)
}

/** Lookup rows deliberately carry no activity or queue authority. */
internal fun Chat.withCatalogMetadata(current: Chat) = copy(
    title = current.title, updatedAt = current.updatedAt, project = current.project,
    projectId = current.projectId, projectMembershipKnown = current.projectMembershipKnown
)

internal fun ChatPage.reconcileRows(requested: List<String>, result: ChatPage, project: String?,
    query: String?): ChatPage {
    if (result.refreshing) return this
    val fresh = result.recent.associateBy(Chat::id)
    fun resolve(row: Chat): Chat? {
        if (row.id !in requested) return row
        // Only a successful, complete, explicitly requested lookup can retire an absent row.
        val current = fresh[row.id] ?: return null
        if (project == PROJECTLESS_FILTER) {
            if (!current.projectMembershipKnown || current.projectId != null || current.project != null) return null
        } else if (project != null && current.projectId != project) return null
        // The PC matches the full name, while summaries and lookup carry only a clipped title.
        // A server-only match remains valid until the next search unless the chat leaves the scope.
        return row.withCatalogMetadata(current).takeIf {
            query == null || !row.matchesCatalogQuery(query) || it.matchesCatalogQuery(query)
        }
    }
    return copy(priority = priority.mapNotNull(::resolve), recent = recent.mapNotNull(::resolve))
}
