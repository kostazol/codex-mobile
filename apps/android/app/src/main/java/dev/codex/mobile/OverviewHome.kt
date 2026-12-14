package dev.codex.mobile

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive

@Composable internal fun OverviewHome(
    state: ScreenState, controller: MobileController, scroll: ScrollState, covered: Boolean,
    close: () -> Unit, openSettings: () -> Unit, chooseServer: () -> Unit, openActive: () -> Unit,
    showTasks: (String, String?) -> Unit, navigate: (OverviewPage) -> Unit, select: (String) -> Unit,
    expanded: String?, toggle: (String) -> Unit
) {
    val colors = overviewColors()
    val canList = state.session?.capabilities?.projects == true
    val canCreate = canList && state.session?.capabilities?.createThreads == true
    val origins = state.savedServers.filter { it != state.serverUrl }
    val others = remember(origins) { mutableStateMapOf<String, CrossServerActiveSource>() }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val current = state.catalogCurrent && state.catalog != null && state.listError == null
    val desktop by controller.desktopApplicationState.collectAsStateWithLifecycle()
    LaunchedEffect(controller, lifecycle, origins, covered) {
        if (!covered && origins.isNotEmpty()) lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            others.clear()
            while (isActive) {
                controller.refreshQuickServerActivity(origins) { others[it.origin] = it }
                delay(15_000)
            }
        }
    }
    LaunchedEffect(controller, lifecycle, current, covered) {
        if (current && !covered) lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            try {
                while (isActive) {
                    controller.desktopApplicationActions.refresh()
                    delay(30_000)
                }
            } finally { controller.desktopApplicationActions.stop() }
        }
    }
    val sources = origins.map { others[it] ?: CrossServerActiveSource(it) }
    val summary = remember(state.catalog, current, state.selectedId, state.activityCurrent,
        state.activity?.threadId, state.activity?.phase, sources) { overviewSummary(state, sources) }
    val sections = rememberChatSections(state.serverUrl, "")
    val running = desktop.status?.takeIf { it.supported && !desktop.error && !desktop.uncertain && !desktop.requested }?.running
    val connection = when {
        state.listError != null -> R.string.quick_pc_offline
        !current -> R.string.quick_pc_checking
        running == true -> R.string.overview_desktop_running
        running == false -> R.string.overview_desktop_stopped
        else -> R.string.quick_pc_available
    }
    Column(Modifier.fillMaxSize()) {
        OverviewTop(state, connection, current, close, chooseServer, { navigate(OverviewPage.Search) }, openSettings)
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            val projectArea = maxHeight * .55f
            val recentOffset = if (maxHeight >= 340.dp && maxHeight >= maxWidth) {
                if (summary.recent.size == OVERVIEW_RECENT_LIMIT)
                    projectArea - OverviewRecentRowMinHeight - OverviewRecentDividerHeight else projectArea
            } else 0.dp
            val titleHeight = with(LocalDensity.current) { (MaterialTheme.typography.titleSmall.lineHeight * 2f).toDp() }
            val rowHeight = maxOf(48.dp, titleHeight)
            val projectLimit = overviewProjectCapacity(projectArea, rowHeight)
            Column(Modifier.fillMaxSize().verticalScroll(scroll).padding(horizontal = 16.dp, vertical = 6.dp)) {
                Column(Modifier.fillMaxWidth().heightIn(min = recentOffset)) {
                    if (state.catalog != null && !current) {
                        val offline = state.listError != null || state.freshness == "Offline · saved view"
                        OverviewNote(stringResource(if (offline) R.string.ui_chats_offline else R.string.ui_chats_checking))
                    }
                    state.listError?.let { ErrorCard(it, controller::retry) }
                    if (canList) {
                        val page = state.projects?.takeIf { state.projectQuery.isEmpty() }
                        val count = page?.takeIf { it.nextCursor == null && state.projectsError == null }?.projects?.size
                        OverviewHeading(stringResource(R.string.ui_projects),
                            if (count != null && count > 0) stringResource(R.string.overview_all_projects, count)
                            else stringResource(R.string.quick_servers_all), "drawer-projects") {
                            navigate(OverviewPage.Projects)
                        }
                        val ordered = remember(page, state.catalog, state.pinnedProjects, state.projectsError) {
                            overviewProjects(state)
                        }
                        val visible = ordered.take(projectLimit)
                        val openProject = ordered.firstOrNull { it.id == expanded && expanded == state.selectedProjectId }
                        val entries = if (openProject != null && openProject !in visible)
                            visible.dropLast(1) + openProject else visible
                        if (entries.isNotEmpty()) OverviewCard {
                            entries.forEachIndexed { index, project ->
                                key(project.id) {
                                    if (index > 0) HorizontalDivider(Modifier.padding(horizontal = 6.dp), color = colors.border)
                                    val pinned = state.pinnedProjects.any { it.id == project.id }
                                    val open = openProject?.id == project.id
                                    ProjectPreview(project, summary.projectStatus[project.id], open, rowHeight,
                                        { toggle(project.id) }, pinned,
                                        if (pinned || (project.canPin() && state.pinnedProjects.size < MAX_PINNED_PROJECTS))
                                            ({ controller.setProjectPinned(project, !pinned, state.serverSelectionGeneration) }) else null,
                                        if (canCreate && state.chatCreation == null) ({ controller.createProjectChat(project.id) }) else null)
                                    if (open) Column(Modifier.padding(start = 26.dp, end = 4.dp)) {
                                        state.projectChatsError?.let { ErrorCard(it, controller::refreshProjectChats) }
                                        if (state.projectChats == null && state.projectChatsBusy) {
                                            LinearProgressIndicator(Modifier.fillMaxWidth().padding(12.dp), color = colors.accent)
                                        }
                                        val rows = overviewProjectRows(state)
                                        if (state.projectChats != null && rows.isEmpty()) OverviewNote(stringResource(R.string.ui_chats_empty))
                                        if (state.projectChats != null && !state.projectChatsCurrent && rows.isNotEmpty())
                                            OverviewNote(stringResource(if (state.projectChatsError != null) R.string.ui_chats_offline else R.string.ui_chats_checking))
                                        OverviewRows(rows, sections, true, state.projectChatsCurrent, select, showTasks)
                                        TextButton(onClick = { navigate(OverviewPage.Folder) },
                                            modifier = Modifier.heightIn(min = 48.dp).testTag("overview-all-${project.id}")) {
                                            Text(stringResource(R.string.overview_all_chats), color = colors.accent, fontSize = 13.sp)
                                            Spacer(Modifier.width(5.dp))
                                            ChatIcon(ChatGlyph.Forward, modifier = Modifier.size(15.dp), tint = colors.accent)
                                        }
                                    }
                                }
                            }
                        } else if (state.projectsBusy) {
                            LinearProgressIndicator(Modifier.fillMaxWidth().padding(vertical = 8.dp), color = colors.accent)
                        } else if (state.projectsError == null && page != null) {
                            OverviewNote(stringResource(if (page.projects.isEmpty()) R.string.ui_projects_empty else R.string.overview_pin_hint))
                        }
                        state.projectsError?.let { ErrorCard(it, controller::refreshProjects) }
                    }
                }
                OverviewHeading(stringResource(R.string.overview_recent), stringResource(R.string.quick_servers_history),
                    "drawer-chats") { navigate(OverviewPage.History) }
                summary.prompt?.let { prompt ->
                    WaitingPrompt(prompt) { select(prompt.id) }
                    if (summary.recent.isNotEmpty()) Spacer(Modifier.height(6.dp))
                }
                if (summary.recent.isNotEmpty()) OverviewCard {
                    OverviewRows(summary.recent, sections, false, current, select, showTasks)
                } else if (state.catalog != null && summary.prompt == null) OverviewNote(stringResource(R.string.ui_chats_empty))
                Spacer(Modifier.height(12.dp))
            }
            if (state.catalog == null && state.listBusy) FloatingReadLoading(stringResource(R.string.ui_loading_chats),
                Modifier.align(Alignment.Center).testTag("chats-initial-loading"))
        }
        OverviewFooter(summary.activeCount, openActive, { showTasks(state.serverUrl, null) },
            if (canCreate) ({ navigate(OverviewPage.NewChat) }) else null)
    }
}

@Composable private fun OverviewTop(
    state: ScreenState, connection: Int, current: Boolean, close: () -> Unit,
    chooseServer: () -> Unit, search: () -> Unit, settings: () -> Unit
) {
    val colors = overviewColors()
    val multiple = state.savedServers.size > 1
    val chatOpen = state.selectedId != null
    Row(Modifier.fillMaxWidth().padding(start = if (chatOpen) 2.dp else 16.dp, end = 6.dp, top = 7.dp, bottom = 5.dp)
        .testTag("remote-header"), verticalAlignment = Alignment.CenterVertically) {
        if (chatOpen) IconButton(onClick = close) {
            ChatIcon(ChatGlyph.Back, stringResource(R.string.ui_close_chats), tint = colors.text)
        }
        Row(Modifier.weight(1f).heightIn(min = 48.dp).clip(RoundedCornerShape(14.dp)).testTag("drawer-servers")
            .then(if (multiple) Modifier.clickable(role = Role.Button, onClickLabel = stringResource(R.string.servers_title),
                onClick = chooseServer) else Modifier), verticalAlignment = Alignment.CenterVertically) {
            if (!chatOpen) {
                Box(Modifier.size(44.dp).background(colors.symbol, CircleShape), contentAlignment = Alignment.Center) {
                    ChatIcon(ChatGlyph.Monitor, modifier = Modifier.size(21.dp), tint = colors.accent)
                }
                Spacer(Modifier.width(10.dp))
            }
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(state.serverLabel(state.serverUrl), modifier = Modifier.weight(1f, fill = false),
                        maxLines = 1, overflow = TextOverflow.Ellipsis, color = colors.text,
                        style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
                    if (multiple) ChatIcon(ChatGlyph.ChevronDown, modifier = Modifier.padding(start = 5.dp).size(16.dp),
                        tint = colors.text)
                }
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                    Box(Modifier.size(7.dp).background(if (current) colors.accent else colors.muted, CircleShape))
                    Text(stringResource(connection), color = colors.muted, style = MaterialTheme.typography.bodySmall,
                        maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.testTag("overview-connection"))
                }
            }
        }
        IconButton(onClick = search, modifier = Modifier.testTag("overview-search")) {
            ChatIcon(ChatGlyph.Search, stringResource(R.string.overview_search), tint = colors.text)
        }
        IconButton(onClick = settings, modifier = Modifier.testTag("drawer-settings")) {
            ChatIcon(ChatGlyph.Settings, stringResource(R.string.ui_settings), tint = colors.text)
        }
    }
}

@Composable private fun WaitingPrompt(chat: Chat, open: () -> Unit) {
    val colors = overviewColors()
    Surface(onClick = open, modifier = Modifier.fillMaxWidth().testTag("chat-${chat.id}"),
        color = colors.tint, shape = RoundedCornerShape(19.dp),
        border = BorderStroke(1.dp, lerp(colors.surface, colors.accent, .22f))) {
        Row(Modifier.padding(horizontal = 14.dp, vertical = 13.dp), verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(11.dp)) {
            Box(Modifier.size(44.dp).background(colors.symbol, CircleShape), contentAlignment = Alignment.Center) {
                ChatIcon(ChatGlyph.Question, modifier = Modifier.size(21.dp), tint = colors.accent)
            }
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(if (chat.project.isNullOrBlank()) stringResource(R.string.overview_waiting)
                    else stringResource(R.string.overview_waiting_project, chat.project),
                    color = colors.accent, style = MaterialTheme.typography.labelMedium, fontWeight = FontWeight.SemiBold,
                    maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(chat.title, color = colors.text, style = MaterialTheme.typography.titleSmall, maxLines = 2,
                    overflow = TextOverflow.Ellipsis)
            }
            ChatIcon(ChatGlyph.Forward, modifier = Modifier.size(18.dp), tint = colors.accent)
        }
    }
}

@Composable private fun OverviewCard(content: @Composable ColumnScope.() -> Unit) {
    val colors = overviewColors()
    Surface(Modifier.fillMaxWidth(), shape = RoundedCornerShape(19.dp), color = colors.surface,
        contentColor = colors.text, border = BorderStroke(1.dp, colors.border)) { Column(content = content) }
}

@Composable private fun OverviewHeading(title: String, action: String, tag: String, open: () -> Unit) {
    val colors = overviewColors()
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(horizontal = 3.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Text(title, Modifier.weight(1f).semantics { heading() }, color = colors.text,
            style = MaterialTheme.typography.titleSmall, fontSize = 15.sp)
        Row(Modifier.heightIn(min = 48.dp).clickable(onClick = open, role = Role.Button)
            .testTag(tag).padding(start = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(action, color = colors.accent, style = MaterialTheme.typography.labelMedium)
            ChatIcon(ChatGlyph.ChevronRight, modifier = Modifier.size(15.dp), tint = colors.accent)
        }
    }
}

@Composable private fun OverviewNote(text: String) {
    Text(text, Modifier.padding(12.dp), color = overviewColors().muted, style = MaterialTheme.typography.bodySmall)
}

@Composable private fun ProjectPreview(
    project: Project, status: Chat?, expanded: Boolean, rowHeight: Dp, toggle: () -> Unit,
    pinned: Boolean, togglePin: (() -> Unit)?, create: (() -> Unit)?
) {
    val colors = overviewColors()
    val action = stringResource(if (expanded) R.string.ui_collapse_named else R.string.ui_expand_named, project.name)
    Row(Modifier.fillMaxWidth().padding(horizontal = 5.dp, vertical = 2.dp)
        .background(if (expanded) colors.tint else colors.surface, RoundedCornerShape(14.dp)),
        verticalAlignment = Alignment.CenterVertically) {
        Row(Modifier.weight(1f).combinedClickable(role = Role.Button, onClickLabel = action, onClick = toggle,
            onLongClickLabel = projectPinLabel(project, pinned), onLongClick = togglePin)
            .heightIn(min = rowHeight).padding(start = 8.dp, end = 4.dp).testTag("overview-project-${project.id}"),
            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Box(Modifier.size(33.dp).background(if (expanded) colors.symbol else colors.background, RoundedCornerShape(11.dp)),
                contentAlignment = Alignment.Center) {
                ChatIcon(if (pinned) ChatGlyph.Pin else ChatGlyph.Folder, modifier = Modifier.size(18.dp),
                    tint = if (pinned || expanded) colors.accent else colors.muted)
            }
            Text(project.name, Modifier.weight(1f), style = MaterialTheme.typography.titleSmall, maxLines = 2,
                color = if (expanded) colors.accent else colors.text, overflow = TextOverflow.Ellipsis)
            if (status != null) OverviewStatus(status)
            ChatIcon(ChatGlyph.ChevronDown, modifier = Modifier.size(15.dp).rotate(if (expanded) 180f else 0f), tint = colors.muted)
        }
        if (create != null) IconButton(onClick = create, modifier = Modifier.testTag("overview-new-${project.id}")) {
            ChatIcon(ChatGlyph.Plus, stringResource(R.string.overview_new_in, project.name), Modifier.size(19.dp), colors.muted)
        }
    }
}

@Composable private fun OverviewFooter(count: Int?, active: () -> Unit, tasks: () -> Unit, create: (() -> Unit)?) {
    val colors = overviewColors()
    Surface(color = colors.surface, contentColor = colors.text) {
        Column {
            HorizontalDivider(color = colors.border)
            val stacked = LocalDensity.current.fontScale > 1.18f
            Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 7.dp),
                horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                @Composable fun label(icon: @Composable () -> Unit, text: String) {
                    if (stacked) Column(horizontalAlignment = Alignment.CenterHorizontally) {
                        icon()
                        Text(text, style = MaterialTheme.typography.labelMedium)
                    } else Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                        icon()
                        Text(text, style = MaterialTheme.typography.labelLarge)
                    }
                }
                TextButton(onClick = active, colors = ButtonDefaults.textButtonColors(contentColor = colors.text),
                    modifier = Modifier.weight(1.35f, fill = false).heightIn(min = 48.dp).testTag("chat-switcher"),
                    contentPadding = PaddingValues(4.dp)) {
                    label({ ChatIcon(ChatGlyph.Pulse, modifier = Modifier.size(20.dp), tint = colors.accent) },
                        if (count != null && count > 0) stringResource(R.string.overview_active_count, count)
                        else stringResource(R.string.overview_active))
                }
                TextButton(onClick = tasks, colors = ButtonDefaults.textButtonColors(contentColor = colors.text),
                    modifier = Modifier.weight(1f, fill = false).heightIn(min = 48.dp).testTag("drawer-scheduled-tasks"),
                    contentPadding = PaddingValues(4.dp)) {
                    label({ ScheduledClock(Modifier.size(18.dp), tint = colors.text) }, stringResource(R.string.overview_tasks))
                }
                if (create != null) Button(onClick = create, shape = RoundedCornerShape(16.dp),
                    colors = ButtonDefaults.buttonColors(containerColor = colors.accent, contentColor = colors.onAccent),
                    contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
                    modifier = Modifier.weight(.94f, fill = false).heightIn(min = 48.dp).testTag("overview-new-chat")) {
                    label({ ChatIcon(ChatGlyph.Plus, modifier = Modifier.size(18.dp)) }, stringResource(R.string.overview_chat))
                }
            }
        }
    }
}
