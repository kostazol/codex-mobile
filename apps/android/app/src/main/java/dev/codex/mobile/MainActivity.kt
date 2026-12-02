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
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.onGloballyPositioned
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
import kotlinx.coroutines.launch
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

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
            LaunchedEffect(state.privateStateRestored, state.serverUrl, state.session?.serverId, state.session?.deviceId,
                state.serverSwitchBusy, state.pairing, state.privateClearBusy, state.privateClearPending, notice) {
                val pending = notice ?: return@LaunchedEffect
                if (!state.privateStateRestored || pushTarget.value !== pending) return@LaunchedEffect
                val profile = pending.getStringExtra("pushProfile")
                val enabled = profile == null || withContext(Dispatchers.IO) {
                    runCatching { PushStore.read(this@MainActivity, profile).enabled }.getOrDefault(false)
                }
                if (pushTarget.value !== pending) return@LaunchedEffect
                if (enabled && !vm.controller.openPushTarget(pending.getStringExtra("pushServer"), pending.getStringExtra("pushDevice"),
                        pending.getStringExtra("pushThread"), profile)) return@LaunchedEffect
                pending.removeExtra("pushServer"); pending.removeExtra("pushDevice"); pending.removeExtra("pushThread")
                pending.removeExtra("pushProfile")
                pushTarget.compareAndSet(pending, null)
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
    key(state.serverUrl, state.session?.serverId, state.session?.deviceId, state.session?.accountEpoch, serverGeneration) {
        ConnectedScreen(state, controller)
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable private fun ConnectedScreen(state: ScreenState, controller: MobileController) {
    var settingsPages by rememberSaveable { mutableStateOf(arrayListOf<SettingsPage>()) }
    var inspectedComputer by rememberSaveable { mutableStateOf<String?>(null) }
    var inspectedNotificationProfile by rememberSaveable { mutableStateOf<String?>(null) }
    val settingsPage = settingsPages.lastOrNull()
    val settings = settingsPage != null
    val notificationProfiles = when (settingsPage) {
        SettingsPage.Computer, SettingsPage.Notifications, SettingsPage.NotificationComputer -> controller.notificationProfiles()
        else -> emptyList()
    }
    fun openSettings(page: SettingsPage) {
        val existing = settingsPages.indexOf(page)
        settingsPages = ArrayList(if (existing == -1) settingsPages + page else settingsPages.take(existing + 1))
    }
    fun backInSettings() {
        settingsPages = ArrayList(settingsPages.dropLast(1))
    }
    LaunchedEffect(settingsPage, inspectedComputer, state.savedServers) {
        if (settingsPage == SettingsPage.Computer && inspectedComputer !in state.savedServers) backInSettings()
    }
    LaunchedEffect(settingsPage, inspectedNotificationProfile, notificationProfiles) {
        if (settingsPage == SettingsPage.NotificationComputer &&
            notificationProfiles.none { it.profileId == inspectedNotificationProfile }) backInSettings()
    }
    var browseProjects by rememberSaveable { mutableStateOf(false) }
    var quickPicker by remember { mutableStateOf(false) }
    var serverPicker by rememberSaveable { mutableStateOf(false) }
    var overflow by remember { mutableStateOf(false) }
    var contentTop by remember { mutableFloatStateOf(0f) }
    var composerTop by remember { mutableFloatStateOf(0f) }
    val density = LocalDensity.current
    val drawer = rememberDrawerState(DrawerValue.Closed)
    val drawerVisible = drawer.currentValue == DrawerValue.Open || drawer.targetValue == DrawerValue.Open
    val scope = rememberCoroutineScope()
    val keyboard = LocalSoftwareKeyboardController.current
    val multipleServers = state.savedServers.size > 1
    val updateSnackbar = remember { SnackbarHostState() }
    val openChats = { quickPicker = false; keyboard?.hide(); scope.launch { drawer.open() }; Unit }
    LaunchedEffect(state.createdChatId) {
        if (state.createdChatId != null) {
            overflow = false; quickPicker = false; settingsPages = arrayListOf(); keyboard?.hide(); drawer.close(); controller.consumeCreatedChat()
        }
    }
    BackHandler(settings || drawerVisible || quickPicker || state.subagentsVisible || state.selectedId != null) {
        when { state.sessionStatusVisible -> controller.closeSessionStatus(); state.subagentsVisible -> controller.closeSubagents(); quickPicker -> quickPicker = false; drawerVisible -> scope.launch { drawer.close() }; settings -> backInSettings(); state.parentChat != null -> controller.backToParent(); else -> controller.select(null) }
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
    if (state.session == null) { PairScreen(state, controller); return }
    val questionThread = state.selectedId?.takeIf { !state.isSubagent && !settings && !drawerVisible && !quickPicker }
    val serverGeneration = state.serverSelectionGeneration
    if (questionThread != null) DisposableEffect(controller, questionThread, serverGeneration) {
        if (controller.state.value.serverSelectionGeneration == serverGeneration) controller.questionConversationVisible(questionThread, true)
        onDispose {
            if (controller.state.value.serverSelectionGeneration == serverGeneration) controller.questionConversationVisible(questionThread, false)
        }
    }
    ModalNavigationDrawer(drawerState = drawer, gesturesEnabled = drawer.isOpen && !settings, drawerContent = {
        ModalDrawerSheet(Modifier.fillMaxWidth().widthIn(max = 440.dp).testTag("navigation-drawer"), drawerContainerColor = MaterialTheme.colorScheme.surfaceContainerLow) {
            if (drawer.currentValue == DrawerValue.Open || drawer.targetValue == DrawerValue.Open) {
            Row(Modifier.fillMaxWidth().height(56.dp).padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = { scope.launch { drawer.close() } }) { ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_close_chats)) }
                Text("Codex", style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f))
                if (state.savedServers.size > 1) TextButton(onClick = { serverPicker = true }, modifier = Modifier.testTag("drawer-servers")) {
                    Text(stringResource(R.string.servers_title))
                }
            }
            Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilterChip(selected = !browseProjects, onClick = { browseProjects = false }, label = { Text(stringResource(R.string.ui_chats)) }, modifier = Modifier.weight(1f).testTag("drawer-chats"))
                FilterChip(selected = browseProjects, onClick = { browseProjects = true; controller.refreshProjects() }, label = { Text(stringResource(R.string.ui_projects)) }, leadingIcon = { ChatIcon(ChatGlyph.Folder, modifier = Modifier.size(16.dp)) }, modifier = Modifier.weight(1f).testTag("drawer-projects"))
            }
            val selectChat: (String) -> Unit = { controller.select(it); settingsPages = arrayListOf(); scope.launch { drawer.close() } }
            if (browseProjects) ProjectBrowser(state, controller, selectChat, Modifier.weight(1f))
            else ChatList(state, selectChat, controller::moreChats, controller::retry, Modifier.weight(1f))
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            TextButton(onClick = { scope.launch { drawer.close() }; openSettings(SettingsPage.Overview) }, modifier = Modifier.fillMaxWidth().padding(8.dp).testTag("drawer-settings")) { ChatIcon(ChatGlyph.Settings); Spacer(Modifier.width(10.dp)); Text(stringResource(R.string.ui_settings)); Spacer(Modifier.weight(1f)) }
            }
        }
    }) {
        if (!settings && !drawerVisible && !quickPicker && !recordingActive) {
            AppUpdateNotice(updateSnackbar) {
                keyboard?.hide()
                openSettings(SettingsPage.Overview)
                openSettings(SettingsPage.Updates)
            }
        }
        Scaffold(modifier = Modifier.testTag("chat-canvas"), containerColor = MaterialTheme.colorScheme.background,
            snackbarHost = { SnackbarHost(updateSnackbar) }, topBar = {
            val canvas = MaterialTheme.colorScheme.background
            val headerFrame = Modifier.fillMaxWidth()
                .background(Brush.verticalGradient(listOf(canvas, canvas.copy(alpha = .88f), Color.Transparent)))
                .statusBarsPadding().padding(horizontal = 14.dp, vertical = 12.dp).testTag("remote-header")
            if (settingsPage != null) {
                val computerName = if (settingsPage == SettingsPage.NotificationComputer) {
                    notificationProfiles.firstOrNull { it.profileId == inspectedNotificationProfile }
                        ?.let { state.serverLabel(it.serverUrl) }
                } else null
                val header = if (computerName != null) headerFrame.heightIn(min = 48.dp) else headerFrame.height(48.dp)
                SettingsHeader(settingsPage, computerName, ::backInSettings, header)
            } else Row(headerFrame.height(48.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainer, border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant)) {
                    IconButton(
                        onClick = {
                            if (state.parentChat != null) { quickPicker = false; keyboard?.hide(); controller.backToParent() }
                            else openChats()
                        },
                        modifier = Modifier.size(48.dp).then(if (state.parentChat != null) Modifier.testTag("subagent-back") else Modifier)
                    ) {
                        val description = when {
                            state.parentChat != null -> R.string.ui_back_parent
                            state.selectedId != null -> R.string.ui_back_chats
                            else -> R.string.ui_open_chats
                        }
                        ChatIcon(if (state.selectedId != null) ChatGlyph.Back else ChatGlyph.Menu, stringResource(description))
                    }
                }
                Surface(onClick = { keyboard?.hide(); quickPicker = !quickPicker }, enabled = state.selectedId != null || multipleServers, shape = RoundedCornerShape(28.dp), color = MaterialTheme.colorScheme.surfaceContainer, border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), modifier = Modifier.weight(1f).height(48.dp).testTag("chat-switcher")) {
                    Column(Modifier.padding(horizontal = 16.dp), verticalArrangement = Arrangement.Center) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text(state.selectedChat?.title ?: if (state.selectedId != null) stringResource(R.string.ui_conversation) else "Codex", maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.titleSmall.copy(fontSize = 14.sp, lineHeight = 18.sp), color = MaterialTheme.colorScheme.onSurface, modifier = Modifier.weight(1f))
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
                        IconButton(onClick = { overflow = true; if (state.selectedId != null) controller.refreshSessionStatus() }, modifier = Modifier.size(48.dp).testTag("header-overflow")) { ChatIcon(ChatGlyph.More, stringResource(R.string.ui_chat_options)) }
                    }
                    DropdownMenu(expanded = overflow, onDismissRequest = { overflow = false }) {
                        ChatOptionsMenuItems(state.chatMenuUi(),
                            onStatus = { overflow = false; quickPicker = false; keyboard?.hide(); controller.openSessionStatus() },
                            onNewChat = { overflow = false; quickPicker = false; keyboard?.hide(); controller.createChatInCurrentProject() },
                            onRename = { overflow = false; quickPicker = false; controller.openChatRename() },
                            onSubagents = { overflow = false; quickPicker = false; keyboard?.hide(); controller.openSubagents() },
                            onRefresh = { overflow = false; controller.retry() },
                            onCopied = { overflow = false },
                            readWorkingDirectory = controller::readSelectedWorkingDirectory,
                            isMenuOpen = { overflow })
                    }
                }
            }
        }) { padding ->
            val floatingHeader = !settings && state.selectedId != null
            val appliedPadding = if (floatingHeader) PaddingValues(bottom = padding.calculateBottomPadding()) else padding
            val headerInset = if (floatingHeader) padding.calculateTopPadding() else 0.dp
            BoxWithConstraints(Modifier.padding(appliedPadding).consumeWindowInsets(appliedPadding).fillMaxSize().onGloballyPositioned { contentTop = it.boundsInRoot().top + with(density) { headerInset.toPx() } }) {
                Box(Modifier.fillMaxSize().then(if (quickPicker) Modifier.clearAndSetSemantics { } else Modifier)) {
                when {
                    settingsPage != null -> SettingsScreen(
                        settingsPage, inspectedComputer, state, controller, notificationProfiles,
                        inspectedNotificationProfile, ::openSettings,
                        inspectComputer = { origin ->
                            inspectedComputer = origin
                            openSettings(SettingsPage.Computer)
                        },
                        inspectNotificationProfile = { profileId ->
                            inspectedNotificationProfile = profileId
                            openSettings(SettingsPage.NotificationComputer)
                        }
                    )
                    state.selectedId != null -> key(state.selectedId) { HistoryScreen(state, controller, headerInset) { composerTop = it } }
                    else -> ChatList(state, controller::select, controller::moreChats, controller::retry)
                }
                }
                if (quickPicker && (state.selectedId != null || multipleServers)) {
                    Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = .25f)).clickable { quickPicker = false })
                    val pickerHeight = if (state.selectedId != null && composerTop > contentTop) with(density) { (composerTop - contentTop).toDp() } else maxHeight
                    Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.surfaceContainerLow, shadowElevation = 8.dp,
                         modifier = Modifier.align(Alignment.TopCenter).padding(start = 8.dp, end = 8.dp, top = headerInset + 4.dp, bottom = 4.dp).fillMaxWidth().heightIn(max = (pickerHeight - headerInset - 8.dp).coerceAtLeast(96.dp)).testTag("quick-chat-picker")) {
                        Column {
                            Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                                Text(stringResource(R.string.ui_switch_chat), style = MaterialTheme.typography.titleSmall, modifier = Modifier.weight(1f))
                                IconButton(onClick = { quickPicker = false }, modifier = Modifier.testTag("quick-chat-close")) { ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_close_switcher)) }
                            }
                            if (multipleServers) QuickServerPicker(state, controller, { quickPicker = false }, Modifier.weight(1f))
                            else ChatList(state, { controller.select(it); quickPicker = false }, controller::moreChats, controller::retry, Modifier.weight(1f))
                        }
                    }
                }
            }
        }
    }
    if (serverPicker) ServerPicker(state, controller::switchServer, onDismiss = { serverPicker = false })
    if (state.sessionStatusVisible) SessionStatusSheet(state.sessionStatusUi(), controller.sessionStatusUiActions)
    if (state.subagentsVisible) SubagentsSheet(state.subagentsUi(), controller.subagentsUiActions)
    if (state.chatCreation != null) ChatCreationDialog(state.chatCreation, controller.chatCreationUiActions)
    state.chatRename?.let { ChatRenameDialog(it, controller.chatRenameUiActions) }
    state.branch?.let { BranchDialog(it, controller.branchUiActions) }
    MessageAttachmentPreview(state.messageMediaUi(includePreview = true), controller.messageMediaUiActions)
}

@Composable private fun SettingsHeader(page: SettingsPage, computerName: String?, onBack: () -> Unit, modifier: Modifier) {
    val backSize = 48.dp
    val overview = page == SettingsPage.Overview
    Box(modifier) {
        Text(
            computerName ?: stringResource(page.title),
            modifier = Modifier.align(Alignment.Center).padding(horizontal = backSize + 8.dp).semantics { heading() }
                .then(if (computerName != null) Modifier.testTag("settings-notification-pc") else Modifier),
            textAlign = TextAlign.Center,
            maxLines = if (computerName != null) 2 else 1,
            overflow = TextOverflow.Ellipsis,
            style = MaterialTheme.typography.titleSmall.copy(fontSize = 14.sp, lineHeight = 18.sp),
            color = MaterialTheme.colorScheme.onSurface
        )
        Surface(
            modifier = Modifier.align(Alignment.CenterStart),
            shape = CircleShape,
            color = MaterialTheme.colorScheme.surfaceContainer,
            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant)
        ) {
            IconButton(
                onClick = onBack,
                modifier = Modifier.size(backSize).then(if (overview) Modifier else Modifier.testTag("settings-back"))
            ) {
                ChatIcon(ChatGlyph.Back, stringResource(if (overview) R.string.ui_back_chats else R.string.settings_back))
            }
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

@Composable internal fun ChatList(state: ScreenState, select: (String) -> Unit, more: () -> Unit, retry: () -> Unit, modifier: Modifier = Modifier) {
    val list = rememberLazyListState()
    var query by rememberSaveable { mutableStateOf("") }
    val listDescription = semanticCount(R.plurals.semantic_chats, state.catalog?.let { it.priority.size + it.recent.size } ?: 0)
    val matching: (Chat) -> Boolean = { query.isBlank() || it.title.contains(query, ignoreCase = true) || it.project?.contains(query, ignoreCase = true) == true }
    LaunchedEffect(list, state.catalog?.nextCursor, query) {
        snapshotFlow { query.isBlank() && list.isScrollInProgress && (list.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: -1) >= list.layoutInfo.totalItemsCount - 2 }
            .distinctUntilChanged().filter { it }.collect { more() }
    }
    Box(modifier.fillMaxSize()) {
    LazyColumn(Modifier.fillMaxSize().testTag("chat-list").semantics { stateDescription = listDescription }, state = list, contentPadding = PaddingValues(horizontal = 12.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
        item {
            TextField(query, { query = it }, placeholder = { Text(stringResource(R.string.ui_search_chats)) }, leadingIcon = { ChatIcon(ChatGlyph.Search, tint = MaterialTheme.colorScheme.onSurfaceVariant) }, singleLine = true,
                shape = RoundedCornerShape(28.dp), colors = TextFieldDefaults.colors(focusedIndicatorColor = Color.Transparent, unfocusedIndicatorColor = Color.Transparent, focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer, unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer), modifier = Modifier.fillMaxWidth().padding(bottom = 12.dp).testTag("chat-search"))
        }
        if (query.isNotBlank()) item { Text(stringResource(R.string.ui_search_chats_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(8.dp)) }
        if (state.catalog != null && !state.catalogCurrent) item { Text(if (state.listError != null || state.freshness == "Offline · saved view") stringResource(R.string.ui_chats_offline) else stringResource(R.string.ui_chats_checking), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(8.dp)) }
        state.listError?.let { item { ErrorCard(it, retry) } }
        val priority = state.catalog?.priority.orEmpty().filter(matching)
        val recent = state.catalog?.recent.orEmpty().filter(matching)
        if (priority.isNotEmpty()) {
            item { SectionLabel(stringResource(R.string.ui_priority)) }
            items(priority, key = { it.id }) { ChatRow(displayChatSummary(state, it), it.id == state.selectedId, select) }
        }
        item { SectionLabel(stringResource(R.string.ui_recent)) }
        items(recent, key = { it.id }) { ChatRow(displayChatSummary(state, it), it.id == state.selectedId, select) }
        if (state.catalog?.nextCursor != null) item { TextButton(onClick = more, enabled = !state.listBusy, modifier = Modifier.fillMaxWidth().testTag("load-more-chats")) { Text(stringResource(R.string.ui_more_chats)) } }
        if (state.catalog != null && priority.isEmpty() && recent.isEmpty()) item { Text(if (query.isBlank()) stringResource(R.string.ui_chats_empty) else stringResource(R.string.ui_chats_no_matches), color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(12.dp)) }
        if (state.catalog?.activityCoverage == "observed") item { Text(stringResource(R.string.ui_live_status_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(8.dp)) }
    }
    if (state.catalog == null && state.listBusy) FloatingReadLoading(stringResource(R.string.ui_loading_chats), Modifier.align(Alignment.Center).testTag("chats-initial-loading"))
    }
}

@Composable internal fun SectionLabel(text: String, modifier: Modifier = Modifier) {
    Text(text, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = modifier.padding(start = 10.dp, top = 12.dp, bottom = 8.dp))
}

@Composable private fun ProjectBrowser(state: ScreenState, controller: MobileController, selectChat: (String) -> Unit, modifier: Modifier = Modifier) {
    if (state.session?.capabilities?.projects != true) {
        Box(modifier.fillMaxWidth().padding(20.dp)) { Text(stringResource(R.string.ui_projects_update_pc), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant) }
        return
    }
    Column(modifier.fillMaxWidth()) {
        if (state.selectedProjectId != null) {
            val name = if (state.selectedProjectId == PROJECTLESS_FILTER) stringResource(R.string.ui_no_project) else state.projects?.projects?.find { it.id == state.selectedProjectId }?.name ?: stringResource(R.string.ui_project)
            Row(Modifier.fillMaxWidth().padding(end = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = { controller.selectProject(null) }, modifier = Modifier.testTag("project-back")) { ChatIcon(ChatGlyph.Back, stringResource(R.string.ui_back_projects)) }
                Text(name, style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                TextButton(
                    onClick = { controller.createProjectChat(state.selectedProjectId) },
                    enabled = state.session.capabilities.createThreads && state.chatCreation?.busy != true,
                    modifier = Modifier.heightIn(min = 48.dp).testTag("project-new-chat")) {
                    ChatIcon(ChatGlyph.Plus, modifier = Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text(stringResource(R.string.new_chat))
                }
            }
            Box(Modifier.weight(1f).testTag("project-chat-list")) {
                ChatList(state.copy(catalog = state.projectChats, catalogCurrent = state.projectChatsCurrent, listBusy = state.projectChatsBusy, listError = state.projectChatsError),
                    selectChat, controller::moreProjectChats, controller::refreshProjectChats)
            }
        } else LazyColumn(Modifier.fillMaxSize().testTag("projects-list"), contentPadding = PaddingValues(12.dp)) {
            item {
                TextField(value = state.projectQuery, onValueChange = controller::searchProjects, placeholder = { Text(stringResource(R.string.ui_search_projects)) },
                    leadingIcon = { ChatIcon(ChatGlyph.Search, modifier = Modifier.size(22.dp)) }, singleLine = true,
                    trailingIcon = { if (state.projectQuery.isNotEmpty()) IconButton(onClick = { controller.searchProjects("") }, modifier = Modifier.testTag("clear-project-search")) { ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_clear_project_search)) } },
                    shape = RoundedCornerShape(28.dp), colors = TextFieldDefaults.colors(focusedIndicatorColor = Color.Transparent, unfocusedIndicatorColor = Color.Transparent, focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer, unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer),
                    modifier = Modifier.fillMaxWidth().testTag("project-search"))
            }
            item { SectionLabel(stringResource(R.string.ui_work_project)) }
            item {
                TextButton(onClick = { controller.selectProject(PROJECTLESS_FILTER) }, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("project-none")) {
                    Text(stringResource(R.string.ui_no_project), modifier = Modifier.weight(1f), color = MaterialTheme.colorScheme.onSurface)
                    ChatIcon(ChatGlyph.ChevronDown, modifier = Modifier.size(16.dp))
                }
            }
            state.projectsError?.let { item { ErrorCard(it, controller::refreshProjects) } }
            items(state.projects?.projects.orEmpty(), key = { it.id }) { project ->
                Row(Modifier.fillMaxWidth().clickable { controller.selectProject(project.id) }.heightIn(min = 56.dp).padding(horizontal = 10.dp, vertical = 8.dp).testTag("project-${project.id}"), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    ChatIcon(ChatGlyph.Folder, tint = MaterialTheme.colorScheme.onSurfaceVariant)
                    Text(project.name, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f), maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
            }
            if (state.projectsBusy) item { LinearProgressIndicator(Modifier.fillMaxWidth().padding(12.dp)) }
            if (state.projects != null && state.projects.projects.isEmpty() && !state.projectsBusy && state.projectsError == null) item { Text(if (state.projectQuery.isBlank()) stringResource(R.string.ui_projects_empty) else stringResource(R.string.ui_projects_no_matches), modifier = Modifier.padding(12.dp), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodySmall) }
            if (state.projects?.nextCursor != null) item { TextButton(onClick = controller::moreProjects, enabled = !state.projectsBusy, modifier = Modifier.fillMaxWidth().testTag("project-more")) { Text(stringResource(R.string.ui_more_projects)) } }
        }
    }
}

@Composable internal fun ChatRow(chat: Chat, selected: Boolean, select: (String) -> Unit,
    serverName: String? = null, testTag: String = "chat-${chat.id}", enabled: Boolean = true) {
    val workingLabel = stringResource(R.string.ui_working)
    val dark = MaterialTheme.colorScheme.background.red < .5f
    Surface(shape = RoundedCornerShape(12.dp), color = if (selected) MaterialTheme.colorScheme.surfaceContainerHigh else Color.Transparent, modifier = Modifier.fillMaxWidth().clickable(enabled = enabled) { select(chat.id) }.testTag(testTag)) {
        Row(Modifier.padding(horizontal = 12.dp, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                Text(chat.title, style = MaterialTheme.typography.bodyMedium, fontWeight = if (selected) FontWeight.Medium else FontWeight.Normal, maxLines = 2, overflow = TextOverflow.Ellipsis)
                if (serverName != null) Surface(shape = RoundedCornerShape(6.dp), color = MaterialTheme.colorScheme.surfaceVariant) {
                    Text(serverName, modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp), style = MaterialTheme.typography.labelSmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                chat.project?.takeIf { it.isNotBlank() }?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis) }
            }
            when (chat.phase) {
                "running" -> CircularProgressIndicator(Modifier.size(14.dp).testTag("chat-status-${chat.id}").semantics { stateDescription = workingLabel }, strokeWidth = 1.5.dp, color = MaterialTheme.colorScheme.onSurfaceVariant)
                "waiting" -> Text(stringResource(R.string.ui_needs_attention), style = MaterialTheme.typography.labelSmall, color = if (dark) Color(0xFFD5AA74) else Color(0xFF956227), modifier = Modifier.testTag("chat-status-${chat.id}"))
                else -> Unit
            }
            if (chat.queued) Text(stringResource(R.string.ui_queued), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable internal fun HistoryScreen(state: ScreenState, controller: MobileController, headerInset: Dp, onComposerTop: (Float) -> Unit) {
    val chatId = state.selectedId
    val serverGeneration = state.serverSelectionGeneration
    // A retired server can have the same chat ID as the current one.
    fun currentServer() = controller.state.value.serverSelectionGeneration == serverGeneration
    val savedUngrouped = state.displaysSavedUngroupedHistory()
    val savedActivity = state.savedHistoryActivity().takeIf { savedUngrouped }
    var expandedWork by rememberSaveable(chatId) { mutableStateOf(state.historyPosition.expandedWork) }
    val rows = remember(state.selectedId, state.history, state.timelines, state.historyGroups, state.questionAnswerReceipts, state.questions?.threadId, state.questions?.questions, state.activity?.turnId, state.historyPosition, savedUngrouped, savedActivity, expandedWork) { conversationRows(state, expandedWork.toSet()).asReversed() }
    val latestRows by rememberUpdatedState(rows)
    val restoredIndex = state.historyPosition.anchorKey?.let { key -> rows.indexOfFirst { it.containsHistoryAnchor(key) }.takeIf { it >= 0 } }
    val list = rememberLazyListState(initialFirstVisibleItemIndex = restoredIndex ?: if (savedUngrouped) state.historyPosition.index else 0, initialFirstVisibleItemScrollOffset = if (restoredIndex != null || savedUngrouped) state.historyPosition.offset else 0)
    var followLatest by remember(chatId) { mutableStateOf(state.historyPosition.followLatest) }
    fun readingMode(follow: Boolean) {
        followLatest = follow
        if (chatId != null && currentServer()) controller.rememberHistoryPosition(chatId, list.firstVisibleItemIndex, list.firstVisibleItemScrollOffset, follow,
            if (follow) null else latestRows.getOrNull(list.firstVisibleItemIndex)?.key)
    }
    val dragging by list.interactionSource.collectIsDraggedAsState()
    val currentDragging by rememberUpdatedState(dragging)
    var pagingDragRequested by remember(chatId) { mutableStateOf(false) }
    var pagingHasDrag by remember(chatId) { mutableStateOf(false) }
    LaunchedEffect(dragging) { if (dragging) { pagingDragRequested = false; pagingHasDrag = true } }
    fun loadFromGesture() {
        if (!pagingDragRequested && currentServer()) { pagingDragRequested = true; readingMode(false); controller.loadEarlierHistory(explicit = false) }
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
    val history = state.history
    val density = LocalDensity.current
    var disclosureTopSpace by remember(chatId) { mutableIntStateOf(0) }
    var disclosureAnchor by remember(chatId) { mutableStateOf<Pair<String, Int>?>(null) }
    fun anchorDisclosure(key: String) {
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
            if (target >= 0) list.requestScrollToItem(target, -offset)
            val row = rows.getOrNull(target)
            val group = row?.remoteGroup
            val loading = group != null && row.expanded && state.historyGroups[group.id]?.let { it.page == null && it.error == null } != false
            if (!loading) disclosureAnchor = null
        }
    }
    fun anchorKey(): String? = latestRows.getOrNull(list.firstVisibleItemIndex)?.key
    DisposableEffect(chatId, list, serverGeneration) {
        onDispose {
            if (chatId != null && currentServer()) controller.rememberHistoryPosition(chatId, list.firstVisibleItemIndex, list.firstVisibleItemScrollOffset, latestFollowLatest, anchorKey())
        }
    }
    LaunchedEffect(list, chatId) {
        var wasScrolling = false
        snapshotFlow { Triple(list.isScrollInProgress, list.firstVisibleItemIndex, list.firstVisibleItemScrollOffset) }
            .distinctUntilChanged().collect { (scrolling, index, offset) ->
                // Stable item keys may move the index when a new turn arrives. Only an
                // actual scroll changes whether the reader wants to follow the tail.
                if (scrolling || wasScrolling) followLatest = index == 0 && offset == 0
                if (scrolling && !followLatest && savedFollowLatest) readingMode(false)
                wasScrolling = scrolling
                if (!scrolling && chatId != null && currentServer()) controller.rememberHistoryPosition(chatId, index, offset, followLatest, anchorKey())
            }
    }
    LaunchedEffect(state.selectedId, history?.turns?.lastOrNull(), state.activity?.revision, rows.firstOrNull()) {
        if (followLatest && !list.isScrollInProgress) list.scrollToItem(0)
    }
    LaunchedEffect(list, state.selectedId) {
        snapshotFlow { currentDragging && !pagingDragRequested && !list.canScrollForward }
            .distinctUntilChanged().filter { it }.collect { loadFromGesture() }
    }
    val awayFromLatest by remember { derivedStateOf { list.firstVisibleItemIndex > 0 || list.firstVisibleItemScrollOffset > 250 } }
    val newestTurn = state.activity?.takeIf { it.threadId == chatId }?.turnId ?: history?.turns?.lastOrNull()?.id
    val newerHidden = !savedUngrouped && newestTurn != null && historySlice(state).turns.lastOrNull()?.id != newestTurn
    val historyDescription = listOf(semanticCount(R.plurals.semantic_turns, history?.turns?.size ?: 0), historyFreshnessDescription(state.freshness)).joinToString("; ")
    val imeVisible = rememberImeVisibility()
    BoxWithConstraints(Modifier.fillMaxSize().imePadding()) {
    CompositionLocalProvider(LocalConversationRecovery provides true) {
    val footerHeight = (maxHeight - headerInset).coerceAtLeast(0.dp)
    Column(Modifier.fillMaxSize()) {
        Box(Modifier.weight(1f).fillMaxWidth()) {
            if (history == null && !state.historyBusy) Text(stringResource(R.string.ui_no_messages), Modifier.align(Alignment.Center), color = MaterialTheme.colorScheme.onSurfaceVariant)
            else LazyColumn(Modifier.fillMaxSize().nestedScroll(earlierGesture).testTag("history-list").semantics { stateDescription = historyDescription }, state = list, reverseLayout = true, contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = headerInset + 12.dp + with(density) { disclosureTopSpace.toDp() }, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(if (savedUngrouped && rows.none { it.serverProjected }) 24.dp else 8.dp, Alignment.Bottom)) {
                items(rows, key = { it.key }) { row -> Box(Modifier.animateItem(fadeInSpec = tween(160), placementSpec = null, fadeOutSpec = null)) { ConversationTimelineRow(row, state.historyRowUi(row), controller.historyTimelineUiActions, onAnchorGroup = { key ->
                    anchorDisclosure(key)
                }) { key ->
                    anchorDisclosure(key)
                    expandedWork = if (key in expandedWork) expandedWork - key else (expandedWork + key).takeLast(20)
                    // The reverse list normally preserves its bottommost visible
                    // item. Keep the tapped disclosure in place instead, so the
                    // revealed source events grow below it without moving the reader.
                    if (chatId != null && currentServer()) controller.rememberHistoryPosition(chatId, list.firstVisibleItemIndex, list.firstVisibleItemScrollOffset, followLatest, anchorKey(), expandedWork)
                } } }
                if (history != null) item(key = "history-earlier-boundary") {
                    HistoryEarlier(state.historyPagingUi(), controller.historyPagingUiActions) {
                        if (currentServer()) { readingMode(false); controller.loadEarlierHistory() }
                    }
                }
            }
            if (history == null && state.historyBusy) Box(Modifier.align(Alignment.TopCenter).padding(top = headerInset + 10.dp)) {
                FloatingReadLoading(stringResource(R.string.history_initial_loading), Modifier.testTag("history-initial-loading"))
            }
            if (awayFromLatest || newerHidden) Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHigh, shadowElevation = 4.dp, modifier = Modifier.align(Alignment.BottomCenter).padding(bottom = 10.dp)) {
                IconButton(onClick = {
                    readingMode(true)
                    disclosureTopSpace = 0
                    state.timelines.filterValues { it.newerAvailable }.keys.forEach(controller::reloadTimeline)
                    scope.launch { list.animateScrollToItem(0) }
                }, modifier = Modifier.testTag("scroll-to-latest")) { ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.ui_scroll_latest)) }
            }
        }
        Box(Modifier.heightIn(max = footerHeight).onGloballyPositioned { onComposerTop(it.boundsInRoot().top) }) {
            Column {
                // Measure the editor first. Supporting controls share the remaining
                // viewport below the floating header, including with the IME open.
                Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()).testTag("conversation-support")) {
                    ChatActivityProgress(state.activityProgressUi(), controller::refreshActivity, controller::retryTurn)
                    if (savedActivity != null && rows.none { it.turn.id == savedActivity.turnId && it.serverProjected })
                        LiveSubagents(state.subagentsUi(), controller.subagentsUiActions)
                    if (!state.isSubagent) {
                        ChatQuestions(state.questionsUi(), controller.questionsUiActions)
                    }
                    if (state.sending && state.pendingSend) Text(stringResource(R.string.message_sending),
                        style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp).testTag("message-sending"))
                }
                ConversationProblems(state.conversationProblemsUi(expandedWork.toSet()), controller::retryConversationProblems)
                if (state.isSubagent) SubagentReadOnlyNotice()
                else ChatComposer(state.composerUi(), controller.composerUiActions, onSend = {
                    readingMode(true)
                    scope.launch { list.scrollToItem(0) }
                })
            }
        }
    }
    }
    }
}

@Composable fun ErrorCard(message: String, retry: () -> Unit, modifier: Modifier = Modifier, actionLabel: String = stringResource(R.string.ui_retry)) {
    Surface(modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.errorContainer, shape = RoundedCornerShape(12.dp)) {
        Row(Modifier.padding(start = 12.dp, end = 4.dp, top = 4.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) { Text(message, Modifier.weight(1f), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onErrorContainer); TextButton(onClick = retry) { Text(actionLabel) } }
    }
}
