package dev.codex.mobile

import androidx.annotation.StringRes
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive

internal enum class SettingsPage(@get:StringRes val title: Int) {
    Overview(R.string.ui_settings),
    Computers(R.string.settings_computers),
    Computer(R.string.settings_computer),
    Notifications(R.string.push_settings_title),
    NotificationComputer(R.string.push_pc_delivery_title),
    Dictation(R.string.settings_dictation_tab),
    Appearance(R.string.ui_appearance),
    Updates(R.string.app_updates_title)
}

@Composable internal fun SettingsScreen(
    page: SettingsPage,
    inspectedComputer: String?,
    state: ScreenState,
    controller: MobileController,
    notificationProfiles: List<PushUiBinding>,
    inspectedNotificationProfile: String?,
    openPage: (SettingsPage) -> Unit,
    inspectComputer: (String) -> Unit,
    inspectNotificationProfile: (String) -> Unit
) {
    val computerListScroll = rememberScrollState()
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val showsComputers = page == SettingsPage.Computers || page == SettingsPage.Computer
    val reachability = remember(controller, showsComputers, state.savedServers, state.serverSelectionGeneration) {
        mutableStateMapOf<String, ComputerReachability>()
    }
    LaunchedEffect(controller, state.savedServers, state.serverSelectionGeneration) {
        controller.refreshDictationServers()
    }
    LaunchedEffect(controller, lifecycle, showsComputers, state.savedServers, state.serverSelectionGeneration) {
        if (!showsComputers || state.savedServers.isEmpty()) return@LaunchedEffect
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            reachability.clear()
            while (isActive) {
                controller.observeComputerReachability(state.savedServers) { origin, result ->
                    reachability[origin] = result
                }
                delay(30_000)
            }
        }
    }
    key(if (page == SettingsPage.NotificationComputer) SettingsPage.Notifications else page) {
        when (page) {
            SettingsPage.Overview -> SettingsOverview(state, openPage)
            SettingsPage.Computers -> ComputerList(state, controller, computerListScroll, reachability, inspectComputer)
            SettingsPage.Computer -> if (inspectedComputer != null && inspectedComputer in state.savedServers) {
                val profile = notificationProfiles.firstOrNull { it.serverUrl == inspectedComputer }
                ComputerDetails(state, inspectedComputer, controller, reachability[inspectedComputer],
                    profile?.let { { inspectNotificationProfile(it.profileId) } })
            } else ComputerList(state, controller, computerListScroll, reachability, inspectComputer)
            SettingsPage.Notifications, SettingsPage.NotificationComputer -> NotificationSettings(
                state, notificationProfiles,
                inspectedNotificationProfile.takeIf { page == SettingsPage.NotificationComputer },
                inspectNotificationProfile, { openPage(SettingsPage.Computers) }
            )
            SettingsPage.Dictation -> DictationSettings(state, controller::refreshDictationServers,
                controller::saveDictationProvider, controller::clearDictationProvider)
            SettingsPage.Appearance -> AppearanceSettings(state, controller)
            SettingsPage.Updates -> AppUpdateSettingsRoute()
        }
    }
}

@Composable internal fun SettingsColumn(
    scroll: ScrollState = rememberScrollState(),
    content: @Composable ColumnScope.() -> Unit
) {
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(
            Modifier.widthIn(max = 560.dp).fillMaxSize().verticalScroll(scroll)
                .padding(horizontal = 20.dp, vertical = 12.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
            content = content
        )
    }
}

@Composable internal fun SettingsGroup(@StringRes title: Int, content: @Composable ColumnScope.() -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(stringResource(title), Modifier.padding(start = 4.dp).semantics { heading() }, style = MaterialTheme.typography.labelLarge,
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.surfaceContainer) {
            Column(content = content)
        }
    }
}

@Composable private fun SettingsRow(
    glyph: ChatGlyph,
    @StringRes title: Int,
    subtitle: String,
    tag: String,
    onClick: () -> Unit
) {
    SettingsSectionRow(stringResource(title), tag, onClick, glyph) {
        SettingsRowSubtitle(subtitle)
    }
}

@Composable internal fun SettingsSectionRow(
    title: String,
    tag: String,
    onClick: () -> Unit,
    glyph: ChatGlyph? = null,
    subtitle: @Composable ColumnScope.() -> Unit = {}
) {
    Row(
        Modifier.fillMaxWidth().testTag(tag).clickable(role = Role.Button, onClick = onClick)
            .heightIn(min = 62.dp).padding(horizontal = 12.dp, vertical = 9.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        if (glyph != null) SettingsGlyph(glyph)
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
            subtitle()
        }
        ChatIcon(ChatGlyph.ChevronRight, tint = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(17.dp))
    }
}

@Composable internal fun SettingsRowSubtitle(text: String, modifier: Modifier = Modifier) {
    Text(text, modifier, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
        maxLines = 2, overflow = TextOverflow.Ellipsis)
}

@Composable private fun SettingsGlyph(glyph: ChatGlyph) {
    Surface(shape = RoundedCornerShape(10.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh) {
        Box(Modifier.size(36.dp), contentAlignment = Alignment.Center) {
            ChatIcon(glyph, modifier = Modifier.size(19.dp))
        }
    }
}

@Composable private fun SettingsOverview(state: ScreenState, openPage: (SettingsPage) -> Unit) {
    val pc = state.serverLabel(state.serverUrl)
    val dictationPc = preferredDictationServer(state.dictationServerStatuses)
    val dictationSummary = when {
        dictationPc != null -> stringResource(R.string.settings_dictation_pc, state.serverLabel(dictationPc))
        state.dictationProvider.endpoint.isNotBlank() -> stringResource(R.string.settings_dictation_fallback)
        else -> stringResource(R.string.settings_dictation_summary)
    }
    SettingsColumn {
        SettingsGroup(R.string.ui_connection) {
            SettingsRow(ChatGlyph.Monitor, R.string.settings_computers, stringResource(R.string.settings_active_pc, pc),
                "settings-computers") { openPage(SettingsPage.Computers) }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            SettingsRow(ChatGlyph.Bell, R.string.push_settings_title, stringResource(R.string.settings_notifications_all_pcs),
                "settings-notifications") { openPage(SettingsPage.Notifications) }
        }
        SettingsGroup(R.string.settings_on_phone) {
            SettingsRow(ChatGlyph.Mic, R.string.settings_dictation_tab, dictationSummary,
                "settings-dictation") { openPage(SettingsPage.Dictation) }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            SettingsRow(ChatGlyph.Moon, R.string.ui_appearance, stringResource(themeTitle(state.theme)),
                "settings-appearance") { openPage(SettingsPage.Appearance) }
            if (LocalAppUpdater.current != null) {
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                AppUpdateSettingsRow { openPage(SettingsPage.Updates) }
            }
        }
        Text(
            stringResource(R.string.settings_app_version, BuildConfig.VERSION_NAME, BuildConfig.VERSION_CODE),
            modifier = Modifier.align(Alignment.CenterHorizontally).testTag("settings-app-version"),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
    }
}

@Composable private fun ComputerList(
    state: ScreenState,
    controller: MobileController,
    scroll: ScrollState,
    reachability: Map<String, ComputerReachability>,
    inspect: (String) -> Unit
) {
    var addComputer by rememberSaveable { mutableStateOf(false) }
    var editingOrigin by rememberSaveable { mutableStateOf<String?>(null) }
    val canChange = state.canChangeSavedComputers
    SettingsColumn(scroll) {
        state.savedServers.forEach { origin ->
            val active = origin == state.serverUrl
            val name = state.serverNames[origin]
            Surface(
                shape = RoundedCornerShape(18.dp),
                color = if (active) MaterialTheme.colorScheme.surfaceContainerHigh else MaterialTheme.colorScheme.surfaceContainer,
                border = BorderStroke(1.dp, if (active) MaterialTheme.colorScheme.outline else MaterialTheme.colorScheme.outlineVariant)
            ) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Row(
                        Modifier.weight(1f).testTag("saved-server-$origin")
                            .clickable(role = Role.Button) { inspect(origin) }.padding(start = 12.dp, top = 12.dp, bottom = 12.dp),
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        SettingsGlyph(ChatGlyph.Monitor)
                        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                            Text(name ?: origin, style = MaterialTheme.typography.titleMedium,
                                maxLines = 2, overflow = TextOverflow.Ellipsis)
                            ComputerMetadata(origin, reachability[origin], state.dictationServerStatuses[origin], active)
                        }
                        ChatIcon(ChatGlyph.ChevronRight, modifier = Modifier.size(17.dp),
                            tint = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                    IconButton(onClick = { editingOrigin = origin }, enabled = canChange,
                        modifier = Modifier.testTag("server-rename-$origin")) {
                        ChatIcon(ChatGlyph.Edit, stringResource(R.string.servers_rename_action, name ?: origin))
                    }
                }
            }
        }
        ServerSwitchStatus(state)
        OutlinedButton(
            onClick = { controller.cancelPair(); addComputer = true },
            enabled = canChange,
            modifier = Modifier.fillMaxWidth().testTag("server-add")
        ) {
            ChatIcon(ChatGlyph.Plus, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(8.dp))
            Text(stringResource(R.string.settings_add_computer))
        }
    }
    editingOrigin?.takeIf { it in state.savedServers }?.let { origin ->
        RenameServerDialog(origin, state.serverNames[origin], canChange, controller::renameServer) { editingOrigin = null }
    }
    if (addComputer) AddServerDialog(state, controller::pair) {
        controller.cancelPair()
        addComputer = false
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable private fun ComputerMetadata(
    origin: String,
    reachability: ComputerReachability?,
    dictation: DictationServerStatus?,
    active: Boolean
) {
    val connectivity = when (reachability) {
        ComputerReachability.Reachable -> R.string.settings_computer_reachable
        ComputerReachability.Unreachable -> R.string.settings_computer_unreachable
        ComputerReachability.Unverified, null -> null
    }
    val supportsDictation = dictation == DictationServerStatus.Available || dictation == DictationServerStatus.Legacy
    if (connectivity == null && !supportsDictation && !active) return
    FlowRow(
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalArrangement = Arrangement.spacedBy(2.dp),
        itemVerticalAlignment = Alignment.CenterVertically
    ) {
        if (connectivity != null) {
            val statusColor = if (reachability == ComputerReachability.Unreachable) MaterialTheme.colorScheme.error
                else MaterialTheme.colorScheme.onSurface
            Row(horizontalArrangement = Arrangement.spacedBy(5.dp), verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.size(6.dp).background(statusColor, CircleShape))
                Text(stringResource(connectivity), style = MaterialTheme.typography.labelMedium, color = statusColor,
                    modifier = Modifier.testTag("settings-computer-connectivity-$origin"))
            }
        }
        if (supportsDictation) {
            Text(stringResource(R.string.settings_computer_supports_dictation),
                style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.testTag("settings-computer-dictation-$origin"))
        }
        if (active) {
            Text(stringResource(R.string.settings_active_for_chats),
                style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.testTag("settings-computer-active-$origin"))
        }
    }
}

@Composable private fun ComputerDetails(
    state: ScreenState,
    origin: String,
    controller: MobileController,
    reachability: ComputerReachability?,
    showNotifications: (() -> Unit)?
) {
    val active = origin == state.serverUrl
    val name = state.serverNames[origin]
    val canChange = state.canChangeSavedComputers
    var rename by rememberSaveable(origin) { mutableStateOf(false) }
    var disconnect by rememberSaveable(origin) { mutableStateOf(false) }
    SettingsColumn {
        Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.surfaceContainer,
            modifier = Modifier.fillMaxWidth()) {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                SettingsGlyph(ChatGlyph.Monitor)
                Text(name ?: origin, style = MaterialTheme.typography.headlineSmall)
                ComputerMetadata(origin, reachability, state.dictationServerStatuses[origin], active)
                if (name != null) Text(origin, style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                if (!active) Button(onClick = { controller.switchServer(origin) }, enabled = canChange,
                    modifier = Modifier.testTag("settings-activate-server")) {
                    Text(stringResource(R.string.settings_make_active))
                }
                OutlinedButton(onClick = { rename = true }, enabled = canChange,
                    modifier = Modifier.testTag("server-rename-$origin")) {
                    Text(stringResource(R.string.servers_rename_title))
                }
            }
        }
        ServerSwitchStatus(state)
        if (active) DesktopApplicationSettingsRoute(controller.desktopApplicationState, controller.desktopApplicationActions)
        if (showNotifications != null) {
            Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.surfaceContainer) {
                SettingsRow(ChatGlyph.Bell, R.string.push_settings_title,
                    stringResource(R.string.settings_notifications_pc, state.serverLabel(origin)),
                    "settings-computer-notifications", showNotifications)
            }
        }
        if (active) {
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            OutlinedButton(onClick = { disconnect = true }, enabled = canChange,
                modifier = Modifier.testTag("logout")) {
                Text(stringResource(R.string.settings_disconnect), color = MaterialTheme.colorScheme.error)
            }
            if (state.remoteLogoutPending) {
                Text(stringResource(R.string.remote_logout_failed), color = MaterialTheme.colorScheme.error,
                    modifier = Modifier.testTag("remote-logout-error"))
                OutlinedButton(onClick = controller::retryRemoteLogout, enabled = canChange,
                    modifier = Modifier.testTag("logout-cleanup-retry")) { Text(stringResource(R.string.logout_retry)) }
            }
        } else {
            Text(stringResource(R.string.settings_inactive_services), style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
    if (rename) RenameServerDialog(origin, name, canChange, controller::renameServer) { rename = false }
    if (disconnect && active) AlertDialog(
        onDismissRequest = { disconnect = false },
        title = { Text(stringResource(R.string.settings_disconnect_title)) },
        text = { Text(stringResource(R.string.ui_sign_out_note)) },
        confirmButton = {
            TextButton(onClick = { disconnect = false; controller.logout() }, enabled = canChange) {
                Text(stringResource(R.string.settings_disconnect), color = MaterialTheme.colorScheme.error)
            }
        },
        dismissButton = { TextButton(onClick = { disconnect = false }) { Text(stringResource(R.string.ui_cancel)) } }
    )
}

@Composable private fun AppearanceSettings(state: ScreenState, controller: MobileController) {
    SettingsColumn {
        SettingsGroup(R.string.settings_theme) {
            Column(Modifier.selectableGroup()) {
                listOf("dark", "light", "system").forEachIndexed { index, value ->
                    if (index > 0) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                    Row(
                        Modifier.fillMaxWidth().testTag("theme-$value")
                            .selectable(selected = state.theme == value, role = Role.RadioButton) { controller.theme(value) }
                            .heightIn(min = 52.dp).padding(horizontal = 16.dp, vertical = 10.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        val title = stringResource(themeTitle(value))
                        Text(title, Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge)
                        if (state.theme == value) ChatIcon(ChatGlyph.Check, stringResource(R.string.ui_theme_selected, title),
                            modifier = Modifier.size(20.dp))
                    }
                }
            }
        }
        SettingsGroup(R.string.settings_screen) {
            Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(R.string.ui_keep_screen_on), Modifier.weight(1f), style = MaterialTheme.typography.bodyMedium)
                Switch(state.keepAwake, controller::keepAwake, modifier = Modifier.testTag("keep-awake"))
            }
        }
    }
}

@StringRes private fun themeTitle(value: String) = when (value) {
    "dark" -> R.string.ui_dark
    "light" -> R.string.ui_light
    else -> R.string.ui_system
}
