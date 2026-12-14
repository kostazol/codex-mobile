package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.text.style.TextAlign

internal enum class OverviewPage { Chat, Home, Projects, Folder, Search, SearchFolder, History, NewChat }

@Composable internal fun OverviewNavigation(
    state: ScreenState, controller: MobileController, page: OverviewPage,
    navigate: (OverviewPage) -> Unit, back: () -> Unit, select: (String) -> Unit,
    openSettings: () -> Unit, chooseServer: () -> Unit, openActive: () -> Unit,
    showTasks: (String, String?) -> Unit, covered: Boolean
) {
    val colors = overviewColors()
    val focus = LocalFocusManager.current
    val home = page == OverviewPage.Home
    val projects = state.session?.capabilities?.projects == true
    val folder = page == OverviewPage.Folder || page == OverviewPage.SearchFolder
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val homeScroll = rememberScrollState()
    var expanded by rememberSaveable { mutableStateOf<String?>(null) }
    var query by rememberSaveable { mutableStateOf("") }
    val pane = stringResource(R.string.overview_title)
    // Debounced project results must never be shown as the unfiltered home or creation list.
    LaunchedEffect(lifecycle, controller, home, projects) {
        if (home) {
            focus.clearFocus()
            query = ""
            if (projects) lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
                if (controller.state.value.projectQuery.isNotEmpty()) controller.searchProjects("")
                else controller.refreshProjects()
            }
        }
    }
    LaunchedEffect(folder, state.selectedProjectId) {
        // An authoritative 404 returns the coordinator to the catalog, including after a saved selection.
        if (folder && state.selectedProjectId == null) {
            navigate(if (page == OverviewPage.SearchFolder) OverviewPage.Search else OverviewPage.Projects)
        }
        if (state.selectedProjectId != expanded) expanded = null
    }
    val openFolder: (String) -> Unit = {
        focus.clearFocus()
        controller.selectProject(it)
        navigate(if (page == OverviewPage.Search) OverviewPage.SearchFolder else OverviewPage.Folder)
    }
    Surface(Modifier.fillMaxSize().then(if (covered) Modifier.clearAndSetSemantics { } else
        Modifier.testTag("navigation-drawer").semantics { paneTitle = pane }),
        color = if (home) colors.background else MaterialTheme.colorScheme.background,
        contentColor = if (home) colors.text else MaterialTheme.colorScheme.onBackground) {
        Box(Modifier.fillMaxSize().safeDrawingPadding(), contentAlignment = Alignment.TopCenter) {
            Column(Modifier.widthIn(max = 600.dp).fillMaxSize()) {
                when (page) {
                    OverviewPage.Home -> OverviewHome(
                        state, controller, homeScroll, covered, back, openSettings, chooseServer, openActive, showTasks,
                        navigate, select, expanded, toggle = { id ->
                            if (expanded == id) expanded = null
                            else { expanded = id; controller.selectProject(id) }
                        }
                    )
                    OverviewPage.History -> {
                        OverviewHeader(stringResource(R.string.quick_servers_history), back)
                        ChatList(state, select, controller::moreChats, controller::retry, Modifier.weight(1f), openTask = showTasks)
                    }
                    OverviewPage.Search -> OverviewSearch(state, controller, query, {
                        query = it.take(160)
                        if (projects) controller.searchProjects(query)
                    }, back, select, openFolder, showTasks)
                    OverviewPage.Folder, OverviewPage.SearchFolder -> {
                        val id = state.selectedProjectId
                        if (id != null) ProjectFolder(state, id, controller, back, select, showTasks)
                    }
                    OverviewPage.Projects, OverviewPage.NewChat -> {
                        val creating = page == OverviewPage.NewChat
                        OverviewHeader(stringResource(if (creating) R.string.new_chat else R.string.ui_projects), back)
                        if (projects) {
                            ProjectSearchField(state.projectQuery, controller::searchProjects)
                            LazyColumn(Modifier.fillMaxSize().testTag("projects-list"), contentPadding = PaddingValues(12.dp)) {
                                item { SectionLabel(stringResource(if (creating) R.string.overview_pick_project else R.string.ui_work_project)) }
                                projectResults(state, controller, includeProjectless = true, showPins = !creating) { id ->
                                    if (creating) {
                                        focus.clearFocus()
                                        controller.createProjectChat(id)
                                    } else openFolder(id)
                                }
                            }
                        } else Text(stringResource(R.string.ui_projects_update_pc), Modifier.padding(20.dp))
                    }
                    OverviewPage.Chat -> Unit
                }
            }
        }
    }
}

@Composable private fun OverviewHeader(title: String, back: () -> Unit) {
    Box(Modifier.fillMaxWidth().padding(8.dp).heightIn(min = 48.dp)) {
        IconButton(onClick = back, modifier = Modifier.align(Alignment.CenterStart).testTag("overview-back")) {
            ChatIcon(ChatGlyph.Back, stringResource(R.string.overview_back))
        }
        Text(title, modifier = Modifier.align(Alignment.Center).padding(horizontal = 54.dp).semantics { heading() },
            textAlign = TextAlign.Center, style = MaterialTheme.typography.titleMedium, maxLines = 2,
            overflow = TextOverflow.Ellipsis)
    }
}

@Composable private fun ColumnScope.ProjectFolder(
    state: ScreenState, id: String, controller: MobileController, back: () -> Unit,
    select: (String) -> Unit, showTasks: (String, String) -> Unit
) {
    val name = if (id == PROJECTLESS_FILTER) stringResource(R.string.ui_no_project)
        else (state.projects?.projects?.find { it.id == id } ?: overviewProjects(state).find { it.id == id })
            ?.name ?: stringResource(R.string.ui_project)
    Row(Modifier.fillMaxWidth().padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
        IconButton(onClick = back, modifier = Modifier.testTag("project-back")) {
            ChatIcon(ChatGlyph.Back, stringResource(R.string.ui_back_projects))
        }
        Text(name, style = MaterialTheme.typography.titleMedium, maxLines = 2, overflow = TextOverflow.Ellipsis,
            modifier = Modifier.weight(1f).semantics { heading() })
        if (state.session?.capabilities?.createThreads == true) TextButton(
            onClick = { controller.createProjectChat(id) }, enabled = state.chatCreation == null,
            modifier = Modifier.heightIn(min = 48.dp).testTag("project-new-chat")) {
            ChatIcon(ChatGlyph.Plus, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(6.dp))
            Text(stringResource(R.string.new_chat))
        }
    }
    Box(Modifier.weight(1f).testTag("project-chat-list")) {
        ChatList(state.copy(catalog = state.projectChats, catalogCurrent = state.projectChatsCurrent,
            listBusy = state.projectChatsBusy, listError = state.projectChatsError),
            select, controller::moreProjectChats, controller::refreshProjectChats, openTask = showTasks)
    }
}

@Composable private fun ProjectSearchField(query: String, change: (String) -> Unit, combined: Boolean = false) {
    val focus = remember { FocusRequester() }
    TextField(query, change, singleLine = true,
        placeholder = { Text(stringResource(if (combined) R.string.overview_search else R.string.ui_search_projects)) },
        leadingIcon = { ChatIcon(ChatGlyph.Search) },
        trailingIcon = {
            if (query.isNotEmpty()) IconButton(onClick = { change("") },
                modifier = Modifier.testTag(if (combined) "overview-clear" else "clear-project-search")) {
                ChatIcon(ChatGlyph.Close, stringResource(if (combined) R.string.overview_search_clear else R.string.ui_clear_project_search))
            }
        }, shape = RoundedCornerShape(28.dp),
        colors = TextFieldDefaults.colors(focusedIndicatorColor = Color.Transparent, unfocusedIndicatorColor = Color.Transparent,
            focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer, unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer),
        modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp).focusRequester(focus)
            .testTag(if (combined) "overview-query" else "project-search"))
    if (combined) LaunchedEffect(Unit) { focus.requestFocus() }
}

private fun LazyListScope.projectResults(
    state: ScreenState, controller: MobileController, includeProjectless: Boolean, showPins: Boolean = false,
    pick: (String) -> Unit
) {
    if (includeProjectless) item(key = "project-none") {
        TextButton(onClick = { pick(PROJECTLESS_FILTER) },
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("project-none")) {
            Text(stringResource(R.string.ui_no_project), modifier = Modifier.weight(1f), color = MaterialTheme.colorScheme.onSurface)
            ChatIcon(ChatGlyph.ChevronRight, modifier = Modifier.size(16.dp))
        }
    }
    state.projectsError?.let { item { ErrorCard(it, controller::refreshProjects) } }
    items(state.projects?.projects.orEmpty(), key = { "project:${it.id}" }) { project ->
        val colors = overviewColors()
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Row(Modifier.weight(1f).clickable { pick(project.id) }.heightIn(min = 54.dp)
                .padding(horizontal = 10.dp, vertical = 8.dp).testTag("project-${project.id}"),
                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                ChatIcon(ChatGlyph.Folder, tint = colors.accent)
                Text(project.name, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f),
                    maxLines = 2, overflow = TextOverflow.Ellipsis)
            }
            if (showPins) {
                val pinned = state.pinnedProjects.any { it.id == project.id }
                IconToggleButton(checked = pinned,
                    enabled = pinned || (project.canPin() && state.pinnedProjects.size < MAX_PINNED_PROJECTS),
                    onCheckedChange = { controller.setProjectPinned(project, it, state.serverSelectionGeneration) },
                    modifier = Modifier.testTag("project-pin-${project.id}")) {
                    ChatIcon(ChatGlyph.Pin, projectPinLabel(project, pinned), Modifier.size(19.dp),
                        if (pinned) colors.accent else colors.muted)
                }
            }
        }
    }
    if (state.projectsBusy) item { LinearProgressIndicator(Modifier.fillMaxWidth().padding(12.dp)) }
    if (state.projects?.projects?.isEmpty() == true && !state.projectsBusy && state.projectsError == null) item {
        Text(stringResource(if (state.projectQuery.isBlank()) R.string.ui_projects_empty else R.string.ui_projects_no_matches),
            modifier = Modifier.padding(12.dp), color = MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.bodySmall)
    }
    if (state.projects?.nextCursor != null) item {
        TextButton(onClick = controller::moreProjects, enabled = !state.projectsBusy,
            modifier = Modifier.fillMaxWidth().testTag("project-more")) { Text(stringResource(R.string.ui_more_projects)) }
    }
}

@Composable internal fun projectPinLabel(project: Project, pinned: Boolean): String =
    stringResource(if (pinned) R.string.overview_unpin_project else R.string.overview_pin_project, project.name)

@Composable private fun OverviewSearch(
    state: ScreenState, controller: MobileController, query: String, change: (String) -> Unit,
    back: () -> Unit, select: (String) -> Unit, openProject: (String) -> Unit, showTasks: (String, String) -> Unit
) {
    OverviewHeader(stringResource(R.string.overview_search), back)
    ProjectSearchField(query, change, combined = true)
    val sections = rememberChatSections(state.serverUrl, query)
    val rows = remember(state.catalog, state.selectedId, state.activityCurrent, state.activity?.threadId, state.activity?.phase, query) {
        groupChatRows(state.serverUrl, state.catalog?.priority.orEmpty().map { displayChatSummary(state, it) },
            state.catalog?.recent.orEmpty().map { displayChatSummary(state, it) }, query)
    }
    val noProject = stringResource(R.string.ui_no_project)
    key(query) {
        LazyColumn(Modifier.fillMaxSize().testTag("overview-results"), contentPadding = PaddingValues(10.dp)) {
            if (query.isNotBlank() && state.session?.capabilities?.projects == true) {
                item { SectionLabel(stringResource(R.string.ui_projects)) }
                projectResults(state, controller, noProject.contains(query, true), pick = openProject)
            }
            item { SectionLabel(stringResource(R.string.ui_search_chats_note)) }
            state.listError?.let { item { ErrorCard(it, controller::retry) } }
            chatSections(sections, rows, showTasks) { _, chat -> ChatRow(chat, chat.id == state.selectedId, select) }
            if (rows.priority.isEmpty() && rows.recent.isEmpty() && !state.listBusy) item {
                Text(stringResource(R.string.ui_chats_no_matches), Modifier.padding(12.dp))
            }
        }
    }
}
