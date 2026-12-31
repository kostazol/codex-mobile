package dev.codex.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle

@Composable fun MobileScreen(state: ScreenState, controller: MobileController) {
    val context = LocalContext.current
    val serverGeneration = state.serverSelectionGeneration
    LaunchedEffect(state.session?.serverId, state.session?.deviceId, state.session?.accountEpoch, state.serverUrl, serverGeneration) {
        MessageFileExport.account(context, state.session?.let { "${state.serverUrl}:${it.serverId}:${it.deviceId}:${it.accountEpoch}:$serverGeneration" })
    }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle) {
        val observer = LifecycleEventObserver { _, event -> when (event) { Lifecycle.Event.ON_START -> controller.foreground(); Lifecycle.Event.ON_RESUME -> MessageFileExport.returned(context); Lifecycle.Event.ON_PAUSE -> MessageFileExport.stopped(); Lifecycle.Event.ON_STOP -> controller.background(); else -> Unit } }
        lifecycle.addObserver(observer)
        if (lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) controller.foreground()
        onDispose { lifecycle.removeObserver(observer); controller.background() }
    }
    ConnectedScreen(state, controller)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable private fun ConnectedScreen(state: ScreenState, controller: MobileController) {
    var chatVisible by rememberSaveable { mutableStateOf(false) }
    var switcher by rememberSaveable { mutableStateOf(false) }
    var feed by remember { mutableStateOf(ConversationFeedState()) }
    val overview = !chatVisible || state.selectedId == null || switcher
    val newChats by controller.newChatDrafts.collectAsStateWithLifecycle()
    val newDraft = newChats.activeId != null
    var settingsPages by rememberSaveable { mutableStateOf(arrayListOf<SettingsPage>()) }
    var settingsSearch by rememberSaveable { mutableStateOf(false) }
    var inspectedComputer by rememberSaveable { mutableStateOf<String?>(null) }
    var inspectedNotificationProfile by rememberSaveable { mutableStateOf<String?>(null) }
    val settingsPage = settingsPages.lastOrNull()
    val settings = settingsPage != null
    val notificationProfiles = when (settingsPage) {
        SettingsPage.Overview, SettingsPage.Computer, SettingsPage.Notifications,
        SettingsPage.NotificationComputer -> controller.notificationProfiles()
        else -> emptyList()
    }
    fun openSettings(page: SettingsPage) {
        settingsSearch = false
        val existing = settingsPages.indexOf(page)
        settingsPages = ArrayList(if (existing == -1) settingsPages + page else settingsPages.take(existing + 1))
    }
    fun backInSettings() {
        if (settingsSearch) settingsSearch = false else settingsPages = ArrayList(settingsPages.dropLast(1))
    }
    LaunchedEffect(settingsPage, inspectedComputer, state.savedServers) {
        if (settingsPage == SettingsPage.Computer && inspectedComputer !in state.savedServers) backInSettings()
    }
    LaunchedEffect(settingsPage, inspectedNotificationProfile, notificationProfiles) {
        if (settingsPage == SettingsPage.NotificationComputer &&
            notificationProfiles.none { it.profileId == inspectedNotificationProfile }) backInSettings()
    }
    val menuOpen = remember(state.serverSelectionGeneration, state.selectedId) { mutableStateOf(false) }
    var overflow by menuOpen
    val keyboard = LocalSoftwareKeyboardController.current
    var scheduledTasks by remember { mutableStateOf<ScheduledTasksRoute?>(null) }
    val showTasks: (String, String?) -> Unit = { origin, id ->
        keyboard?.hide()
        scheduledTasks = ScheduledTasksRoute(origin, id)
    }
    val multipleServers = state.savedServers.size > 1
    fun openChats() {
        switcher = false
        keyboard?.hide()
        chatVisible = false
    }
    fun closeNavigation() {
        keyboard?.hide()
        settingsPages = arrayListOf()
        settingsSearch = false
        switcher = false
        scheduledTasks = null
        chatVisible = true
    }
    var settingsServerGeneration by remember { mutableIntStateOf(state.serverSelectionGeneration) }
    LaunchedEffect(state.serverSelectionGeneration) {
        if (settingsServerGeneration != state.serverSelectionGeneration) {
            settingsServerGeneration = state.serverSelectionGeneration
            if (settings) {
                closeNavigation()
                chatVisible = state.selectedId != null
            }
        }
    }
    val explicitChatOpen by controller.chatOpenRevision.collectAsStateWithLifecycle()
    var seenChatOpen by rememberSaveable { mutableIntStateOf(0) }
    LaunchedEffect(explicitChatOpen) {
        if (explicitChatOpen != 0 && explicitChatOpen != seenChatOpen) {
            seenChatOpen = explicitChatOpen
            closeNavigation()
        }
    }
    LaunchedEffect(state.privateStateRestored, state.savedServers, state.session) {
        if (state.privateStateRestored && state.savedServers.isEmpty() && state.session == null) {
            feed = ConversationFeedState()
            chatVisible = false
            switcher = false
        }
    }
    LaunchedEffect(state.createdChatId) {
        if (state.createdChatId != null) {
            overflow = false
            closeNavigation()
            controller.consumeCreatedChat()
        }
    }
    val feedSearch = feed.folder?.chats ?: feed.chats
    val canBackFeed = overview && (switcher || feed.projects != null || feed.folder != null ||
        feedSearch.searching || feedSearch.remote != null)
    BackHandler(settings || canBackFeed || !overview || state.subagentsVisible || state.sessionStatusVisible) {
        when {
            state.sessionStatusVisible -> controller.closeSessionStatus()
            state.subagentsVisible -> controller.closeSubagents()
            settings -> backInSettings()
            overview -> {
                keyboard?.hide()
                if (!feed.back() && switcher) switcher = false
            }
            state.parentChat != null -> controller.backToParent()
            else -> openChats()
        }
    }
    val view = LocalView.current
    val working = state.historyBusy || state.listBusy || state.olderBusy || state.queueBusy || state.queueMutating || state.sending || state.selectedChat?.phase == "running" || (state.selectedId == null && state.catalog?.priority?.any { it.phase == "running" } == true)
    val recordingActive = state.recordedDictation?.phase in setOf("starting", "recording", "recorded", "finishing", "transcribing")
    DisposableEffect(state.keepAwake, working, recordingActive, settings, view) { view.keepScreenOn = (recordingActive || state.keepAwake && working) && !settings; onDispose { view.keepScreenOn = false } }
    if (!state.ready) { Surface(Modifier.fillMaxSize()) { Box(contentAlignment = Alignment.Center) { FloatingReadLoading(stringResource(R.string.ui_loading)) } }; return }
    val restoreFailure = state.privateStateRestoreFailure
    if (restoreFailure != null) {
        Box(Modifier.fillMaxSize().safeDrawingPadding(), contentAlignment = Alignment.Center) {
            if (restoreFailure == PrivateStateRestoreFailure.Temporary) {
                ErrorCard(stringResource(R.string.private_state_restore_failed), controller::retryPrivateStateRestore)
            } else {
                val message = when (restoreFailure) {
                    PrivateStateRestoreFailure.UnsupportedVersion -> R.string.private_state_update_required
                    else -> R.string.private_state_unreadable
                }
                Surface(Modifier.fillMaxWidth().padding(16.dp), color = MaterialTheme.colorScheme.errorContainer,
                    shape = RoundedCornerShape(12.dp)) {
                    Text(stringResource(message), Modifier.padding(16.dp), color = MaterialTheme.colorScheme.onErrorContainer)
                }
            }
        }
        return
    }
    if (state.session == null) { PairScreen(state, controller); AppUpdateNotice(); return }
    val conversationVisible = !settings && !overview && !newDraft && scheduledTasks == null
    var historyTool by remember(state.historyThreadOwner(), state.historyResetGeneration) { mutableStateOf<HistoryTool?>(null) }
    val questionThread = state.selectedId?.takeIf { !state.isSubagent && conversationVisible && historyTool != HistoryTool.MyMessages }
    val predictionOwner = questionThread?.let { state.historyThreadOwner() }
    LaunchedEffect(controller, predictionOwner) {
        if (predictionOwner != null) controller.observeComposerPredictions(predictionOwner)
    }
    val serverGeneration = state.serverSelectionGeneration
    if (questionThread != null) DisposableEffect(controller, questionThread, serverGeneration) {
        if (controller.state.value.serverSelectionGeneration == serverGeneration) controller.questionConversationVisible(questionThread, true)
        onDispose {
            if (controller.state.value.serverSelectionGeneration == serverGeneration) controller.questionConversationVisible(questionThread, false)
        }
    }
    Box(Modifier.fillMaxSize().testTag("chat-canvas")) {
        // Keep the conversation mounted under navigation so drafts, reading position and selection survive Back.
        if (state.selectedId != null) Scaffold(
            modifier = if (overview || settings || newDraft || scheduledTasks != null) Modifier.clearAndSetSemantics { } else Modifier,
            containerColor = MaterialTheme.colorScheme.background,
            topBar = {
            val canvas = MaterialTheme.colorScheme.background
            val headerFrame = Modifier.fillMaxWidth()
                .background(Brush.verticalGradient(listOf(canvas, canvas.copy(alpha = .88f), Color.Transparent)))
                .statusBarsPadding().padding(horizontal = 14.dp, vertical = 12.dp).testTag("remote-header")
            Row(headerFrame.height(48.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainer, border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant)) {
                    IconButton(
                        onClick = {
                            if (state.parentChat != null) { switcher = false; keyboard?.hide(); controller.backToParent() }
                            else openChats()
                        },
                        modifier = Modifier.size(48.dp).then(if (state.parentChat != null) Modifier.testTag("subagent-back") else Modifier)
                    ) {
                        val description = if (state.parentChat != null) R.string.ui_back_parent else R.string.ui_back_chats
                        ChatIcon(ChatGlyph.Back, stringResource(description))
                    }
                }
                Surface(onClick = { keyboard?.hide(); switcher = true }, shape = RoundedCornerShape(28.dp), color = MaterialTheme.colorScheme.surfaceContainer, border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), modifier = Modifier.weight(1f).height(48.dp).testTag("chat-switcher")) {
                    Column(Modifier.padding(horizontal = 16.dp), verticalArrangement = Arrangement.Center) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text(state.selectedChat?.title ?: stringResource(R.string.ui_conversation), maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.titleSmall.copy(fontSize = 14.sp, lineHeight = 18.sp), color = MaterialTheme.colorScheme.onSurface, modifier = Modifier.weight(1f))
                            if (multipleServers) ChatIcon(ChatGlyph.ChevronDown, modifier = Modifier.size(16.dp))
                        }
                        if (state.isSubagent) Text(stringResource(R.string.ui_subagent), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.testTag("subagent-header"))
                        else {
                            val project = state.selectedChat?.project?.takeIf(String::isNotBlank)
                            val pc = state.serverLabel(state.serverUrl).takeIf { multipleServers }
                            val context = listOfNotNull(pc, project).joinToString(" · ")
                            if (context.isNotEmpty()) {
                                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(3.dp), modifier = Modifier.testTag("header-context")) {
                                    if (pc == null) ChatIcon(ChatGlyph.Folder, modifier = Modifier.size(11.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
                                    Text(context, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                                }
                            }
                        }
                    }
                }
                ChatOverflowMenu(state, controller, menuOpen) { historyTool = it }
            }
        }) { padding ->
            val insets = PaddingValues(bottom = padding.calculateBottomPadding())
            Box(Modifier.padding(insets).consumeWindowInsets(insets).fillMaxSize()) {
                key(state.serverUrl, state.session.serverId, state.session.deviceId, state.session.accountEpoch, serverGeneration, state.selectedId) {
                    key(state.historyResetGeneration) {
                        HistoryScreen(state, controller, padding.calculateTopPadding(), predictionsVisible = predictionOwner != null,
                            conversationVisible = conversationVisible, historyTool = historyTool, closeHistoryTool = { historyTool = null })
                    }
                }
            }
        }
        if (settingsPage != null) {
            val computerName = if (settingsPage == SettingsPage.NotificationComputer) {
                notificationProfiles.firstOrNull { it.profileId == inspectedNotificationProfile }
                    ?.let { state.serverLabel(it.serverUrl) }
            } else null
            val home = settingsPage == SettingsPage.Overview
            Surface(Modifier.fillMaxSize(),
                color = if (home) overviewColors().background else MaterialTheme.colorScheme.background,
                contentColor = if (home) overviewColors().text else MaterialTheme.colorScheme.onBackground) {
                Column(Modifier.fillMaxSize().safeDrawingPadding()) {
                    SettingsHeader(settingsPage, computerName, ::backInSettings, settingsSearch) { settingsSearch = true }
                    SettingsScreen(
                        settingsPage, inspectedComputer, state, controller, notificationProfiles,
                        inspectedNotificationProfile, ::openSettings,
                        inspectComputer = { origin ->
                            inspectedComputer = origin
                            openSettings(SettingsPage.Computer)
                        },
                        inspectNotificationProfile = { profileId ->
                            inspectedNotificationProfile = profileId
                            openSettings(SettingsPage.NotificationComputer)
                        },
                        settingsSearch = settingsSearch
                    )
                }
            }
        } else if (overview && !newDraft && scheduledTasks == null) {
            ConversationFeed(state, controller, feed, switcher, newChats,
                closeSwitcher = ::closeNavigation,
                openSettings = { openSettings(SettingsPage.Overview) },
                showTasks = showTasks,
                startDraft = { origin, project ->
                    controller.startNewChatDraft(origin, project?.id, projectName = project?.name)
                }
            )
        }
    }
    if (!settings && (!overview || feed.projects == null && !feed.chats.searching) &&
        !switcher && !newDraft && !recordingActive && !overflow && historyTool == null &&
        scheduledTasks == null && !state.sessionStatusVisible && !state.subagentsVisible) {
        AppUpdateNotice()
    }
    scheduledTasks?.let { route ->
        ScheduledTasksBrowser(state, controller, route, close = { scheduledTasks = null }) { origin, chat ->
            controller.openServerChat(origin, chat)
        }
    }
    if (newDraft) NewChatDraftScreen(newChats, state, controller) { target ->
        if (target != null) {
            settingsPages = arrayListOf()
            settingsSearch = false
            scheduledTasks = null
            openChats()
            if (feed.folder?.let { it.origin != target.origin || it.project.id != target.projectFilter } == true) feed.folder = null
            if (feed.folder == null) feed.projects = null
            if (feed.selected != null && feed.selected != target.origin) feed.selected = null
            (feed.folder?.chats ?: feed.chats).closeSearch()
        }
    }
    if (state.sessionStatusVisible) SessionStatusSheet(state.sessionStatusUi(), controller.sessionStatusUiActions)
    if (state.subagentsVisible) SubagentsSheet(state.subagentsUi(), controller.subagentsUiActions)
    if (state.chatCreation != null) ChatCreationDialog(state.chatCreation, controller.chatCreationUiActions)
    state.chatRename?.let { ChatRenameDialog(it, controller.chatRenameUiActions) }
    state.branch?.let { BranchDialog(it, controller.branchUiActions) }
    state.messageEdit?.takeIf { it.visible }?.let {
        MessageEditDialog(it, controller, controller.canSaveMessageEdit(it.contextId))
    }
    MessageAttachmentPreview(state.messageMediaUi(includePreview = true), controller.messageMediaUiActions)
}

@Composable internal fun ChatOverflowMenu(state: ScreenState, controller: MobileController,
    menuOpen: MutableState<Boolean>, onHistory: (HistoryTool) -> Unit) {
    val keyboard = LocalSoftwareKeyboardController.current
    var overflow by menuOpen
    Box {
        Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainer, border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant)) {
            IconButton(onClick = { overflow = true; controller.refreshSessionStatus() }, modifier = Modifier.size(48.dp).testTag("header-overflow")) { ChatIcon(ChatGlyph.More, stringResource(R.string.ui_chat_options)) }
        }
        DropdownMenu(expanded = overflow, onDismissRequest = { overflow = false }) {
            ChatOptionsMenuItems(state.chatMenuUi(),
                onStatus = { overflow = false; keyboard?.hide(); controller.openSessionStatus() },
                onNewChat = { overflow = false; controller.createChatInCurrentProject() },
                onRename = { overflow = false; controller.openChatRename() },
                onSubagents = { overflow = false; keyboard?.hide(); controller.openSubagents() },
                onRefresh = { overflow = false; controller.retry() },
                onCopied = { overflow = false },
                readWorkingDirectory = controller::readSelectedWorkingDirectory,
                onHistory = { overflow = false; keyboard?.hide(); onHistory(it) },
                isMenuOpen = { overflow })
        }
    }
}
