package dev.codex.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.snapping.SnapPosition
import androidx.compose.foundation.gestures.snapping.rememberSnapFlingBehavior
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.Dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.withTimeoutOrNull

private enum class ServerBrowseTab { Chats, Projects, History }

@Composable internal fun QuickServerPicker(
    state: ScreenState, controller: MobileController, showTasks: (String, String?) -> Unit, close: () -> Unit
) {
    val title = stringResource(R.string.ui_switch_chat)
    val focus = LocalFocusManager.current
    LaunchedEffect(Unit) { focus.clearFocus() }
    Surface(Modifier.fillMaxSize().testTag("quick-chat-picker").semantics { paneTitle = title },
        color = MaterialTheme.colorScheme.background) {
        Column(Modifier.fillMaxSize().safeDrawingPadding()) {
            if (state.savedServers.size > 1) {
                MultiServerPicker(state, controller, showTasks, close)
            } else {
                PickerHeader(close, tasks = { showTasks(state.serverUrl, null) })
                ChatList(state, { controller.select(it); close() }, controller::moreChats, controller::retry,
                    Modifier.weight(1f), openTask = showTasks)
            }
        }
    }
}

@Composable private fun PickerHeader(close: () -> Unit, browseBack: (() -> Unit)? = null,
    search: (() -> Unit)? = null, tasks: (() -> Unit)? = null) {
    val colors = MaterialTheme.colorScheme
    Box(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp)) {
        Surface(shape = CircleShape, color = colors.surfaceContainer, border = BorderStroke(1.dp, colors.outlineVariant)) {
            IconButton(onClick = browseBack ?: close,
                modifier = Modifier.testTag(if (browseBack != null) "quick-servers-back" else "quick-chat-close")) {
                ChatIcon(ChatGlyph.Back, stringResource(if (browseBack != null) R.string.ui_back_chats else R.string.ui_close_switcher),
                    Modifier.size(26.dp))
            }
        }
        Row(Modifier.align(Alignment.Center).padding(horizontal = if (search == null) 48.dp else 96.dp).clip(CircleShape)
            .clickable(onClickLabel = stringResource(R.string.ui_close_switcher), onClick = close)
            .heightIn(min = 48.dp).padding(horizontal = 12.dp).testTag("chat-switcher"),
            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            Text("Codex", style = MaterialTheme.typography.titleMedium, maxLines = 1, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f, fill = false))
            ChatIcon(ChatGlyph.ChevronDown, modifier = Modifier.size(14.dp))
        }
        if (search != null || tasks != null) {
            Surface(modifier = Modifier.align(Alignment.CenterEnd), shape = CircleShape, color = colors.surfaceContainer,
                border = BorderStroke(1.dp, colors.outlineVariant)) {
                Row {
                    if (tasks != null) IconButton(onClick = tasks, modifier = Modifier.testTag("quick-scheduled-tasks")) {
                        val label = stringResource(R.string.scheduled_tasks_title)
                        ScheduledClock(Modifier.size(24.dp).semantics { contentDescription = label }, colors.onSurface)
                    }
                    if (search != null) IconButton(onClick = search, modifier = Modifier.testTag("quick-search-open")) {
                        ChatIcon(ChatGlyph.Search, stringResource(R.string.ui_search_chats), Modifier.size(25.dp), strokeWidth = 2f)
                    }
                }
            }
        }
    }
}

@Composable private fun PickerSearch(query: String, onChange: (String) -> Unit, dismiss: () -> Unit) {
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { focus.requestFocus() }
    TextField(query, onChange, singleLine = true, placeholder = { Text(stringResource(R.string.ui_search_chats)) },
        leadingIcon = {
            IconButton(onClick = dismiss, modifier = Modifier.testTag("quick-search-close")) {
                ChatIcon(ChatGlyph.Back, stringResource(R.string.ui_back_chats))
            }
        },
        shape = CircleShape,
        colors = TextFieldDefaults.colors(focusedIndicatorColor = Color.Transparent, unfocusedIndicatorColor = Color.Transparent,
            focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer, unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer),
        modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp)
            .focusRequester(focus).testTag("quick-chat-search"))
}

@Composable private fun ColumnScope.MultiServerPicker(state: ScreenState, controller: MobileController,
    showTasks: (String, String?) -> Unit, close: () -> Unit) {
    var browse by remember { mutableStateOf(false) }
    var searching by remember { mutableStateOf(false) }
    var query by remember { mutableStateOf("") }
    var activeFilter by remember { mutableStateOf<String?>(null) }
    var browseServer by remember { mutableStateOf<String?>(null) }
    val activeFilterScroll = rememberLazyListState()
    val browseServerScroll = rememberLazyListState()
    val openChat: (String, Chat) -> Unit = { origin, chat ->
        controller.openServerChat(origin, chat)
        if (origin == state.serverUrl) close()
    }
    fun clearSearch() { searching = false; query = "" }
    BackHandler(browse || searching) { if (browse) browse = false else clearSearch() }
    if (browse) {
        PickerHeader(close, browseBack = { browse = false })
        ServerFilterRow(state, browseServer, browseServerScroll, showAll = false, choose = { browseServer = it })
        val origin = browseServer?.takeIf { it in state.savedServers }
        if (origin == null) {
            Text(stringResource(R.string.quick_servers_choose_pc), modifier = Modifier.padding(16.dp))
        } else key(origin) {
            ScopedServerBrowser(state, controller, origin, openChat, showTasks, Modifier.weight(1f))
        }
    } else {
        if (searching) PickerSearch(query, { query = it }, ::clearSearch)
        else PickerHeader(close, search = { searching = true }, tasks = { showTasks(activeFilter ?: state.serverUrl, null) })
        QuickServerChats(state, controller, activeFilter, activeFilterScroll, { activeFilter = it }, query, openChat, showTasks)
        if (!searching) {
            Surface(onClick = { browse = true }, shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainer,
                border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
                modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 8.dp).testTag("quick-servers-browse")) {
                Row(Modifier.heightIn(min = 48.dp).padding(horizontal = 16.dp), verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    ChatIcon(ChatGlyph.Folder)
                    Text(stringResource(R.string.quick_servers_browse), style = MaterialTheme.typography.bodyLarge, modifier = Modifier.weight(1f))
                    ChatIcon(ChatGlyph.ChevronRight)
                }
            }
        }
    }
    if (state.serverSwitchBusy) LinearProgressIndicator(Modifier.fillMaxWidth())
    if (state.serverSwitchError != null) Text(stringResource(R.string.servers_switch_failed),
        color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(12.dp))
}

@Composable internal fun ServerFilterRow(
    state: ScreenState,
    selected: String?,
    scroll: LazyListState,
    showAll: Boolean,
    choose: (String?) -> Unit,
    sources: Map<String, CrossServerActiveSource> = emptyMap(),
    tagPrefix: String = if (showAll) "quick-server" else "quick-browse"
) {
    LaunchedEffect(selected, state.savedServers) {
        val index = state.savedServers.indexOf(selected)
        if (index >= 0) scroll.animateScrollToItem(index)
        else if (showAll) scroll.scrollToItem(0)
    }
    Row(Modifier.fillMaxWidth().padding(start = 16.dp, top = 4.dp, bottom = 4.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        if (showAll) {
            PickerChip(stringResource(R.string.quick_servers_all), selected == null, "quick-server-all", { choose(null) })
        }
        BoxWithConstraints(Modifier.weight(1f)) {
            val chipWidth = (maxWidth - 16.dp).coerceAtLeast(0.dp)
            LazyRow(Modifier.fillMaxWidth().testTag(if (showAll) "quick-server-filters" else "$tagPrefix-servers"),
                flingBehavior = rememberSnapFlingBehavior(scroll, snapPosition = SnapPosition.Start),
                state = scroll, contentPadding = PaddingValues(end = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                items(state.savedServers, key = { it }) { origin ->
                    val tag = "$tagPrefix-$origin"
                    val status = if (showAll) sources[origin]?.status ?: CrossServerActiveStatus.Loading else null
                    // Give the last selected PC enough trailing space to align with
                    // the start of the strip, without leaving a fragment of its neighbor.
                    val alignLast = origin == selected && origin == state.savedServers.last()
                    Box(if (alignLast) Modifier.fillParentMaxWidth() else Modifier) {
                        PickerChip(state.serverLabel(origin), selected == origin, tag, { choose(origin) },
                            Modifier.widthIn(max = chipWidth), ChatGlyph.Monitor, status)
                    }
                }
            }
        }
    }
}

@Composable private fun PickerChip(
    label: String,
    selected: Boolean,
    tag: String,
    choose: () -> Unit,
    modifier: Modifier = Modifier,
    icon: ChatGlyph? = null,
    status: CrossServerActiveStatus? = null
) {
    val colors = MaterialTheme.colorScheme
    val foreground = if (selected) colors.onSurface else colors.secondary
    val description = when (status) {
        CrossServerActiveStatus.Available -> stringResource(R.string.quick_pc_available)
        CrossServerActiveStatus.Loading -> stringResource(R.string.quick_pc_checking)
        CrossServerActiveStatus.Unavailable -> stringResource(R.string.quick_pc_offline)
        null -> null
    }
    Row(modifier.testTag(tag).clip(CircleShape)
        .background(if (selected) colors.surfaceContainerHighest else Color.Transparent)
        .selectable(selected, role = Role.Tab, onClick = choose)
        .semantics { if (description != null) stateDescription = description }
        .heightIn(min = 44.dp).padding(horizontal = 16.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        if (status != null) {
            val dot = when (status) {
                CrossServerActiveStatus.Available -> if (colors.background.red < .5f) Color(0xFF53AA62) else Color(0xFF27843B)
                CrossServerActiveStatus.Unavailable -> colors.error
                CrossServerActiveStatus.Loading -> colors.outline
            }
            Box(Modifier.size(6.dp).background(dot, CircleShape))
        }
        if (icon != null) ChatIcon(icon, modifier = Modifier.size(16.dp), tint = foreground, strokeWidth = 2f)
        Text(label, style = MaterialTheme.typography.bodyLarge, color = foreground,
            modifier = Modifier.widthIn(max = if (selected) Dp.Infinity else 168.dp),
            maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable private fun ColumnScope.QuickServerChats(
    state: ScreenState,
    controller: MobileController,
    selected: String?,
    filterScroll: LazyListState,
    choose: (String?) -> Unit,
    query: String,
    openChat: (String, Chat) -> Unit,
    openTask: (String, String) -> Unit
) {
    val origins = state.savedServers
    val sources = remember(origins) { mutableStateMapOf<String, CrossServerActiveSource>() }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(lifecycle, origins) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            sources.clear()
            while (true) {
                controller.refreshQuickServerActivity(origins) { next -> sources[next.origin] = next }
                delay(5_000)
            }
        }
    }
    ServerFilterRow(state, selected, filterScroll, showAll = true, choose = choose, sources = sources)
    val visible = origins.filter { selected == null || it == selected }.map { sources[it] ?: CrossServerActiveSource(it) }
    val loading = visible.any { it.status == CrossServerActiveStatus.Loading }
    val unavailable = visible.filter { it.status == CrossServerActiveStatus.Unavailable }
    val rows = groupQuickServerChatRows(visible) { (origin, chat) ->
        chat.matchesCatalogQuery(query) ||
            state.serverLabel(origin).contains(query, true)
    }
    val sections = rememberChatSections(selected, query)
    val list = rememberLazyListState()
    LaunchedEffect(selected, query) { list.scrollToItem(0) }
    val background = MaterialTheme.colorScheme.background
    LazyColumn(Modifier.weight(1f).fillMaxWidth().testTag("quick-active-list").drawWithContent {
        drawContent()
        if (list.canScrollForward) {
            drawRect(Brush.verticalGradient(listOf(background.copy(alpha = 0f), background),
                startY = (size.height - 24.dp.toPx()).coerceAtLeast(0f), endY = size.height))
        }
    }, state = list,
        contentPadding = PaddingValues(bottom = 16.dp)) {
        items(unavailable, key = { "offline-${it.origin}" }) { source ->
            Text(stringResource(R.string.quick_servers_unavailable, state.serverLabel(source.origin)),
                style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp))
        }
        if (query.isNotBlank()) item {
            Text(stringResource(R.string.ui_search_chats_note), style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp))
        }
        chatSections(sections, rows, openTask,
            serverName = { if (selected == null) state.serverLabel(it) else null },
            rowKey = { origin, chat -> "$origin\u0000${chat.id}" }) { origin, chat ->
            ChatRow(chat, origin == state.serverUrl && chat.id == state.selectedId, { openChat(origin, chat) },
                serverName = if (selected == null) state.serverLabel(origin) else null,
                testTag = "quick-chat-$origin-${chat.id}", enabled = !state.serverSwitchBusy)
        }
        if (loading) item { LinearProgressIndicator(Modifier.fillMaxWidth().padding(16.dp)) }
        if (rows.priority.isEmpty() && rows.recent.isEmpty() && !loading && unavailable.size < visible.size) item {
            Text(stringResource(if (query.isBlank()) R.string.ui_chats_empty else R.string.ui_chats_no_matches),
                color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(16.dp))
        }
        if (visible.any { it.activityCoverage == "observed" }) item {
            Text(stringResource(R.string.ui_live_status_note), style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(16.dp))
        }
    }
}

@Composable private fun ScopedServerBrowser(
    state: ScreenState,
    controller: MobileController,
    origin: String,
    openChat: (String, Chat) -> Unit,
    showTasks: (String, String?) -> Unit,
    modifier: Modifier
) {
    var tab by remember { mutableStateOf(ServerBrowseTab.Chats) }
    var project by remember { mutableStateOf<Project?>(null) }
    Column(modifier.fillMaxWidth()) {
        LazyRow(Modifier.fillMaxWidth(), contentPadding = PaddingValues(horizontal = 16.dp, vertical = 4.dp)) {
            listOf(ServerBrowseTab.Chats to R.string.ui_chats, ServerBrowseTab.Projects to R.string.ui_projects,
                ServerBrowseTab.History to R.string.quick_servers_history).forEach { (item, label) ->
                item(key = item.name) {
                    PickerChip(stringResource(label), tab == item, "quick-browse-tab-${item.name}", { tab = item; project = null })
                }
            }
            item(key = "Tasks") {
                PickerChip(stringResource(R.string.scheduled_tasks_short), false, "quick-browse-tab-Tasks",
                    { showTasks(origin, null) })
            }
        }
        if (project != null) TextButton(onClick = { project = null }) {
            ChatIcon(ChatGlyph.Back, modifier = Modifier.padding(end = 6.dp))
            Text(if (project?.id == PROJECTLESS_FILTER) stringResource(R.string.ui_no_project) else project?.name.orEmpty(),
                maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        key(tab, project?.id) {
            ServerBrowsePage(state, controller, origin, tab, project, { project = it }, { openChat(origin, it) },
                openTask = showTasks,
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
    openTask: (String, String) -> Unit,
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
        }, { more(chats?.nextCursor) }, retry, modifier, origin, openTask)
    }
}
