package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.withTimeoutOrNull

private enum class ServerBrowseTab { Chats, Projects, History }

@Composable internal fun QuickServerPicker(
    state: ScreenState,
    controller: MobileController,
    close: () -> Unit,
    modifier: Modifier = Modifier
) {
    var browse by remember { mutableStateOf(false) }
    var activeFilter by remember { mutableStateOf<String?>(null) }
    var browseServer by remember { mutableStateOf<String?>(null) }
    val activeFilterScroll = rememberLazyListState()
    val browseServerScroll = rememberLazyListState()
    val openChat: (String, Chat) -> Unit = { origin, chat ->
        controller.openServerChat(origin, chat)
        if (origin == state.serverUrl) close()
    }
    Column(modifier.fillMaxWidth()) {
        if (browse) {
            TextButton(onClick = { browse = false }, modifier = Modifier.testTag("quick-servers-back")) {
                ChatIcon(ChatGlyph.Back, modifier = Modifier.padding(end = 6.dp))
                Text(stringResource(R.string.quick_servers_active))
            }
            ServerFilterRow(state, browseServer, browseServerScroll, showAll = false, choose = { browseServer = it })
            val origin = browseServer?.takeIf { it in state.savedServers }
            if (origin == null) {
                Text(stringResource(R.string.quick_servers_choose_pc), modifier = Modifier.padding(16.dp))
            } else key(origin) {
                ScopedServerBrowser(state, controller, origin, openChat, Modifier.weight(1f))
            }
        } else {
            ServerFilterRow(state, activeFilter, activeFilterScroll, showAll = true, choose = { activeFilter = it })
            QuickServerChats(state, controller, activeFilter, openChat, Modifier.weight(1f))
            HorizontalDivider()
            TextButton(onClick = { browse = true }, modifier = Modifier.fillMaxWidth().testTag("quick-servers-browse")) {
                Text(stringResource(R.string.quick_servers_browse), modifier = Modifier.weight(1f))
                ChatIcon(ChatGlyph.ChevronDown)
            }
        }
        if (state.serverSwitchBusy) LinearProgressIndicator(Modifier.fillMaxWidth())
        if (state.serverSwitchError != null) Text(stringResource(R.string.servers_switch_failed),
            color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(12.dp))
    }
}

@Composable private fun ServerFilterRow(state: ScreenState, selected: String?, scroll: LazyListState, showAll: Boolean, choose: (String?) -> Unit) {
    LazyRow(Modifier.fillMaxWidth().testTag(if (showAll) "quick-server-filters" else "quick-browse-servers"),
        state = scroll, contentPadding = PaddingValues(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        if (showAll) item(key = "all") {
            FilterChip(selected == null, { choose(null) }, { Text(stringResource(R.string.quick_servers_all)) },
                modifier = Modifier.testTag("quick-server-all"))
        }
        items(state.savedServers, key = { it }) { origin ->
            FilterChip(selected == origin, { choose(origin) }, {
                Text(state.serverLabel(origin), modifier = Modifier.widthIn(max = 176.dp), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }, modifier = Modifier.testTag(if (showAll) "quick-server-$origin" else "quick-browse-$origin"))
        }
    }
}

@Composable private fun QuickServerChats(
    state: ScreenState,
    controller: MobileController,
    selected: String?,
    openChat: (String, Chat) -> Unit,
    modifier: Modifier
) {
    val origins = state.savedServers
    val sources = remember(origins) { mutableStateMapOf<String, CrossServerActiveSource>() }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(lifecycle, origins) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            sources.clear()
            while (true) {
                controller.refreshQuickServerActivity(origins) { next ->
                    sources[next.origin] = next
                }
                delay(5_000)
            }
        }
    }
    val visible = origins.filter { selected == null || it == selected }.map { sources[it] ?: CrossServerActiveSource(it) }
    val rows = quickServerChatRows(visible)
    val loading = visible.any { it.status == CrossServerActiveStatus.Loading }
    val unavailable = visible.filter { it.status == CrossServerActiveStatus.Unavailable }
    val rowKey: (Pair<String, Chat>) -> String = { (origin, chat) -> "$origin\u0000${chat.id}" }
    LazyColumn(modifier.fillMaxWidth().testTag("quick-active-list"), contentPadding = PaddingValues(horizontal = 12.dp)) {
        item(key = "quick-servers-active") { SectionLabel(stringResource(R.string.quick_servers_active)) }
        items(unavailable, key = { "offline-${it.origin}" }) { source ->
            Text(stringResource(R.string.quick_servers_unavailable, state.serverLabel(source.origin)),
                color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(10.dp))
        }
        items(rows.active, key = rowKey) { (origin, chat) -> QuickServerChatRow(state, origin, chat, openChat) }
        if (loading) item { LinearProgressIndicator(Modifier.fillMaxWidth().padding(10.dp)) }
        if (rows.active.isEmpty() && !loading && unavailable.size < visible.size) item {
            Text(stringResource(R.string.quick_servers_no_active), modifier = Modifier.padding(10.dp))
        }
        if (rows.recent.isNotEmpty()) {
            item(key = "quick-servers-recent") { SectionLabel(stringResource(R.string.ui_recent), Modifier.testTag("quick-servers-recent")) }
            items(rows.recent, key = rowKey) { (origin, chat) -> QuickServerChatRow(state, origin, chat, openChat) }
        }
        if (visible.any { it.activityCoverage == "observed" }) item {
            Text(stringResource(R.string.ui_live_status_note), style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(10.dp))
        }
    }
}

@Composable private fun QuickServerChatRow(state: ScreenState, origin: String, chat: Chat, openChat: (String, Chat) -> Unit) {
    ChatRow(chat, origin == state.serverUrl && chat.id == state.selectedId, { openChat(origin, chat) },
        serverName = state.serverLabel(origin), testTag = "quick-chat-$origin-${chat.id}", enabled = !state.serverSwitchBusy)
}

@Composable private fun ScopedServerBrowser(
    state: ScreenState,
    controller: MobileController,
    origin: String,
    openChat: (String, Chat) -> Unit,
    modifier: Modifier
) {
    var tab by remember { mutableStateOf(ServerBrowseTab.Chats) }
    var project by remember { mutableStateOf<Project?>(null) }
    Column(modifier.fillMaxWidth()) {
        Row(Modifier.padding(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            listOf(ServerBrowseTab.Chats to R.string.ui_chats, ServerBrowseTab.Projects to R.string.ui_projects,
                ServerBrowseTab.History to R.string.quick_servers_history).forEach { (item, label) ->
                FilterChip(tab == item, { tab = item; project = null }, { Text(stringResource(label)) },
                    modifier = Modifier.testTag("quick-browse-tab-${item.name}"))
            }
        }
        if (project != null) TextButton(onClick = { project = null }) {
            ChatIcon(ChatGlyph.Back, modifier = Modifier.padding(end = 6.dp))
            Text(if (project?.id == PROJECTLESS_FILTER) stringResource(R.string.ui_no_project) else project?.name.orEmpty(),
                maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        key(tab, project?.id) {
            ServerBrowsePage(state, controller, origin, tab, project, { project = it }, { openChat(origin, it) },
                onProjectUnavailable = { id -> if (tab == ServerBrowseTab.Projects && project?.id == id) project = null },
                modifier = Modifier.weight(1f))
        }
    }
}

@Composable private fun ServerBrowsePage(
    state: ScreenState,
    controller: MobileController,
    origin: String,
    tab: ServerBrowseTab,
    project: Project?,
    selectProject: (Project) -> Unit,
    selectChat: (Chat) -> Unit,
    onProjectUnavailable: (String) -> Unit,
    modifier: Modifier
) {
    val listProjects = tab == ServerBrowseTab.Projects && project == null
    val olderEnabled = tab != ServerBrowseTab.Chats
    var chats by remember { mutableStateOf<ChatPage?>(null) }
    var projects by remember { mutableStateOf<ProjectPage?>(null) }
    var cursor by remember { mutableStateOf<String?>(null) }
    var read by remember { mutableIntStateOf(0) }
    var loading by remember { mutableStateOf(true) }
    var failed by remember { mutableStateOf(false) }
    val more = { next: String? -> if (!loading && !failed && next != null) { cursor = next; loading = true; read++ } }
    val retry = { if (!loading) { cursor = null; loading = true; read++ } }
    LaunchedEffect(read) {
        failed = false
        try {
            if (listProjects) {
                val next = checkNotNull(withTimeoutOrNull(8_000) { controller.quickServerProjects(origin, cursor) })
                projects = if (cursor == null) next else next.copy(projects = (projects?.projects.orEmpty() + next.projects).distinctBy { it.id })
            } else {
                val next = checkNotNull(withTimeoutOrNull(8_000) { controller.quickServerChats(origin, project?.id, cursor) })
                val recent = (if (cursor != null) chats?.recent.orEmpty() else emptyList()) + next.recent
                val priorityIds = next.priority.map { it.id }.toSet()
                chats = next.copy(priority = next.priority.takeIf { project != null }.orEmpty(),
                    recent = recent.distinctBy { it.id }.filterNot { it.id in priorityIds }, nextCursor = next.nextCursor.takeIf { olderEnabled })
            }
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            if (project != null && project.id != PROJECTLESS_FILTER && error.isProjectUnavailable()) {
                onProjectUnavailable(project.id)
            } else {
                failed = true
            }
        } finally {
            loading = false
        }
    }
    val error = stringResource(R.string.quick_servers_browse_failed, state.serverLabel(origin)).takeIf { failed }
    if (listProjects) {
        LazyColumn(modifier.fillMaxWidth().testTag("quick-browse-projects"), contentPadding = PaddingValues(horizontal = 12.dp)) {
            error?.let { item { ErrorCard(it, retry) } }
            item {
                TextButton(onClick = { selectProject(Project(PROJECTLESS_FILTER, "")) }, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.ui_no_project), modifier = Modifier.weight(1f))
                }
            }
            items(projects?.projects.orEmpty(), key = { it.id }) { row ->
                Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { selectProject(row) }
                    .padding(horizontal = 10.dp).testTag("quick-project-${row.id}"), verticalAlignment = Alignment.CenterVertically) {
                    Text(row.name, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
            }
            if (loading) item { LinearProgressIndicator(Modifier.fillMaxWidth().padding(10.dp)) }
            if (projects?.projects?.isEmpty() == true) item { Text(stringResource(R.string.ui_projects_empty), modifier = Modifier.padding(10.dp)) }
            projects?.nextCursor?.let { next ->
                item { TextButton(onClick = { more(next) }, enabled = !loading && !failed) { Text(stringResource(R.string.ui_more_projects)) } }
            }
        }
    } else {
        val pageState = state.copy(catalog = chats, catalogCurrent = !failed, listBusy = loading || failed, listError = error,
            selectedId = state.selectedId.takeIf { state.serverUrl == origin }, selectedChatSummary = null,
            projectChats = null, activity = null)
        ChatList(pageState, { id ->
            if (!state.serverSwitchBusy) (chats?.priority.orEmpty() + chats?.recent.orEmpty()).find { it.id == id }?.let(selectChat)
        }, { more(chats?.nextCursor) }, retry, modifier)
    }
}
