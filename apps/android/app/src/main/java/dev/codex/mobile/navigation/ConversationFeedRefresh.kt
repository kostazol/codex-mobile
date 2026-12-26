package dev.codex.mobile

import androidx.compose.runtime.*
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

internal suspend fun MobileController.readSearchMatches(search: SearchFeedPage, folderId: String?, from: String?): ChatPage {
    val visited = hashSetOf<String?>()
    var cursor = from
    while (visited.add(cursor)) {
        check(browseConnection(search.connection.origin) == search.connection)
        val page = withTimeoutOrNull(12_000) {
            quickServerSearch(search.connection.origin, folderId, search.query, cursor)
        } ?: throw java.net.SocketTimeoutException()
        if (page.nextCursor == null || page.priority.isNotEmpty() || page.recent.isNotEmpty()) return page
        cursor = page.nextCursor
    }
    throw ApiFailure(502, "Repeated search cursor.", code = "thread_search_incomplete")
}

/** Re-read only the loaded project window and any pins outside it. Each continuation
 * belongs to the revision returned by the first page. Do not mix catalog revisions. */
private suspend fun MobileController.projectWindow(connection: FeedConnection, query: String,
    count: Int, wanted: Set<String>, previous: String?): Pair<ProjectPage, List<Project>>? {
    val first = quickServerProjects(connection.origin, null, query)
    if (previous == first.revision) return null
    var window = first
    var cursor = first.nextCursor
    val known = first.projects.associateByTo(linkedMapOf(), Project::id)
    val visited = hashSetOf<String>()
    while (cursor != null && visited.size < 19 && visited.add(cursor) &&
        (known.size < count || !known.keys.containsAll(wanted))) {
        check(browseConnection(connection.origin) == connection)
        val next = quickServerProjects(connection.origin, cursor, query)
        if (known.size < count) window = window.copy(projects = window.projects + next.projects, nextCursor = next.nextCursor)
        known.putAll(next.projects.associateBy(Project::id))
        cursor = next.nextCursor
    }
    check(cursor == null || known.keys.containsAll(wanted) && known.size >= count)
    return window to known.values.toList()
}

@Composable internal fun ObserveProjectNames(controller: MobileController, connection: FeedConnection,
    window: ProjectFeedPage, query: String, pins: MutableState<List<Project>>) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val request = window.fetch
    val ready = !window.busy && window.error == null && window.page != null && window.settledFetch == request
    LaunchedEffect(lifecycle, window, request, ready) {
        if (!ready) return@LaunchedEffect
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            var revision: String? = null
            val loaded = window.page?.projects.orEmpty().mapTo(hashSetOf(), Project::id)
            val wait = !window.observed && (query.isNotBlank() || pins.value.all { it.id in loaded })
            window.observed = true
            if (wait) delay(30_000)
            while (window.fetch == request && controller.browseConnection(connection.origin) == connection) {
                try {
                    val wanted = if (query.isBlank()) pins.value.mapTo(hashSetOf(), Project::id) else emptySet()
                    val result = withTimeoutOrNull(8_000) {
                        controller.projectWindow(connection, query, window.page?.projects.orEmpty().size, wanted, revision)
                    }
                    currentCoroutineContext().ensureActive()
                    if (result != null && window.fetch == request && controller.browseConnection(connection.origin) == connection) {
                        revision = result.first.revision
                        window.page = result.first
                        window.unavailablePins = wanted - result.second.map(Project::id).toSet()
                        pins.value = controller.refreshPinNames(connection, result.second)
                    }
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (_: Exception) {
                    // Keep the readable window until a complete refresh succeeds.
                }
                delay(30_000)
            }
        }
    }
}

/** Live events refresh the first page. A scope-specific read also discovers new
 * matches outside that page, including in an empty open folder or search. */
@Composable internal fun ObserveChatWindow(controller: MobileController, connection: FeedConnection,
    folder: FeedFolder?, window: FeedWindow, firstPage: ChatPage?, scroll: FeedScroll, unavailable: () -> Unit) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val head by rememberUpdatedState(firstPage)
    val closeFolder by rememberUpdatedState(unavailable)
    val request = window.fetch
    val search = window as? SearchFeedPage
    val ready = !window.busy && window.settledFetch == request &&
        (window.page != null || window is ChatFeedPage ||
            search?.error in setOf(FeedProblem.Offline, FeedProblem.Busy, FeedProblem.Unavailable, FeedProblem.Access))
    val projectId = folder?.project?.id
    LaunchedEffect(lifecycle, window, request, ready, scroll) {
        if (!ready) return@LaunchedEffect
        fun current() = window.fetch == request && !window.busy &&
            controller.browseConnection(connection.origin) == connection
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            if (window.continued) launch {
                val prefix = "${connection.origin}\u0000"
                snapshotFlow {
                    scroll.list.layoutInfo.visibleItemsInfo.mapNotNull { item ->
                        (item.key as? String)?.takeIf { it.startsWith(prefix) }?.removePrefix(prefix)
                    }
                }.collectLatest { visible ->
                    delay(350)
                    while (current() && window.continued) {
                        val page = window.page ?: break
                        val ids = page.lookupIds(visible)
                        if (ids.isEmpty()) break
                        try {
                            val result = withTimeoutOrNull(8_000) { controller.quickServerLookup(connection, ids) }
                            currentCoroutineContext().ensureActive()
                            if (result != null && !result.refreshing && current() && window.page === page) {
                                window.page = page.reconcileRows(ids, result, projectId, search?.query)
                                if (projectId != null && result.recent.any { it.projectId == null && !it.projectMembershipKnown }) {
                                    if (window is ChatFeedPage) {
                                        window.next = null
                                        window.error = FeedProblem.Incomplete
                                    }
                                    if (search != null) search.error = FeedProblem.Incomplete
                                }
                            }
                        } catch (cancelled: CancellationException) {
                            throw cancelled
                        } catch (error: Exception) {
                            // Older servers still refresh the first page. A failure is not proof of removal.
                            if (error is ApiFailure && error.status in setOf(404, 501)) break
                        }
                        delay(15_000)
                    }
                }
            }
            if (folder != null && projectId != null && projectId != PROJECTLESS_FILTER) launch {
                var previous: String? = null
                while (current()) {
                    delay(15_000)
                    try {
                        val result = withTimeoutOrNull(8_000) {
                            controller.projectWindow(connection, "", 0, setOf(projectId), previous)
                        } ?: continue
                        currentCoroutineContext().ensureActive()
                        if (current()) {
                            previous = result.first.revision
                            result.second.find { it.id == projectId }?.let { folder.project = it }
                            controller.refreshPinNames(connection, result.second)
                        }
                    } catch (cancelled: CancellationException) {
                        throw cancelled
                    } catch (_: Exception) {
                        // Only the exact folder route can confirm project_unavailable.
                    }
                }
            }
            val scoped = search != null || folder != null
            var refresh = window.observed
            window.observed = true
            var revision = window.sourceRevision
            while (current()) {
                if (refresh) {
                    val snapshot = head
                    revision = snapshot?.revision
                    try {
                        val refreshed = withTimeoutOrNull(if (search == null) 8_000L else 12_000L) {
                            suspend fun read(cursor: String?): ChatPage {
                                check(current())
                                return if (search != null) controller.readSearchMatches(search, projectId, cursor)
                                else controller.quickServerChats(connection.origin, projectId, cursor)
                            }
                            val first = if (scoped) read(null) else snapshot ?: return@withTimeoutOrNull null
                            // Legacy unfiltered cursors are native history cursors. New ones pin a snapshot.
                            val updated = if (!scoped && first.catalogState == null)
                                window.page?.refreshHead(first, window.continued) ?: first
                            else window.refreshScope(first) { read(it) }
                            first to updated
                        }
                        currentCoroutineContext().ensureActive()
                        if (refreshed != null && current()) {
                            val (first, updated) = refreshed
                            if (search != null)
                                search.error = FeedProblem.Incomplete.takeIf { updated.searchCoverage == "incomplete" }
                            if (window is ChatFeedPage) window.error = null
                            window.publishRefresh(first, updated, revision)
                            if (!first.refreshing && folder != null && projectId != PROJECTLESS_FILTER) {
                                (first.priority + first.recent).find { it.projectId == projectId }?.project?.let {
                                    folder.project = folder.project.copy(name = it)
                                }
                            }
                        }
                    } catch (cancelled: CancellationException) {
                        throw cancelled
                    } catch (error: Exception) {
                        currentCoroutineContext().ensureActive()
                        if (!current()) break
                        if (error.isProjectUnavailable()) closeFolder()
                        else if (scoped) {
                            // Keep the readable page and its exact connection while refreshing.
                            if (search != null) search.error = error.feedProblem(search = true)
                            else if (window is ChatFeedPage) {
                                window.next = null
                                window.error = error.feedProblem()
                            }
                        }
                    }
                }
                refresh = window.awaitRefreshSignal(revision, scoped) { head?.revision }
            }
        }
    }
}

/** Watch only the unfiltered revision. Search pages have their own cursors and revisions,
 * so a completed scope read must never trigger the next one. */
internal suspend fun FeedWindow.awaitRefreshSignal(revision: String?, scoped: Boolean, head: () -> String?): Boolean {
    val interval = when {
        scoped && page?.refreshing == true -> 5_000L
        this is SearchFeedPage -> 30_000L
        else -> 15_000L
    }
    val changed = withTimeoutOrNull(interval) {
        snapshotFlow(head).first { it != null && it != revision }
    }
    if (changed != null && (scoped || continued)) delay(500)
    return scoped || changed != null || sourceRevision != head()
}

internal fun ChatPage.lookupIds(visible: List<String>): List<String> {
    val rows = (priority + recent).mapTo(linkedSetOf(), Chat::id)
    return (visible.filter { it in rows } + rows).distinct().take(50)
}
