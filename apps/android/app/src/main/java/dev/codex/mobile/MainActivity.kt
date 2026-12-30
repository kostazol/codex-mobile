package dev.codex.mobile

import androidx.compose.ui.res.stringResource

import android.content.ActivityNotFoundException
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.collectIsDraggedAsState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.input.nestedscroll.NestedScrollConnection
import androidx.compose.ui.input.nestedscroll.NestedScrollSource
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.unit.Velocity
import androidx.core.view.WindowCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.filter
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

class MainActivity : ComponentActivity() {
    private val appUpdater by viewModels<AppUpdateViewModel>()
    private val pushTarget = kotlinx.coroutines.flow.MutableStateFlow<android.content.Intent?>(null)
    override fun onNewIntent(intent: android.content.Intent) { super.onNewIntent(intent); setIntent(intent); pushTarget.value = intent }
    override fun onStart() {
        super.onStart()
        appUpdater.foreground()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState); MessageFileExport.initialize(this); enableEdgeToEdge()
        pushTarget.value = intent
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.RESUMED) {
                appUpdater.confirmation.collect { confirmation ->
                    if (confirmation != null && appUpdater.takeConfirmation(confirmation)) {
                        try {
                            startActivity(confirmation)
                        } catch (_: ActivityNotFoundException) {
                            appUpdater.systemIntentFailed()
                        } catch (_: SecurityException) {
                            appUpdater.systemIntentFailed()
                        }
                    }
                }
            }
        }
        setContent {
            val graph = (application as MobileApplication).graph
            val vm: MobileViewModel = viewModel(factory = graph.viewModelFactory)
            val state by vm.state.collectAsStateWithLifecycle()
            val notice by pushTarget.collectAsStateWithLifecycle()
            val focusManager = LocalFocusManager.current
            LaunchedEffect(state.privateStateRestored, state.serverUrl, state.session?.serverId, state.session?.deviceId,
                state.serverSwitchBusy, state.pairing, state.privateClearBusy, state.privateClearPending, notice) {
                val pending = notice ?: return@LaunchedEffect
                if (!state.privateStateRestored || pushTarget.value !== pending) return@LaunchedEffect
                val profile = pending.getStringExtra("pushProfile")
                val record = profile?.let {
                    withContext(Dispatchers.IO) {
                        runCatching { PushStore.read(this@MainActivity, it) }.getOrNull()
                    }
                }
                if (pushTarget.value !== pending) return@LaunchedEffect
                val kind = pending.getStringExtra("pushKind")
                val completion = pending.data?.takeIf {
                    it.scheme == "codex-mobile-push" && it.host == "event" && (kind == null || kind == "completed")
                }
                    ?.let { completionPushEventForTap(profile, it.pathSegments, record?.seen.orEmpty()) }
                    ?.let { eventId ->
                        PushPredictionTap(eventId, pending.getStringExtra("pushAccountEpoch"),
                            pending.getLongExtra("pushExpiresAt", 0).takeIf { it > 0 })
                    }
                withContext(Dispatchers.Main.immediate) {
                    if (pushTarget.value !== pending) return@withContext
                    // The previous chat may still own the editor focus after opening the notification shade.
                    if (completion != null && record?.enabled == true) focusManager.clearFocus()
                    if ((profile == null || record?.enabled == true) && !vm.controller.openPushTarget(
                            pending.getStringExtra("pushServer"), pending.getStringExtra("pushDevice"),
                            pending.getStringExtra("pushThread"), profile, completion)) return@withContext
                    pending.removeExtra("pushServer"); pending.removeExtra("pushDevice"); pending.removeExtra("pushThread")
                    pending.removeExtra("pushProfile"); pending.removeExtra("pushKind"); pending.removeExtra("pushAccountEpoch"); pending.removeExtra("pushExpiresAt")
                    pushTarget.compareAndSet(pending, null)
                }
            }
            CompositionLocalProvider(LocalMobileExecution provides graph.execution, LocalAppUpdater provides appUpdater) {
            ChatTheme(state.theme) {
                val dark = isChatDark(state.theme)
                val background = MaterialTheme.colorScheme.background.toArgb()
                DisposableEffect(dark, background) {
                    // Transparent system bars can expose the window between content relayouts.
                    window.setBackgroundDrawable(android.graphics.drawable.ColorDrawable(background))
                    // App appearance can differ from the phone's system theme.
                    // Explicit styles also avoid a system-theme scrim over three-button navigation.
                    val style = if (dark) SystemBarStyle.dark(android.graphics.Color.TRANSPARENT)
                        else SystemBarStyle.light(android.graphics.Color.TRANSPARENT, android.graphics.Color.TRANSPARENT)
                    enableEdgeToEdge(statusBarStyle = style, navigationBarStyle = style)
                    WindowCompat.getInsetsController(window, window.decorView).apply { isAppearanceLightStatusBars = !dark; isAppearanceLightNavigationBars = !dark }
                    onDispose { }
                }
                LaunchedEffect(state.ready, state.catalog) { if (state.ready && (state.session == null || state.catalog != null)) reportFullyDrawn() }
                ProvideMessageMediaDownload(vm.controller.messageMediaUiActions) { MobileScreen(state, vm.controller) }
            }
            }
        }
    }
}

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
    var overflow by remember(state.serverSelectionGeneration, state.selectedId) { mutableStateOf(false) }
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
    val questionThread = state.selectedId?.takeIf { !state.isSubagent && !settings && !overview && !newDraft && scheduledTasks == null }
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
                            isMenuOpen = { overflow })
                    }
                }
            }
        }) { padding ->
            val insets = PaddingValues(bottom = padding.calculateBottomPadding())
            Box(Modifier.padding(insets).consumeWindowInsets(insets).fillMaxSize()) {
                key(state.serverUrl, state.session.serverId, state.session.deviceId, state.session.accountEpoch, serverGeneration, state.selectedId) {
                    key(state.historyResetGeneration) {
                        HistoryScreen(state, controller, padding.calculateTopPadding(), predictionsVisible = predictionOwner != null,
                            conversationVisible = questionThread != null)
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
        !switcher && !newDraft && !recordingActive && !overflow &&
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

@Composable private fun SettingsHeader(
    page: SettingsPage, computerName: String?, onBack: () -> Unit, searching: Boolean, search: () -> Unit
) {
    val overview = page == SettingsPage.Overview
    val colors = overviewColors()
    Box(Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 6.dp)
        .heightIn(min = 48.dp).testTag("remote-header")) {
        Text(
            computerName ?: stringResource(if (searching) R.string.settings_search_title else page.title),
            modifier = Modifier.align(Alignment.Center).padding(horizontal = 54.dp).semantics { heading() }
                .then(if (computerName != null) Modifier.testTag("settings-notification-pc") else Modifier),
            textAlign = TextAlign.Center,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            style = MaterialTheme.typography.titleMedium,
            color = if (overview) colors.text else MaterialTheme.colorScheme.onSurface
        )
        IconButton(onClick = onBack, modifier = Modifier.align(Alignment.CenterStart)
            .then(if (overview && !searching) Modifier else Modifier.testTag("settings-back"))) {
            ChatIcon(ChatGlyph.Back, stringResource(if (overview && !searching) R.string.ui_back_chats else R.string.settings_back),
                tint = if (overview) colors.text else MaterialTheme.colorScheme.onBackground)
        }
        if (overview && !searching) IconButton(onClick = search,
            modifier = Modifier.align(Alignment.CenterEnd).testTag("settings-search-open")) {
            ChatIcon(ChatGlyph.Search, stringResource(R.string.settings_search), tint = colors.text)
        }
    }
}

@Composable private fun PairScreen(state: ScreenState, controller: MobileController) {
    Surface(Modifier.fillMaxSize()) {
        Column(Modifier.safeDrawingPadding().imePadding().verticalScroll(rememberScrollState()).padding(24.dp), verticalArrangement = Arrangement.spacedBy(18.dp)) {
            Spacer(Modifier.height(48.dp))
            Text("Codex", style = MaterialTheme.typography.headlineMedium)
            Text(stringResource(R.string.ui_welcome), style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Medium)
            if (state.savedServers.isNotEmpty()) {
                Text(stringResource(R.string.servers_title), style = MaterialTheme.typography.titleMedium)
                ServerConnections(state, controller::switchServer)
            }
            Text(stringResource(R.string.ui_pair_intro), style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Spacer(Modifier.height(12.dp))
            PairServerForm(state, state.serverUrl, controller::pair) {
                if (state.remoteLogoutPending) Text(stringResource(R.string.remote_logout_failed), color = MaterialTheme.colorScheme.error, modifier = Modifier.testTag("remote-logout-error"))
                if (state.privateClearPending || state.remoteLogoutPending) OutlinedButton(onClick = controller::logout,
                    enabled = !state.privateClearBusy && !state.pairing && !state.serverSwitchBusy,
                    modifier = Modifier.testTag("logout-cleanup-retry")) { Text(stringResource(R.string.logout_retry)) }
            }
        }
    }
}

@Composable internal fun ChatList(
    state: ScreenState, select: (String) -> Unit, more: () -> Unit, retry: () -> Unit,
    modifier: Modifier = Modifier, origin: String = state.serverUrl, openTask: ((String, String) -> Unit)? = null
) {
    val list = rememberLazyListState()
    var query by rememberSaveable { mutableStateOf("") }
    val sections = rememberChatSections(origin, query)
    val listDescription = semanticCount(R.plurals.semantic_chats, state.catalog?.let { it.priority.size + it.recent.size } ?: 0)
    val rows = remember(origin, state.catalog, query, state.selectedId, state.activityCurrent, state.activity?.threadId, state.activity?.phase) {
        groupChatRows(origin, state.catalog?.priority.orEmpty().map { displayChatSummary(state, it) },
            state.catalog?.recent.orEmpty().map { displayChatSummary(state, it) }, query)
    }
    LaunchedEffect(list, state.catalog?.nextCursor, query) {
        snapshotFlow { query.isBlank() && list.isScrollInProgress && (list.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: -1) >= list.layoutInfo.totalItemsCount - 2 }
            .distinctUntilChanged().filter { it }.collect { more() }
    }
    Box(modifier.fillMaxSize()) {
    LazyColumn(Modifier.fillMaxSize().testTag("chat-list").semantics { stateDescription = listDescription }, state = list, contentPadding = PaddingValues(vertical = 8.dp)) {
        item {
            TextField(query, { query = it }, placeholder = { Text(stringResource(R.string.ui_search_chats)) }, leadingIcon = { ChatIcon(ChatGlyph.Search, tint = MaterialTheme.colorScheme.onSurfaceVariant) }, singleLine = true,
                shape = RoundedCornerShape(28.dp), colors = TextFieldDefaults.colors(focusedIndicatorColor = Color.Transparent, unfocusedIndicatorColor = Color.Transparent, focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer, unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer), modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp).testTag("chat-search"))
        }
        if (query.isNotBlank()) item { Text(stringResource(R.string.ui_search_chats_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(8.dp)) }
        if (state.catalog != null && !state.catalogCurrent) item { Text(if (state.listError != null || state.freshness == "Offline · saved view") stringResource(R.string.ui_chats_offline) else stringResource(R.string.ui_chats_checking), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(8.dp)) }
        state.listError?.let { item { ErrorCard(it, retry) } }
        chatSections(sections, rows, openTask) { _, chat ->
            ChatRow(chat, chat.id == state.selectedId, select)
        }
        if (state.catalog?.nextCursor != null) item { TextButton(onClick = more, enabled = !state.listBusy, modifier = Modifier.fillMaxWidth().testTag("load-more-chats")) { Text(stringResource(R.string.ui_more_chats)) } }
        if (state.catalog != null && !state.catalog.refreshing && rows.priority.isEmpty() && rows.recent.isEmpty()) item { Text(if (query.isBlank()) stringResource(R.string.ui_chats_empty) else stringResource(R.string.ui_chats_no_matches), color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(12.dp)) }
        if (state.catalog?.activityCoverage == "observed") item { Text(stringResource(R.string.ui_live_status_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(8.dp)) }
    }
    if (state.catalog == null && state.listBusy) FloatingReadLoading(stringResource(R.string.ui_loading_chats), Modifier.align(Alignment.Center).testTag("chats-initial-loading"))
    }
}

@Composable internal fun SectionLabel(text: String, modifier: Modifier = Modifier) {
    Text(text, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = modifier.padding(start = 10.dp, top = 12.dp, bottom = 8.dp))
}

@Composable internal fun HistoryScreen(state: ScreenState, controller: MobileController, headerInset: Dp,
    predictionsVisible: Boolean = true, conversationVisible: Boolean = true) {
    val chatId = state.selectedId
    val serverGeneration = state.serverSelectionGeneration
    // A retired server can have the same chat ID as the current one.
    fun currentServer() = controller.state.value.serverSelectionGeneration == serverGeneration
    val savedUngrouped = state.displaysSavedUngroupedHistory()
    val savedActivity = state.savedHistoryActivity().takeIf { savedUngrouped }
    var expandedWork by rememberSaveable(chatId) { mutableStateOf(state.historyPosition.expandedWork) }
    val rows = remember(state.selectedId, state.history, state.timelines, state.historyGroups, state.questionAnswerReceipts, state.questions?.threadId, state.questions?.questions, state.activity?.turnId, state.historyPosition, savedUngrouped, savedActivity, state.speedChanges, expandedWork) { conversationRows(state, expandedWork.toSet()).asReversed() }
    val latestRows by rememberUpdatedState(rows)
    val outgoingByOwner by controller.outgoingMessages.state.collectAsStateWithLifecycle()
    val outgoingOwner = state.outgoingOwner()
    val outgoing = outgoingOwner?.let { outgoingByOwner[it] }.orEmpty()
    val matches = outgoingMatches(outgoing, rows.asReversed(), state.queue?.takeIf { it.threadId == chatId })
    val unmatchedOutgoing = outgoing.filterNot { it.operationId in matches }
    val visibleOutgoing = unmatchedOutgoing.filterNot { it.inQueue }.asReversed()
    val queueOutgoing = unmatchedOutgoing.filter { it.inQueue }
    val latestOutgoingCount by rememberUpdatedState(visibleOutgoing.size)
    LaunchedEffect(outgoingOwner, outgoing, matches) {
        if (outgoingOwner != null) controller.outgoingMessages.retire(outgoingOwner, matches)
    }
    val history = state.history
    val newestTurn = state.activity?.takeIf { it.threadId == chatId }?.turnId ?: history?.turns?.lastOrNull()?.id
    val visibleTurns = historySlice(state).turns
    val newerHidden = state.historyNewerAvailable || !savedUngrouped && ((newestTurn != null && visibleTurns.lastOrNull()?.id != newestTurn) ||
        visibleTurns.any { state.timelines[it.id]?.newerAvailable == true })
    val composer = state.composerUi(predictionsVisible).let { ui ->
        val request = state.pendingCommand?.message
        ui.copy(queueUi = ui.queueUi.copy(outgoing = queueOutgoing),
            draft = if (request == null) ui.draft else ui.draft.takeUnless { it == request.text }.orEmpty(),
            attachments = if (request == null) ui.attachments else ui.attachments.filterNot { it.id in request.attachmentIds })
    }
    val composerActions = controller.composerUiActions
    val restoredIndex = state.historyPosition.anchorKey?.let { key -> rows.indexOfFirst { it.containsHistoryAnchor(key) }.takeIf { it >= 0 } }
    val list = rememberLazyListState(
        initialFirstVisibleItemIndex = restoredIndex?.plus(visibleOutgoing.size) ?: if (savedUngrouped && !state.historyPosition.followLatest) state.historyPosition.index + visibleOutgoing.size else 0,
        initialFirstVisibleItemScrollOffset = if (restoredIndex != null || savedUngrouped) state.historyPosition.offset else 0,
    )
    var followLatest by remember(chatId) { mutableStateOf(state.historyPosition.followLatest) }
    var seekingPrompt by remember(chatId, serverGeneration) { mutableStateOf(false) }
    var promptError by remember(chatId, serverGeneration) { mutableStateOf<String?>(null) }
    var noPrompt by remember(chatId, serverGeneration) { mutableStateOf(false) }
    var promptAttempt by remember(chatId, serverGeneration) { mutableIntStateOf(0) }
    var promptJob by remember(chatId, serverGeneration) { mutableStateOf<Job?>(null) }
    var historyFindOpen by remember(chatId, serverGeneration) { mutableStateOf(false) }
    var historyQuery by remember(chatId, serverGeneration) { mutableStateOf("") }
    var searchTarget by remember(chatId, serverGeneration) { mutableStateOf<LatestPromptTarget?>(null) }
    var ownTarget by remember(chatId, serverGeneration) { mutableStateOf<LatestPromptTarget?>(null) }
    var lastSeek by remember(chatId, serverGeneration) { mutableStateOf(HistorySeek()) }
    var panelSeek by remember(chatId, serverGeneration) { mutableStateOf(false) }
    var latestJump by remember(chatId) { mutableStateOf<Job?>(null) }
    var latestJumpActive by remember(chatId) { mutableStateOf(false) }
    fun cancelPrompt() {
        promptAttempt++
        promptJob?.cancel(); promptJob = null; seekingPrompt = false
        promptError = null; noPrompt = false
    }
    fun saveReadingPosition(follow: Boolean, expanded: List<String>? = null) {
        if (chatId == null || !currentServer()) return
        val index = (list.firstVisibleItemIndex - latestOutgoingCount).coerceAtLeast(0)
        val offset = list.firstVisibleItemScrollOffset
        controller.rememberHistoryPosition(chatId, index, offset, follow,
            latestRows.getOrNull(index)?.key.takeUnless { follow }, expanded)
    }
    fun readingMode(follow: Boolean) {
        followLatest = follow
        saveReadingPosition(follow)
    }
    val dragging by list.interactionSource.collectIsDraggedAsState()
    val currentDragging by rememberUpdatedState(dragging)
    var pagingDragRequested by remember(chatId) { mutableStateOf(false) }
    var pagingHasDrag by remember(chatId) { mutableStateOf(false) }
    LaunchedEffect(dragging) {
        if (dragging) {
            cancelPrompt()
            ownTarget = null
            latestJump?.cancel()
            pagingDragRequested = false; pagingHasDrag = true
        }
    }
    LaunchedEffect(conversationVisible) { if (!conversationVisible) { cancelPrompt(); historyFindOpen = false; searchTarget = null; ownTarget = null } }
    BackHandler(historyFindOpen && conversationVisible) { cancelPrompt(); historyFindOpen = false; searchTarget = null }
    fun loadFromGesture() {
        if (!pagingDragRequested && currentServer() && !seekingPrompt && !latestJumpActive) { pagingDragRequested = true; readingMode(false); controller.loadEarlierHistory(explicit = false) }
    }
    val earlierGesture = remember(list, controller) { object : NestedScrollConnection {
        override fun onPostScroll(consumed: Offset, available: Offset, source: NestedScrollSource): Offset {
            if (source == NestedScrollSource.UserInput && currentDragging && available.y > 0f && !list.canScrollForward) loadFromGesture()
            return Offset.Zero
        }
        override suspend fun onPostFling(consumed: Velocity, available: Velocity): Velocity {
            if (pagingHasDrag && available.y > 0f && !list.canScrollForward) loadFromGesture()
            pagingHasDrag = false
            return Velocity.Zero
        }
    } }
    val scope = rememberCoroutineScope()
    val density = LocalDensity.current
    var disclosureTopSpace by remember(chatId) { mutableIntStateOf(0) }
    var disclosureAnchor by remember(chatId) { mutableStateOf<Pair<String, Int>?>(null) }
    fun revealLatest(animate: Boolean = true) {
        cancelPrompt()
        ownTarget = null
        latestJump?.cancel()
        readingMode(true)
        controller.revealLatestHistory()
        disclosureAnchor = null
        disclosureTopSpace = 0
        val target = newestTurn?.takeIf { state.timelines[it]?.let { window -> window.newerAvailable || window.page == null } != false }
            ?: visibleTurns.lastOrNull { state.timelines[it.id]?.newerAvailable == true }?.id
        target?.let(controller::reloadTimeline)
        latestJumpActive = true
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try { if (animate) list.animateScrollToItem(0) else list.scrollToItem(0) }
            finally {
                if (latestJump == kotlin.coroutines.coroutineContext[Job]) {
                    latestJump = null; latestJumpActive = false
                }
            }
        }
        latestJump = job; job.start()
    }
    val promptResources = LocalResources.current
    fun seekHistory(request: HistorySeek, inPanel: Boolean) {
        if (chatId == null || !currentServer() || seekingPrompt) return
        latestJump?.cancel()
        val attempt = ++promptAttempt
        lastSeek = request; panelSeek = inPanel
        seekingPrompt = true; promptError = null; noPrompt = false
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val localResult = if (request.query == null) visibleHistorySearch(state, rows, request)
                    else withContext(Dispatchers.Default) { visibleHistorySearch(state, rows, request) }
                val target = if (localResult != null) localResult.target else controller.seekHistoryTarget(state.historyThreadOwner(), request)
                if (promptAttempt != attempt || !currentServer()) return@launch
                if (target == null) { noPrompt = true; return@launch }
                followLatest = false
                disclosureAnchor = null; disclosureTopSpace = 0
                controller.rememberHistoryPosition(chatId, 0, 0, false, target.key)
                // The IME and the find panel can resize the viewport in the same
                // frame as a page change. Let LazyColumn measure on its next pass.
                withTimeoutOrNull(5000) {
                    val index = snapshotFlow { latestRows.indexOfFirst { it.key == target.key } }.first { it >= 0 }
                    list.requestScrollToItem(index + latestOutgoingCount)
                    snapshotFlow { list.layoutInfo }.first { layout ->
                        layout.visibleItemsInfo.any { item ->
                            item.key == target.key && item.size > 0 &&
                                item.offset < layout.viewportEndOffset - layout.afterContentPadding &&
                                item.offset + item.size > layout.viewportStartOffset + layout.beforeContentPadding
                        }
                    }
                } ?: throw IllegalStateException(promptResources.getString(R.string.history_prompt_unavailable))
                saveReadingPosition(false)
                ownTarget = target
                if (request.query != null) searchTarget = target
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                if (promptAttempt == attempt) {
                    val code = (failure as? ApiFailure)?.code
                    val resource = when (code) {
                        "latest_prompt_limit", "latest_prompt_window_full" -> R.string.history_prompt_limit
                        "latest_prompt_timeout" -> R.string.history_prompt_timeout
                        "latest_prompt_changed", "group_changed" -> R.string.history_prompt_changed
                        "latest_prompt_incomplete", "latest_prompt_invalid_cursor" -> R.string.history_prompt_incomplete
                        else -> if (inPanel) R.string.history_search_unavailable else R.string.history_prompt_unavailable
                    }
                    promptError = promptResources.getString(resource)
                }
            } finally {
                if (promptAttempt == attempt) { seekingPrompt = false; promptJob = null }
            }
        }
        promptJob = job; job.start()
    }
    fun seekPrompt() = seekHistory(HistorySeek(), false)
    fun seekText(direction: HistorySeekDirection, restart: Boolean = false) {
        val query = historyQuery.trim().takeIf { it.isNotEmpty() } ?: return
        if (restart) searchTarget = null
        seekHistory(HistorySeek(query, direction, searchTarget?.key), true)
    }
    fun seekOwn(direction: HistorySeekDirection) {
        // A gesture may place the viewport on a group or a nested event. Use
        // the nearest root boundary rather than a key hidden inside its body.
        val index = (list.firstVisibleItemIndex - visibleOutgoing.size).coerceAtLeast(0)
        val viewportAnchor = if (followLatest) null else rows.drop(index).firstNotNullOfOrNull { row ->
            val root = state.timelines[row.turn.id]?.page ?: row.turn.outline
            row.key.takeIf { key -> root?.events?.any { timelineEventKey(row.turn.id, it.id) == key || it.group?.key == key } == true }
        }
        seekHistory(HistorySeek(direction = direction, anchorKey = ownTarget?.key ?: viewportAnchor), true)
    }
    fun anchorDisclosure(key: String) {
        cancelPrompt()
        ownTarget = null
        val layout = list.layoutInfo
        // A short, bottom-aligned conversation has unused space above it. Keep
        // that space as scrollable padding when a disclosure starts growing;
        // otherwise reaching the oldest-item boundary forces its header upward.
        if (!list.canScrollForward) {
            val end = layout.visibleItemsInfo.maxOfOrNull { it.offset + it.size } ?: 0
            disclosureTopSpace += (layout.viewportEndOffset - layout.afterContentPadding - end).coerceAtLeast(0)
        }
        followLatest = false
        disclosureAnchor = layout.visibleItemsInfo.find { it.key == key }?.let { key to it.offset }
    }
    LaunchedEffect(dragging) { if (dragging) disclosureAnchor = null }
    val latestFollowLatest by rememberUpdatedState(followLatest)
    val savedFollowLatest by rememberUpdatedState(state.historyPosition.followLatest)
    LaunchedEffect(rows, disclosureAnchor, state.historyGroups) {
        disclosureAnchor?.let { (key, offset) ->
            val target = rows.indexOfFirst { it.key == key }
            if (target >= 0) list.requestScrollToItem(target + visibleOutgoing.size, -offset)
            val row = rows.getOrNull(target)
            val group = row?.remoteGroup
            val loading = group != null && row.expanded && state.historyGroups[group.id]?.let { it.page == null && it.error == null } != false
            if (!loading) disclosureAnchor = null
        }
    }
    DisposableEffect(chatId, list, serverGeneration) {
        onDispose { promptJob?.cancel(); saveReadingPosition(latestFollowLatest) }
    }
    LaunchedEffect(list, chatId) {
        var wasScrolling = false
        snapshotFlow { Triple(list.isScrollInProgress, list.firstVisibleItemIndex, list.firstVisibleItemScrollOffset) to (seekingPrompt || latestJumpActive) }
            .distinctUntilChanged().collect { (position, navigating) ->
                if (navigating) { wasScrolling = false; return@collect }
                val (scrolling, index, offset) = position
                // Stable item keys may move the index when a new turn arrives. Only an
                // actual scroll changes whether the reader wants to follow the tail.
                if (scrolling || wasScrolling) followLatest = index == 0 && offset == 0
                if (scrolling && !followLatest && savedFollowLatest) readingMode(false)
                wasScrolling = scrolling
                if (!scrolling) saveReadingPosition(followLatest)
            }
    }
    LaunchedEffect(state.selectedId, history?.turns?.lastOrNull(), state.activity?.revision, rows.firstOrNull(), visibleOutgoing.firstOrNull()?.operationId) {
        if (followLatest && !seekingPrompt && !latestJumpActive && !list.isScrollInProgress) list.scrollToItem(0)
    }
    LaunchedEffect(list, state.selectedId) {
        snapshotFlow { currentDragging && !pagingDragRequested && !list.canScrollForward }
            .distinctUntilChanged().filter { it }.collect { loadFromGesture() }
    }
    val atLatest by remember(list) { derivedStateOf { list.firstVisibleItemIndex == 0 && list.firstVisibleItemScrollOffset == 0 } }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val historyOwner = state.historyThreadOwner()
    val latestRow = rows.firstOrNull { it.settingsChanges.isEmpty() }
    val canAcknowledgeResult = conversationVisible && !state.isSubagent && !state.retainedHistory &&
        state.freshness == "Up to date" && !newerHidden && latestRow != null && latestRow.turn.status == "completed" &&
        latestRow.turn.id == history?.turns?.lastOrNull()?.id && !latestRow.cachedSnapshot
    LaunchedEffect(lifecycle, controller, historyOwner, history, latestRow?.key, canAcknowledgeResult) {
        if (canAcknowledgeResult && history != null && latestRow != null) {
            // The chat stays mounted under the drawer/settings. Only a resumed
            // conversation with its newest result laid out may acknowledge it.
            lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
                snapshotFlow {
                    val layout = list.layoutInfo
                    atLatest && layout.visibleItemsInfo.any { item ->
                        item.key == latestRow.key && item.size > 0 &&
                            item.offset < layout.viewportEndOffset && item.offset + item.size > layout.viewportStartOffset
                    }
                }.filter { it }.collect { controller.historyViewed(historyOwner, history, latestRow.turn.id) }
            }
        }
    }
    val showPrediction = followLatest && atLatest && !newerHidden && unmatchedOutgoing.isEmpty()
    val awayFromLatest by remember { derivedStateOf { list.firstVisibleItemIndex > 0 || list.firstVisibleItemScrollOffset > 250 } }
    val historyDescription = listOf(semanticCount(R.plurals.semantic_turns, history?.turns?.size ?: 0), historyFreshnessDescription(state.freshness)).joinToString("; ")
    val imeVisible = rememberImeVisibility()
    BoxWithConstraints(Modifier.fillMaxSize().imePadding()) {
    CompositionLocalProvider(LocalConversationRecovery provides true) {
    val footerHeight = (maxHeight - headerInset).coerceAtLeast(0.dp)
    Column(Modifier.fillMaxSize()) {
        Box(Modifier.weight(1f).fillMaxWidth()) {
            if (history == null && !state.historyBusy && visibleOutgoing.isEmpty() && state.historyError == null) Text(stringResource(R.string.ui_no_messages), Modifier.align(Alignment.Center), color = MaterialTheme.colorScheme.onSurfaceVariant)
            else LazyColumn(Modifier.fillMaxSize().nestedScroll(earlierGesture).testTag("history-list").semantics { stateDescription = historyDescription }, state = list, reverseLayout = true, contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = headerInset + 12.dp + with(density) { disclosureTopSpace.toDp() }, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(if (savedUngrouped && rows.none { it.serverProjected }) 24.dp else 8.dp, Alignment.Bottom)) {
                items(visibleOutgoing, key = { "outgoing-${it.operationId}" }) { message -> OutgoingMessageCard(message) }
                items(rows, key = { it.key }) { row -> Box(Modifier.animateItem(fadeInSpec = tween(160), placementSpec = null, fadeOutSpec = null).then(
                    if (historyFindOpen && searchTarget?.key == row.key) Modifier.border(2.dp, MaterialTheme.colorScheme.primary, RoundedCornerShape(10.dp)).testTag("history-search-match") else Modifier
                )) { ConversationTimelineRow(row, state.historyRowUi(row), controller.historyTimelineUiActions, onAnchorGroup = { key ->
                    anchorDisclosure(key)
                }) { key ->
                    anchorDisclosure(key)
                    expandedWork = if (key in expandedWork) expandedWork - key else (expandedWork + key).takeLast(20)
                    // The reverse list normally preserves its bottommost visible
                    // item. Keep the tapped disclosure in place instead, so the
                    // revealed source events grow below it without moving the reader.
                    saveReadingPosition(followLatest, expandedWork)
                } } }
                if (history != null) item(key = "history-earlier-boundary") {
                    HistoryEarlier(state.historyPagingUi(), controller.historyPagingUiActions, onLoadLatest = { revealLatest() }) {
                        if (currentServer()) { cancelPrompt(); ownTarget = null; readingMode(false); controller.loadEarlierHistory() }
                    }
                }
            }
            if (history == null && state.historyBusy) Box(Modifier.align(Alignment.TopCenter).padding(top = headerInset + 10.dp)) {
                FloatingReadLoading(stringResource(R.string.history_initial_loading), Modifier.testTag("history-initial-loading"))
            }
            if (awayFromLatest || newerHidden) Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHigh, shadowElevation = 4.dp, modifier = Modifier.align(Alignment.BottomCenter).padding(bottom = 10.dp)) {
                IconButton(onClick = { revealLatest() }, modifier = Modifier.testTag("scroll-to-latest")) { ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.ui_scroll_latest)) }
            }
            if (history != null && !historyFindOpen) Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHigh, shadowElevation = 4.dp,
                modifier = Modifier.align(Alignment.BottomStart).padding(start = 16.dp, bottom = 10.dp)) {
                IconButton(onClick = { cancelPrompt(); historyFindOpen = true }, modifier = Modifier.testTag("history-search-open")) {
                    ChatIcon(ChatGlyph.Search, stringResource(R.string.history_search_open))
                }
            }
            if (history != null && history.turns.isNotEmpty()) Column(Modifier.align(Alignment.BottomEnd).padding(end = 16.dp, bottom = 10.dp), horizontalAlignment = Alignment.End) {
                if (!panelSeek && (promptError != null || noPrompt)) Surface(shape = RoundedCornerShape(14.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh,
                    modifier = Modifier.widthIn(max = 260.dp).padding(bottom = 4.dp).testTag("last-prompt-status")) {
                    Column(Modifier.padding(10.dp)) {
                        Text(promptError?.let { userErrorText(it) } ?: stringResource(R.string.history_prompt_none), style = MaterialTheme.typography.bodySmall)
                        if (promptError != null) TextButton(onClick = ::seekPrompt, modifier = Modifier.testTag("last-prompt-retry")) { Text(stringResource(R.string.ui_retry)) }
                    }
                }
                if (seekingPrompt && !panelSeek) Text(stringResource(R.string.history_prompt_loading), style = MaterialTheme.typography.labelSmall,
                    modifier = Modifier.testTag("last-prompt-loading").background(MaterialTheme.colorScheme.surfaceContainerHigh, RoundedCornerShape(8.dp)).padding(8.dp))
                Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHigh, shadowElevation = 4.dp) {
                    IconButton(enabled = !seekingPrompt || !panelSeek, onClick = { if (seekingPrompt) cancelPrompt() else seekPrompt() }, modifier = Modifier.testTag("scroll-to-last-prompt")) {
                        if (seekingPrompt && !panelSeek) Box(Modifier.size(24.dp), contentAlignment = Alignment.Center) {
                            CircularProgressIndicator(Modifier.fillMaxSize(), strokeWidth = 1.5.dp)
                            ChatIcon(ChatGlyph.Close, stringResource(R.string.history_prompt_cancel), Modifier.size(13.dp))
                        }
                        else ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.history_prompt_jump), Modifier.rotate(180f))
                    }
                }
            }
        }
        if (historyFindOpen) HistoryFindPanel(historyQuery, onQuery = { value ->
            if (value != historyQuery) { cancelPrompt(); historyQuery = value; searchTarget = null }
        }, hasMatch = searchTarget != null, busy = seekingPrompt && panelSeek, available = !seekingPrompt,
            error = promptError.takeIf { panelSeek }, noResult = noPrompt.takeIf { panelSeek } == true, lastSeek = lastSeek,
            onFind = { seekText(HistorySeekDirection.Older, restart = true) }, onOlderMatch = { seekText(HistorySeekDirection.Older) },
            onNewerMatch = { seekText(HistorySeekDirection.Newer) }, onOlderRequest = { seekOwn(HistorySeekDirection.Older) },
            onNewerRequest = { seekOwn(HistorySeekDirection.Newer) }, onRetry = { seekHistory(lastSeek, true) }, onCancel = ::cancelPrompt,
            onClose = { cancelPrompt(); historyFindOpen = false; searchTarget = null })
        Box(Modifier.heightIn(max = footerHeight)) {
            Column {
                // Measure the editor first. Supporting controls share the remaining
                // viewport below the floating header, including with the IME open.
                Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()).testTag("conversation-support")) {
                    val activity = state.activityProgressUi()
                    val showPredictionStatus = (composer.predictionBusy || (showPrediction && composer.predictionUnavailable)) &&
                        activity.failure == null && activity.phase != "running" && activity.phase != "waiting"
                    if (showPredictionStatus) ComposerPredictionFeedback(busy = composer.predictionBusy)
                    else ChatActivityProgress(activity, controller::refreshActivity, controller::retryTurn)
                    if (savedActivity != null && rows.none { it.turn.id == savedActivity.turnId && it.serverProjected })
                        LiveSubagents(state.subagentsUi(), controller.subagentsUiActions)
                    if (!state.isSubagent) {
                        ChatQuestions(state.questionsUi(), controller.questionsUiActions)
                    }
                }
                ConversationProblems(state.conversationProblemsUi(expandedWork.toSet()), controller::retryConversationProblems)
                state.messageEdit?.takeUnless { it.visible }?.let { edit ->
                    TextButton(onClick = { controller.resumeMessageEdit(edit.contextId) }, modifier = Modifier.testTag("edit-message-resume")) {
                        Text(stringResource(R.string.edit_message_resume))
                    }
                }
                if (state.isSubagent) SubagentReadOnlyNotice()
                else ChatComposer(
                    composer, composerActions,
                    showPrediction = showPrediction,
                    onPredictionRequest = { revealLatest() },
                    onSend = { revealLatest(animate = false) },
                )
            }
        }
    }
    }
    }
}

@Composable fun ErrorCard(message: String, retry: () -> Unit, modifier: Modifier = Modifier, actionLabel: String = stringResource(R.string.ui_retry)) {
    Surface(modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.errorContainer, shape = RoundedCornerShape(12.dp)) {
        Row(Modifier.padding(start = 12.dp, end = 4.dp, top = 4.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) { Text(userErrorText(message), Modifier.weight(1f), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onErrorContainer); TextButton(onClick = retry) { Text(actionLabel) } }
    }
}
