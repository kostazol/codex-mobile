package dev.codex.mobile

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.snapping.SnapPosition
import androidx.compose.foundation.gestures.snapping.rememberSnapFlingBehavior
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle

@Composable internal fun ConversationFeed(
    state: ScreenState,
    controller: MobileController,
    feed: ConversationFeedState,
    switcher: Boolean,
    closeSwitcher: () -> Unit,
    openSettings: () -> Unit,
    showTasks: (String, String?) -> Unit,
    startDraft: (String?, Project?) -> Unit,
    draftRows: LazyListScope.(String?, String?, String) -> Unit
) {
    val origins = state.savedServers.ifEmpty { listOf(state.serverUrl) }
    val connections = origins.mapNotNull(controller::browseConnection)
    val projectPane = feed.projects
    val folder = feed.folder?.takeIf { it.connection in connections }
    val filter = feed.selected.takeIf { it in origins && origins.size > 1 }
    val origin = folder?.origin ?: projectPane?.origin?.takeIf { it in origins } ?: filter ?: origins.singleOrNull()
    val connection = origin?.let(controller::browseConnection)
    val contextProject = folder?.project
    val input = folder?.chats ?: feed.chats
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(lifecycle, feed, connections) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            feed.retainConnections(connections.toSet())
            controller.observeQuickServerActivity(connections) { key, page -> feed.catalogs[key] = page }
        }
    }
    val sources = connections.filter { it in feed.catalogs }.associateTo(mutableMapOf()) {
        it.origin to feed.catalogs.getValue(it).asSource(it.origin)
    }
    // The active catalog may already be available when the user enters Projects.
    if (sources[state.serverUrl] == null && state.catalogCurrent) {
        state.catalog?.let { page ->
            sources[state.serverUrl] = page.asFeedSource(state.serverUrl)
        }
    }
    val newest = { newestProjectSource(origins, filter, sources) }
    val pane = stringResource(R.string.ui_chats)
    val focus = LocalFocusManager.current
    Surface(Modifier.fillMaxSize()
        .testTag(if (switcher) "quick-chat-picker" else "navigation-drawer")
        .semantics { paneTitle = pane }, color = MaterialTheme.colorScheme.background) {
        Box(Modifier.fillMaxSize().safeDrawingPadding().imePadding(), contentAlignment = Alignment.TopCenter) {
            Box(Modifier.widthIn(max = 680.dp).fillMaxSize()) {
                Column(Modifier.fillMaxSize().testTag("quick-chat-viewport")) {
                    when {
                        folder != null && !input.searching -> FeedLayerHeader(
                            stringResource(R.string.feed_folder_title, state.serverLabel(folder.origin), folder.project.feedName()),
                            { feed.back() }, input::showSearch
                        )
                        projectPane != null && folder == null -> FeedLayerHeader(stringResource(R.string.ui_projects), { feed.back() })
                        !input.searching -> FeedHeader(
                            tasks = { (filter ?: origins.singleOrNull() ?: state.serverUrl).let { showTasks(it, null) } },
                            projects = { feed.openProjects(newest(), origins) }, search = input::showSearch,
                            settings = openSettings, close = closeSwitcher.takeIf { state.selectedId != null },
                            switcher = switcher
                        )
                    }
                    if (input.searching && (projectPane == null || folder != null)) {
                        FeedSearchField(input, back = { feed.back() }, submit = {
                            if (connection != null && input.query.isNotBlank()) {
                                input.remote = SearchFeedPage(connection, input.query.trim())
                            }
                        })
                        if (folder != null) Text(
                            stringResource(R.string.feed_folder_title, state.serverLabel(folder.origin), folder.project.feedName()),
                            Modifier.padding(horizontal = 16.dp, vertical = 6.dp), style = MaterialTheme.typography.bodyMedium
                        )
                    }
                    if (folder == null && origins.size > 1) {
                        if (projectPane == null) {
                            ServerFilterRow(state, filter, feed.filterScroll, showAll = true, choose = {
                                if (it != filter) {
                                    input.remote = null
                                    feed.selected = it
                                }
                            }, sources = sources)
                        } else {
                            ServerFilterRow(state, origin, projectPane.filterScroll, showAll = false, choose = {
                                if (it != null) projectPane.origin = it
                            }, sources = sources, tagPrefix = "quick-browse", showStatus = true)
                        }
                    }
                    if (projectPane != null && folder == null) {
                        if (connection != null) ProjectFeed(state, controller, projectPane, connection, openSettings) {
                            focus.clearFocus()
                            feed.folder = FeedFolder(connection, it)
                        }
                    } else {
                        ChatFeed(
                            state, controller, input, sources, origins, connection, folder, connection?.let { feed.catalogs[it]?.page },
                            openChat = { pc, chat ->
                                if (connections.any { it.origin == pc && it == controller.browseConnection(pc) }) {
                                    focus.clearFocus()
                                    controller.openServerChat(pc, chat)
                                }
                            },
                            showTasks = showTasks,
                            openSettings = openSettings,
                            older = { feed.selected = newest() },
                            openProjects = { feed.openProjects(origin ?: newest(), origins, input.query) },
                            onFolderUnavailable = {
                                if (folder != null && feed.folder === folder && projectPane != null) {
                                    projectPane.lists[folder.connection to projectPane.query.trim()]?.let {
                                        it.next = null
                                        it.fetch++
                                    }
                                    feed.folder = null
                                }
                            },
                            modifier = Modifier.weight(1f),
                            draftRows = draftRows
                        )
                    }
                    if (state.serverSwitchBusy) LinearProgressIndicator(Modifier.fillMaxWidth())
                    if (state.serverSwitchError != null) Text(stringResource(R.string.servers_switch_failed),
                        color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(12.dp))
                }
                FloatingActionButton(
                    onClick = { focus.clearFocus(); startDraft(origin, contextProject) },
                    modifier = Modifier.align(Alignment.BottomEnd).padding(16.dp).size(56.dp).testTag("feed-new-chat"),
                    shape = CircleShape,
                    containerColor = MaterialTheme.colorScheme.primary,
                    contentColor = MaterialTheme.colorScheme.onPrimary
                ) { ChatIcon(ChatGlyph.Plus, stringResource(R.string.new_chat), Modifier.size(26.dp)) }
            }
        }
    }
}

@Composable private fun FeedHeader(tasks: () -> Unit, projects: () -> Unit, search: () -> Unit,
    settings: () -> Unit, close: (() -> Unit)?, switcher: Boolean) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 6.dp).testTag("remote-header"),
        verticalAlignment = Alignment.CenterVertically) {
        FeedIcons {
            IconButton(tasks, Modifier.size(48.dp).testTag("quick-scheduled-tasks")) {
                val label = stringResource(R.string.scheduled_tasks_title)
                ScheduledClock(Modifier.size(24.dp).semantics { contentDescription = label }, MaterialTheme.colorScheme.onSurface)
            }
            IconButton(projects, Modifier.size(48.dp).testTag("drawer-projects")) {
                ChatIcon(ChatGlyph.Folder, stringResource(R.string.ui_projects), Modifier.size(24.dp))
            }
        }
        Box(Modifier.weight(1f), contentAlignment = Alignment.Center) {
            if (close == null) Text(stringResource(R.string.ui_chats),
                style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
            else TextButton(close, Modifier.heightIn(min = 48.dp).testTag("quick-chat-close"),
                contentPadding = PaddingValues(horizontal = 4.dp)) {
                Text(stringResource(R.string.ui_chats), style = MaterialTheme.typography.titleMedium,
                    modifier = Modifier.semantics { heading() })
                if (switcher) ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.ui_close_switcher), Modifier.size(14.dp))
            }
        }
        FeedIcons {
            IconButton(search, Modifier.size(48.dp).testTag("quick-search-open")) {
                ChatIcon(ChatGlyph.Search, stringResource(R.string.ui_search_chats), Modifier.size(24.dp))
            }
            IconButton(settings, Modifier.size(48.dp).testTag("drawer-settings")) {
                ChatIcon(ChatGlyph.Settings, stringResource(R.string.feed_settings), Modifier.size(24.dp))
            }
        }
    }
}

@Composable private fun FeedIcons(content: @Composable RowScope.() -> Unit) {
    val colors = MaterialTheme.colorScheme
    Surface(shape = CircleShape, color = colors.surfaceContainer, border = BorderStroke(1.dp, colors.outlineVariant)) {
        Row(content = content)
    }
}

@Composable private fun FeedLayerHeader(title: String, back: () -> Unit, search: (() -> Unit)? = null) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 6.dp).testTag("remote-header"),
        verticalAlignment = Alignment.CenterVertically) {
        IconButton(back, Modifier.size(48.dp).testTag("overview-back")) {
            ChatIcon(ChatGlyph.Back, stringResource(R.string.ui_back_chats))
        }
        Text(title, style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f).semantics { heading() })
        if (search != null) IconButton(search, Modifier.size(48.dp).testTag("quick-search-open")) {
            ChatIcon(ChatGlyph.Search, stringResource(R.string.ui_search_chats))
        }
    }
}

@Composable private fun FeedSearchField(input: FeedInput, back: () -> Unit, submit: () -> Unit) {
    val focus = remember { FocusRequester() }
    val focusManager = LocalFocusManager.current
    LaunchedEffect(input) {
        if (input.focusSearch) {
            input.focusSearch = false
            focus.requestFocus()
        }
    }
    TextField(input.query, input::changeQuery, singleLine = true,
        placeholder = { Text(stringResource(R.string.ui_search_chats)) },
        leadingIcon = {
            IconButton(onClick = { focusManager.clearFocus(); back() }, modifier = Modifier.testTag("quick-search-close")) {
                ChatIcon(ChatGlyph.Back, stringResource(R.string.ui_back_chats))
            }
        },
        trailingIcon = {
            if (input.query.isNotEmpty()) IconButton(onClick = { input.changeQuery("") }) {
                ChatIcon(ChatGlyph.Close, stringResource(R.string.feed_clear_search))
            }
        },
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
        keyboardActions = KeyboardActions(onSearch = { focusManager.clearFocus(); submit() }),
        shape = CircleShape,
        colors = TextFieldDefaults.colors(focusedIndicatorColor = Color.Transparent, unfocusedIndicatorColor = Color.Transparent,
            focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer, unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer),
        modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 6.dp)
            .focusRequester(focus).testTag("quick-chat-search"))
}

@Composable internal fun ServerFilterRow(
    state: ScreenState,
    selected: String?,
    scroll: LazyListState,
    showAll: Boolean,
    choose: (String?) -> Unit,
    sources: Map<String, CrossServerActiveSource> = emptyMap(),
    tagPrefix: String = if (showAll) "quick-server" else "quick-browse",
    showStatus: Boolean = showAll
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
                    val status = if (showStatus) sources[origin]?.status ?: CrossServerActiveStatus.Loading else null
                    // Give the last selected PC enough trailing space to align with
                    // the start of the strip, without leaving a fragment of its neighbor.
                    val alignLast = origin == selected && origin == state.savedServers.last()
                    Box(if (alignLast) Modifier.fillParentMaxWidth() else Modifier) {
                        PickerChip(state.serverLabel(origin), selected == origin, tag, { choose(origin) },
                            Modifier.widthIn(max = chipWidth), ChatGlyph.Monitor, status,
                            problem = sources[origin]?.problem.takeIf { showStatus })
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
    status: CrossServerActiveStatus? = null,
    problem: FeedProblem? = null
) {
    val colors = MaterialTheme.colorScheme
    val foreground = if (selected) colors.onSurface else colors.secondary
    val description = when (status) {
        CrossServerActiveStatus.Available -> stringResource(R.string.quick_pc_available)
        CrossServerActiveStatus.Loading -> stringResource(R.string.quick_pc_checking)
        CrossServerActiveStatus.Unavailable -> if (problem == null || problem == FeedProblem.Offline)
            stringResource(R.string.quick_pc_offline) else problem.message(label)
        null -> null
    }
    Row(modifier.testTag(tag).clip(CircleShape)
        .background(if (selected) colors.surfaceContainerHighest else Color.Transparent)
        .selectable(selected, role = Role.Tab, onClick = choose)
        .semantics { if (description != null) stateDescription = description }
        .heightIn(min = 48.dp).padding(horizontal = 16.dp),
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
