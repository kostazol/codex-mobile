package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withTimeoutOrNull

@Composable internal fun FeedProblem.message(pc: String, search: Boolean = false): String = when (this) {
    FeedProblem.Offline -> if (search) stringResource(R.string.feed_search_offline)
        else stringResource(R.string.quick_servers_unavailable, pc)
    FeedProblem.Busy -> stringResource(R.string.feed_busy, pc)
    FeedProblem.Revoked -> stringResource(R.string.feed_revoked, pc)
    FeedProblem.IdentityChanged -> stringResource(R.string.feed_identity_changed, pc)
    FeedProblem.Access -> stringResource(R.string.feed_access, pc)
    FeedProblem.Unavailable -> stringResource(R.string.feed_unavailable, pc)
    FeedProblem.Unsupported -> stringResource(R.string.feed_search_unsupported)
    FeedProblem.Incomplete -> if (search) stringResource(R.string.feed_search_incomplete)
        else stringResource(R.string.quick_servers_browse_failed, pc)
}

@Composable private fun CatalogProblem(problem: FeedProblem, pc: String, openSettings: (() -> Unit)?,
    search: Boolean = false, retry: (() -> Unit)? = null) {
    val message = problem.message(pc, search)
    when {
        problem == FeedProblem.Revoked || problem == FeedProblem.IdentityChanged -> {
            if (openSettings != null) ErrorCard(message, openSettings, actionLabel = stringResource(R.string.feed_settings))
            else Text(message, Modifier.padding(16.dp), color = MaterialTheme.colorScheme.error)
        }
        retry != null && problem != FeedProblem.Unsupported -> ErrorCard(message, retry)
        else -> Text(message, Modifier.padding(horizontal = 16.dp, vertical = 6.dp),
            color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable internal fun Project.feedName(): String =
    if (id == PROJECTLESS_FILTER) stringResource(R.string.ui_no_project) else name

@Composable internal fun ProjectFeed(
    state: ScreenState, controller: MobileController, projects: FeedProjects, connection: FeedConnection,
    openSettings: (() -> Unit)? = null, openFolder: (Project) -> Unit
) {
    val query = projects.query.trim()
    val page = remember(projects, connection, query) {
        projects.lists.keys.removeAll { it.second.isNotEmpty() && it.second != query }
        projects.lists.getOrPut(connection to query, ::ProjectFeedPage)
    }
    val pins = remember(connection, state.pinnedProjects) { mutableStateOf(controller.browsePins(connection)) }
    LaunchedEffect(page, page.fetch) {
        val request = page.fetch
        if (page.settledFetch == request) return@LaunchedEffect
        page.busy = true
        page.error = null
        try {
            if (query.isNotBlank() && page.next == null) delay(240)
            val result = withTimeoutOrNull(8_000) {
                controller.quickServerProjects(connection.origin, page.next, query)
            } ?: throw java.net.SocketTimeoutException()
            currentCoroutineContext().ensureActive()
            if (controller.browseConnection(connection.origin) != connection || page.fetch != request) return@LaunchedEffect
            page.page = if (page.next == null) result else result.copy(
                projects = (page.page?.projects.orEmpty() + result.projects).distinctBy(Project::id))
            pins.value = controller.refreshPinNames(connection, result.projects)
            page.settledFetch = request
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            currentCoroutineContext().ensureActive()
            if (controller.browseConnection(connection.origin) != connection || page.fetch != request) return@LaunchedEffect
            page.error = error.feedProblem()
            page.settledFetch = request
        } finally {
            page.busy = false
        }
    }
    ProjectSearchField(projects.query, { projects.query = it.take(160) })
    val explicitNoProject = stringResource(R.string.ui_no_project)
    ObserveProjectNames(controller, connection, page, query, pins)
    val visible = visibleProjects(pins.value.filterNot { it.id in page.unavailablePins }, page.page, query)
    LazyColumn(Modifier.fillMaxSize().testTag("projects-list"), state = page.scroll,
        contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 88.dp)) {
        page.error?.let { problem -> item {
            CatalogProblem(problem, state.serverLabel(connection.origin), openSettings) {
                page.next = null
                page.fetch++
            }
        } }
        if (query.isEmpty() || explicitNoProject.contains(query, true)) item(key = "project-none") {
            ProjectFeedRow(Project(PROJECTLESS_FILTER, explicitNoProject), false, openFolder)
        }
        items(visible, key = { "project:${it.id}" }) { project ->
            val pinned = pins.value.any { it.id == project.id }
            ProjectFeedRow(project, pinned, openFolder) {
                pins.value = controller.setBrowsePin(connection, project, it)
            }
        }
        if (page.busy) item { LinearProgressIndicator(Modifier.fillMaxWidth().padding(12.dp)) }
        if (page.page != null && visible.isEmpty() && !page.busy && page.error == null) item {
            Text(stringResource(if (query.isEmpty()) R.string.ui_projects_empty else R.string.ui_projects_no_matches),
                Modifier.padding(12.dp), color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        page.page?.nextCursor?.let { cursor ->
            item {
                TextButton(onClick = { page.next = cursor; page.fetch++ }, enabled = !page.busy && page.error == null,
                    modifier = Modifier.fillMaxWidth().testTag("project-more")) { Text(stringResource(R.string.ui_more_projects)) }
            }
        }
    }
}

@Composable private fun ProjectFeedRow(project: Project, pinned: Boolean, openFolder: (Project) -> Unit,
    pin: ((Boolean) -> Unit)? = null) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Row(Modifier.weight(1f).clickable { openFolder(project) }.heightIn(min = 54.dp)
            .padding(horizontal = 10.dp, vertical = 8.dp)
            .testTag(if (project.id == PROJECTLESS_FILTER) "project-none" else "project-${project.id}"),
            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            ChatIcon(ChatGlyph.Folder, tint = MaterialTheme.colorScheme.secondary)
            Text(project.feedName(), style = MaterialTheme.typography.bodyLarge, modifier = Modifier.weight(1f),
                maxLines = 2, overflow = TextOverflow.Ellipsis)
            ChatIcon(ChatGlyph.ChevronRight, modifier = Modifier.size(16.dp))
        }
        if (pin != null) IconToggleButton(pinned, onCheckedChange = pin, enabled = pinned || project.canPin(),
            modifier = Modifier.size(48.dp).testTag("project-pin-${project.id}")) {
            ChatIcon(ChatGlyph.Pin, projectPinLabel(project, pinned), Modifier.size(19.dp),
                if (pinned) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.secondary)
        }
    }
}

@Composable internal fun ChatFeed(
    state: ScreenState,
    controller: MobileController,
    newChats: NewChatDraftState,
    input: FeedInput,
    sources: Map<String, CrossServerActiveSource>,
    origins: List<String>,
    connection: FeedConnection?,
    selectedFolder: FeedFolder?,
    firstPage: ChatPage?,
    openChat: (String, Chat) -> Unit,
    showTasks: (String, String) -> Unit,
    openSettings: () -> Unit,
    older: () -> Unit,
    openProjects: () -> Unit,
    onFolderUnavailable: () -> Unit,
    modifier: Modifier
) {
    val query = input.query.trim()
    val origin = connection?.origin
    val folder = selectedFolder?.project
    val history = connection?.let { input.history.getOrPut(it, ::ChatFeedPage) }
    val remote = input.remote?.takeIf { it.connection == connection && it.query == query }
    if (connection != null && history != null) {
        LoadChatFeedPage(controller, connection, folder, history, firstPage, onFolderUnavailable)
    }
    if (remote != null) LoadSearchFeedPage(controller, remote, folder?.id, firstPage)
    val focus = LocalFocusManager.current
    if (connection != null && query.isNotEmpty()) {
        if (remote == null) {
            TextButton(onClick = { focus.clearFocus(); input.remote = SearchFeedPage(connection, query) },
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(horizontal = 12.dp)
                    .testTag("feed-search-remote")) {
                Text(if (folder == null) stringResource(R.string.feed_search_pc, state.serverLabel(connection.origin))
                    else stringResource(R.string.feed_search_folder), modifier = Modifier.weight(1f))
                ChatIcon(ChatGlyph.ChevronRight, modifier = Modifier.size(16.dp))
            }
        } else {
            Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(if (folder == null) stringResource(R.string.feed_results_pc, state.serverLabel(connection.origin))
                    else stringResource(R.string.feed_results_folder),
                    modifier = Modifier.weight(1f).testTag("feed-search-scope"), style = MaterialTheme.typography.bodyMedium)
                TextButton({ input.remote = null }, Modifier.testTag("feed-search-local")) {
                    Text(stringResource(R.string.feed_loaded_results))
                }
            }
            if (remote.busy) LinearProgressIndicator(Modifier.fillMaxWidth().testTag("feed-search-progress"))
        }
    }
    val scroll = input.views.getOrPut(Triple(connection, query, remote != null), ::FeedScroll)
    if (history != null) {
        ObserveChatWindow(controller, connection, selectedFolder, remote ?: history, firstPage, scroll, onFolderUnavailable)
    }
    val sections = rememberChatSections(origin, query, scroll)
    val visibleSources = origins.map { sources[it] ?: CrossServerActiveSource(it) }
    val unavailable = visibleSources.filter { it.status == CrossServerActiveStatus.Unavailable }
    val activeCatalog = folder == null && origin == state.serverUrl
    val savedPage = state.catalog.takeIf { activeCatalog }
    val retainedChat = state.selectedChat.takeIf { activeCatalog && state.retainedHistory }
    val page = history?.page ?: savedPage
    val observed = origin?.let(sources::get)?.takeIf { it.status == CrossServerActiveStatus.Available }
    val localDrafts = newChats.matchingDrafts(origin, folder?.id, query, state.serverNames)
    val boundThreads = localDrafts.mapNotNull { draft -> draft.thread?.id?.let { draft.destination.origin to it } }.toSet()
    fun withoutLocalDraft(chats: List<Chat>) = if (origin == null) chats else chats.filterNot { (origin to it.id) in boundThreads }
    val allRows = remember(visibleSources, state.serverNames, query, boundThreads) {
        groupQuickServerChatRows(visibleSources) { (pc, chat) ->
            (pc to chat.id) !in boundThreads && (chat.matchesCatalogQuery(query) || state.serverLabel(pc).contains(query, ignoreCase = true))
        }
    }
    val rows = if (origin == null) allRows else {
        val selected = remote?.page
        if (remote == null && folder == null) groupChatRows(origin, withoutLocalDraft(page?.priority ?: observed?.chats.orEmpty()),
            withoutLocalDraft((page?.recent ?: observed?.recent.orEmpty()) +
                listOfNotNull(retainedChat.takeIf { page == null }))
                .distinctBy(Chat::id).sortedByDescending(Chat::updatedAt), query)
        else if (remote == null) {
            val activity = (observed?.recent.orEmpty() + observed?.chats.orEmpty()).associateBy(Chat::id)
            fun addActivity(chat: Chat): Chat = activity[chat.id]?.let { chat.copy(phase = it.phase, queued = it.queued) } ?: chat
            groupChatRows(origin, withoutLocalDraft(page?.priority.orEmpty()).map(::addActivity),
                withoutLocalDraft(page?.recent.orEmpty()).map(::addActivity), query)
        }
        else groupChatRows(origin, withoutLocalDraft(selected?.priority.orEmpty()), withoutLocalDraft(selected?.recent.orEmpty()))
    }
    val visibleSourceChats = (rows.priority + rows.recent).flatMap { row ->
        (listOf(row.chat) + row.runs).map { row.origin to it.id }
    }.toSet()
    val localShortcuts = newChats.matchingShortcuts(origin, folder?.id, query, state.serverNames, visibleSourceChats)
    // Keep a newly accepted shortcut until the corresponding catalog row is
    // represented in the feed, even when a different window has caught up first.
    val catalogChats = if (origin == null) visibleSources.filter { it.status == CrossServerActiveStatus.Available && !it.refreshing }
        .flatMap { source -> (source.chats + source.recent).map { source.origin to it.id } }
    else {
        val sourcePage = if (remote != null) remote.page else page
        val sourceChats = when {
            sourcePage != null && !sourcePage.refreshing -> sourcePage.priority + sourcePage.recent
            remote == null && folder == null && sourcePage == null && observed != null && !observed.refreshing -> observed.chats + observed.recent
            else -> emptyList()
        }
        sourceChats.map { origin to it.id }
    }
    val representedCatalogChats = visibleSourceChats.intersect(catalogChats.toSet())
    LaunchedEffect(representedCatalogChats, newChats.shortcuts) {
        if (newChats.shortcuts.isNotEmpty()) controller.confirmNewChatCatalogRows(representedCatalogChats)
    }
    val loading = if (origin == null) visibleSources.any { it.status == CrossServerActiveStatus.Loading }
        else history?.busy == true || (page == null && history?.error == null)
    val refreshing = when {
        remote != null -> remote.page?.refreshing == true
        origin == null -> visibleSources.any { it.refreshing }
        else -> page?.refreshing == true
    }
    // A failed transcript read says nothing about the health of the PC catalog.
    val problem = history?.error ?: origin?.let(sources::get)?.problem.takeIf { folder == null }
    val savedOffline = problem == FeedProblem.Offline && (page != null || retainedChat != null)
    if (remote == null && savedOffline) {
        Text(stringResource(R.string.ui_chats_offline), color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp).testTag("feed-offline-status"))
    } else if (refreshing && remote?.error == null && (remote != null || problem == null)) {
        Text(stringResource(R.string.feed_catalog_refreshing), style = MaterialTheme.typography.labelMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp).testTag("feed-catalog-refreshing"))
    }
    LazyColumn(modifier.fillMaxWidth().testTag(if (origins.size > 1) "quick-active-list" else "chat-list"), state = scroll.list,
        contentPadding = PaddingValues(bottom = 88.dp)) {
        if (origin == null) items(unavailable, key = { "offline-${it.origin}" }) { source ->
            CatalogProblem(source.problem ?: FeedProblem.Unavailable, state.serverLabel(source.origin), openSettings)
        }
        if (remote == null && problem != null && origin != null && history != null && (!savedOffline || history.error != null)) item {
            CatalogProblem(problem, state.serverLabel(origin), openSettings) {
                if (history.error == null) history.next = null
                history.fetch++
            }
        }
        remote?.error?.let { failure -> item {
            CatalogProblem(failure, state.serverLabel(remote.connection.origin), openSettings, search = true) {
                input.remote = SearchFeedPage(remote.connection, remote.query)
            }
        } }
        newChatDraftRows(newChats, localDrafts, localShortcuts, origin, folder?.id, controller::resumeNewChatDraft, state.serverNames)
        if (remote == null) {
            if (query.isNotEmpty() && folder == null) item(key = "feed-matching-projects") {
                TextButton(openProjects, modifier = Modifier.padding(horizontal = 12.dp).testTag("feed-matching-projects")) {
                    Text(stringResource(R.string.feed_matching_projects))
                }
            }
        }
        chatSections(sections, rows, showTasks,
            serverName = { if (origin == null) state.serverLabel(it) else null },
            rowKey = { pc, chat -> "$pc\u0000${chat.id}" },
            folderHistory = folder != null) { pc, chat ->
            val selected = pc == state.serverUrl && chat.id == state.selectedId
            ChatRow(chat, selected = selected, select = {
                val provisional = if (origin == null) sources[pc]?.refreshing == true else refreshing
                val summary = if (!provisional) chat else state.selectedChat?.takeIf { selected }
                    ?: chat.copy(projectId = null, projectMembershipKnown = false)
                openChat(pc, summary)
            },
                serverName = if (origin == null) state.serverLabel(pc) else null,
                testTag = if (origins.size > 1) "quick-chat-$pc-${chat.id}" else "chat-${chat.id}",
                enabled = !state.serverSwitchBusy, folderCalendar = sections.takeIf { folder != null })
        }
        if (remote == null && loading) item { LinearProgressIndicator(Modifier.fillMaxWidth().padding(16.dp)) }
        val exhausted = if (remote == null) {
            !loading && problem == null && (origin != null || unavailable.size < visibleSources.size)
        } else remote.page?.searchCoverage == "complete" && !remote.busy && remote.error == null
        if (rows.priority.isEmpty() && rows.recent.isEmpty() && localDrafts.isEmpty() && localShortcuts.isEmpty() && exhausted && !refreshing) item {
            Text(stringResource(when {
                remote != null && folder != null -> R.string.feed_no_matches_folder
                remote != null -> R.string.feed_no_matches_pc
                query.isEmpty() -> R.string.ui_chats_empty
                else -> R.string.ui_chats_no_matches
            }),
                color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(16.dp))
        }
        if (origin == null && remote == null && origins.isNotEmpty()) item {
            TextButton(older, modifier = Modifier.padding(horizontal = 12.dp).testTag("feed-older-by-pc")) {
                Text(stringResource(R.string.feed_older_by_pc))
            }
        }
        if (remote == null && history != null && page?.nextCursor != null) item {
            TextButton(onClick = { history.next = page.nextCursor; history.fetch++ },
                enabled = !history.busy && history.error == null,
                modifier = Modifier.padding(horizontal = 12.dp).testTag("load-more-chats")) {
                Text(stringResource(R.string.ui_more_chats))
            }
        }
        if (remote != null && !remote.busy && remote.page?.nextCursor != null) item {
            TextButton(onClick = { remote.next = remote.page?.nextCursor; remote.fetch++ },
                modifier = Modifier.padding(horizontal = 12.dp).testTag("feed-search-more")) {
                Text(stringResource(R.string.feed_search_more))
            }
        }
    }
}

@Composable private fun LoadChatFeedPage(controller: MobileController, connection: FeedConnection, folder: Project?,
    history: ChatFeedPage, firstPage: ChatPage?, onFolderUnavailable: () -> Unit) {
    LaunchedEffect(history, history.fetch) {
        val request = history.fetch
        if (history.settledFetch == request) return@LaunchedEffect
        history.busy = true
        history.error = null
        try {
            val (first, page) = withTimeoutOrNull(8_000) {
                history.requestedPage { cursor ->
                    check(controller.browseConnection(connection.origin) == connection && history.fetch == request)
                    firstPage?.takeIf { folder == null && request == 0 }
                        ?: controller.quickServerChats(connection.origin, folder?.id, cursor)
                }
            } ?: throw java.net.SocketTimeoutException()
            currentCoroutineContext().ensureActive()
            if (controller.browseConnection(connection.origin) == connection && history.fetch == request) {
                history.publishRequested(first, page, firstPage?.revision)
                history.settledFetch = request
            }
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            currentCoroutineContext().ensureActive()
            if (controller.browseConnection(connection.origin) != connection || history.fetch != request) return@LaunchedEffect
            if (history.restartExpiredPage(error)) return@LaunchedEffect
            if (error.isProjectUnavailable()) onFolderUnavailable() else history.error = error.feedProblem()
            history.settledFetch = request
        } finally {
            history.busy = false
        }
    }
}

@Composable private fun LoadSearchFeedPage(controller: MobileController, remote: SearchFeedPage, project: String?, firstPage: ChatPage?) {
    LaunchedEffect(remote, remote.fetch) {
        val request = remote.fetch
        if (remote.settledFetch == request) return@LaunchedEffect
        remote.busy = true
        remote.error = null
        try {
            val (first, next) = remote.requestedPage { cursor ->
                check(remote.fetch == request)
                controller.readSearchMatches(remote, project, cursor)
            }
            currentCoroutineContext().ensureActive()
            if (controller.browseConnection(remote.connection.origin) != remote.connection || remote.fetch != request)
                return@LaunchedEffect
            remote.publishRequested(first, next, firstPage?.revision)
            if (next.searchCoverage == "incomplete") remote.error = FeedProblem.Incomplete
            remote.settledFetch = request
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            currentCoroutineContext().ensureActive()
            if (controller.browseConnection(remote.connection.origin) != remote.connection || remote.fetch != request)
                return@LaunchedEffect
            if (remote.restartExpiredPage(error)) return@LaunchedEffect
            remote.error = error.feedProblem(search = true)
            remote.settledFetch = request
        } finally {
            remote.busy = false
        }
    }
}
