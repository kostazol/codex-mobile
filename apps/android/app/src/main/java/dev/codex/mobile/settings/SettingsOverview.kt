package dev.codex.mobile

import androidx.annotation.StringRes
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.draw.scale
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle

@Composable internal fun SettingsOverview(
    state: ScreenState,
    controller: MobileController,
    notifications: NotificationControls,
    reachability: Map<String, ComputerReachability>,
    scroll: ScrollState,
    expanded: SettingsPage?,
    toggle: (SettingsPage) -> Unit,
    openPage: (SettingsPage) -> Unit,
    openProfile: (String) -> Unit
) {
    val colors = overviewColors()
    val dictationPc = preferredDictationServer(state.dictationServerStatuses)?.let(state::serverLabel)
    val fallback = state.dictationProvider.endpoint.isNotBlank()
    Box(Modifier.fillMaxSize().background(colors.background), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = 560.dp).fillMaxSize()) {
            Column(Modifier.weight(1f, fill = false).fillMaxWidth().verticalScroll(scroll)
                .padding(start = 16.dp, end = 16.dp, top = 6.dp, bottom = 4.dp)) {
                CurrentComputerCard(state, reachability[state.serverUrl]) { openPage(SettingsPage.Computers) }
                Text(stringResource(R.string.settings_application),
                    Modifier.padding(start = 3.dp, top = 14.dp, bottom = 9.dp).semantics { heading() },
                    style = MaterialTheme.typography.titleSmall, color = colors.text)
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    OverviewSection(ChatGlyph.Bell, R.string.push_settings_title, notifications.summary(),
                        "notifications", expanded == SettingsPage.Notifications, { toggle(SettingsPage.Notifications) }) {
                        NotificationShortcuts(notifications, reachability, openProfile)
                        SettingsLink(R.string.settings_all_notifications, "settings-notifications") {
                            openPage(SettingsPage.Notifications)
                        }
                    }
                    OverviewSection(ChatGlyph.Mic, R.string.settings_dictation_tab,
                        dictationPc ?: stringResource(if (fallback) R.string.settings_fallback else R.string.settings_providers),
                        "dictation", expanded == SettingsPage.Dictation, { toggle(SettingsPage.Dictation) }) {
                        val summary = when {
                            dictationPc != null -> stringResource(R.string.settings_dictation_pc, dictationPc)
                            state.dictationCapabilitiesBusy -> stringResource(R.string.dictation_server_checking)
                            fallback -> stringResource(R.string.settings_dictation_fallback)
                            else -> stringResource(R.string.settings_dictation_summary)
                        }
                        Text(summary, Modifier.padding(vertical = 6.dp), color = colors.muted,
                            style = MaterialTheme.typography.bodyMedium)
                        SettingsLink(R.string.settings_dictation_methods, "settings-dictation") {
                            openPage(SettingsPage.Dictation)
                        }
                    }
                    OverviewSection(ChatGlyph.Palette, R.string.ui_appearance, stringResource(themeTitle(state.theme)),
                        "appearance", expanded == SettingsPage.Appearance, { toggle(SettingsPage.Appearance) }) {
                        QuickThemeSelector(state.theme, controller::theme)
                        SettingsToggle(stringResource(R.string.settings_keep_awake), "settings-quick-awake",
                            state.keepAwake, controller::keepAwake, subtitle = stringResource(R.string.settings_while_working))
                        SettingsLink(R.string.settings_all_appearance, "settings-appearance") {
                            openPage(SettingsPage.Appearance)
                        }
                    }
                    LocalAppUpdater.current?.let { model ->
                        val update by model.state.collectAsStateWithLifecycle()
                        val summary = when {
                            update.ready -> stringResource(R.string.settings_update_ready)
                            update.available != null -> stringResource(R.string.app_update_new)
                            else -> BuildConfig.VERSION_NAME
                        }
                        OverviewSection(ChatGlyph.Download, R.string.settings_updates, summary, "updates",
                            expanded == SettingsPage.Updates, { toggle(SettingsPage.Updates) }) {
                            AppUpdateShortcuts(update, model::setPreload, model::check)
                            SettingsLink(R.string.settings_all_updates, "settings-app-updates") {
                                openPage(SettingsPage.Updates)
                            }
                        }
                    }
                }
            }
            // Keep the installed version visible even when the saved PC list fills the screen.
            Text(stringResource(R.string.settings_app_version, BuildConfig.VERSION_NAME, BuildConfig.VERSION_CODE),
                modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 10.dp)
                    .testTag("settings-app-version"),
                style = MaterialTheme.typography.bodySmall, textAlign = TextAlign.Center, color = colors.muted)
        }
    }
}

@Composable private fun CurrentComputerCard(state: ScreenState, status: ComputerReachability?, open: () -> Unit) {
    val colors = overviewColors()
    val title = stringResource(R.string.settings_computers)
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(19.dp), color = colors.tint,
        border = BorderStroke(1.dp, lerp(colors.surface, colors.accent, .22f))
    ) {
        Row(Modifier.fillMaxWidth().testTag("settings-computers")
            .clickable(role = Role.Button, onClickLabel = title, onClick = open)
            .padding(horizontal = 14.dp, vertical = 13.dp),
            horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(44.dp).background(colors.symbol, CircleShape),
                contentAlignment = Alignment.Center) {
                ChatIcon(ChatGlyph.Monitor, modifier = Modifier.size(20.dp), tint = colors.accent)
            }
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(state.serverLabel(state.serverUrl), style = MaterialTheme.typography.titleSmall, color = colors.text,
                    maxLines = 2, overflow = TextOverflow.Ellipsis)
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                    val dot = when (status) {
                        ComputerReachability.Reachable -> colors.accent
                        ComputerReachability.Unreachable -> MaterialTheme.colorScheme.error
                        else -> colors.muted
                    }
                    Box(Modifier.size(7.dp).background(dot, CircleShape))
                    Text(stringResource(R.string.settings_connection_for_chats, connectionLabel(status)),
                        Modifier.testTag("settings-overview-connectivity"), color = colors.muted,
                        style = MaterialTheme.typography.bodySmall)
                }
            }
            val count = state.savedServers.size
            Text(pluralStringResource(R.plurals.settings_pc_count, count, count),
                color = colors.text, style = MaterialTheme.typography.bodyMedium)
            ChatIcon(ChatGlyph.ChevronRight, tint = colors.muted, modifier = Modifier.size(16.dp))
        }
    }
}

@Composable internal fun connectionLabel(status: ComputerReachability?) = stringResource(when (status) {
    ComputerReachability.Reachable -> R.string.settings_computer_reachable
    ComputerReachability.Unreachable -> R.string.settings_computer_unreachable
    ComputerReachability.Unverified -> R.string.settings_connection_unknown
    null -> R.string.settings_connection_checking
})

@Composable private fun OverviewSection(
    glyph: ChatGlyph,
    @StringRes label: Int,
    summary: String,
    id: String,
    expanded: Boolean,
    toggle: () -> Unit,
    content: @Composable ColumnScope.() -> Unit
) {
    val colors = overviewColors()
    val title = stringResource(label)
    val action = stringResource(if (expanded) R.string.ui_collapse_named else R.string.ui_expand_named, title)
    Surface(shape = RoundedCornerShape(19.dp), color = if (expanded) colors.tint else colors.surface,
        border = BorderStroke(1.dp, colors.border), contentColor = colors.text) {
        Column {
            SettingsValueRow(glyph, title, summary, "settings-section-$id", toggle,
                expanded = expanded, actionLabel = action)
            if (expanded) Column(Modifier.fillMaxWidth().padding(start = 14.dp, end = 14.dp, bottom = 8.dp),
                content = content)
        }
    }
}

@Composable internal fun SettingsValueRow(
    glyph: ChatGlyph,
    title: String,
    summary: String,
    tag: String,
    click: () -> Unit,
    expanded: Boolean? = null,
    actionLabel: String? = null,
    compact: Boolean = false
) {
    val colors = overviewColors()
    val tint = if (expanded == true) colors.accent else colors.text
    Row(Modifier.fillMaxWidth().testTag(tag).clickable(role = Role.Button, onClickLabel = actionLabel, onClick = click)
        .heightIn(min = if (compact) 48.dp else 56.dp)
        .padding(horizontal = if (compact) 0.dp else 14.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(9.dp), verticalAlignment = Alignment.CenterVertically) {
        ChatIcon(glyph, modifier = Modifier.size(19.dp), tint = tint)
        BoxWithConstraints(Modifier.weight(1f)) {
            val stacked = maxWidth < 200.dp * LocalDensity.current.fontScale
            val summaryWidth = maxWidth * .46f
            val titleStyle = MaterialTheme.typography.bodyMedium.copy(fontSize = if (compact) 14.sp else 15.sp,
                fontWeight = if (expanded == true) FontWeight.Medium else FontWeight.Normal)
            val summaryStyle = MaterialTheme.typography.bodySmall.copy(fontSize = 13.sp)
            if (stacked) Column {
                Text(title, color = tint, style = titleStyle)
                if (summary.isNotBlank()) Text(summary, color = colors.muted, style = summaryStyle,
                    maxLines = 2, overflow = TextOverflow.Ellipsis)
            } else Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(title, Modifier.weight(1f), color = tint, style = titleStyle)
                if (summary.isNotBlank()) Text(summary, Modifier.widthIn(max = summaryWidth),
                    color = colors.muted, style = summaryStyle, textAlign = TextAlign.End,
                    maxLines = 2, overflow = TextOverflow.Ellipsis)
            }
        }
        ChatIcon(if (expanded == null) ChatGlyph.ChevronRight else ChatGlyph.ChevronDown,
            modifier = Modifier.size(15.dp).rotate(if (expanded == true) 180f else 0f), tint = colors.muted)
    }
}

@Composable internal fun SettingsLink(
    @StringRes title: Int, tag: String, enabled: Boolean = true, glyph: ChatGlyph = ChatGlyph.Forward,
    click: () -> Unit
) {
    val colors = overviewColors()
    val tint = if (enabled) colors.accent else colors.muted
    Row(Modifier.fillMaxWidth().testTag(tag).clickable(enabled = enabled, role = Role.Button, onClick = click)
        .heightIn(min = 48.dp).padding(vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
        Text(stringResource(title), Modifier.weight(1f, fill = false), style = MaterialTheme.typography.labelLarge,
            color = tint)
        ChatIcon(glyph, modifier = Modifier.size(16.dp), tint = tint)
    }
}

@Composable internal fun SettingsToggle(
    title: String, tag: String, checked: Boolean, change: (Boolean) -> Unit,
    enabled: Boolean = true, subtitle: String? = null
) {
    val colors = overviewColors()
    Row(Modifier.fillMaxWidth().testTag(tag)
        .toggleable(checked, enabled = enabled, role = Role.Switch, onValueChange = change)
        .heightIn(min = 48.dp).padding(vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        Column(Modifier.weight(1f)) {
            Text(title, color = if (enabled) colors.text else colors.muted, style = MaterialTheme.typography.bodyMedium)
            if (subtitle != null) Text(subtitle, color = colors.muted, style = MaterialTheme.typography.bodySmall)
        }
        QuickSwitch(checked, enabled)
    }
}

@Composable private fun QuickSwitch(checked: Boolean, enabled: Boolean) {
    val colors = overviewColors()
    Switch(checked = checked, onCheckedChange = null, enabled = enabled, modifier = Modifier.scale(.8f),
        colors = SwitchDefaults.colors(checkedTrackColor = colors.accent, checkedThumbColor = colors.onAccent,
            uncheckedThumbColor = colors.surface, uncheckedTrackColor = colors.muted.copy(alpha = .55f),
            uncheckedBorderColor = Color.Transparent))
}

@Composable internal fun NotificationControls.summary(): String {
    val statuses = profiles.map { it.profile.status }
    return when {
        profiles.isEmpty() -> stringResource(R.string.settings_no_computers)
        PushDeliveryStatus.Loading in statuses -> stringResource(R.string.settings_loading)
        PushDeliveryStatus.ReadFailed in statuses -> stringResource(R.string.settings_unknown)
        statuses.all { it == PushDeliveryStatus.Unavailable } -> stringResource(R.string.settings_unavailable)
        !permitted -> stringResource(R.string.settings_notifications_blocked)
        profiles.size == 1 -> stringResource(if (profiles.single().delivery.enabled) R.string.settings_on else R.string.settings_off)
        else -> stringResource(R.string.settings_notifications_count, profiles.count { it.delivery.enabled }, profiles.size)
    }
}

@Composable private fun NotificationShortcuts(
    controls: NotificationControls,
    reachability: Map<String, ComputerReachability>,
    openProfile: (String) -> Unit
) {
    val colors = overviewColors()
    if (!controls.permitted && controls.profiles.any { it.delivery.available }) {
        SettingsLink(R.string.settings_allow_notifications, "settings-quick-permission",
            glyph = ChatGlyph.Shield, click = controls.openSystemSettings)
    } else if (controls.permitted) {
        for (channel in (controls.channels.blocked + controls.channels.quiet).distinct()) {
            val label = if (channel in controls.channels.blocked) R.string.push_android_category_blocked
                else R.string.push_android_vibration_restricted
            SettingsValueRow(ChatGlyph.BellOff, stringResource(channel.label), stringResource(label),
                "settings-quick-channel-${channel.id}", { controls.openChannelSettings(channel) }, compact = true)
        }
    }
    for (item in controls.profiles) key(item.profile.profileId) {
        val profile = item.profile
        val status = when (profile.status) {
            PushDeliveryStatus.Ready, PushDeliveryStatus.Disabled -> null
            else -> stringResource(profile.status.summaryLabel())
        }
        val offline = reachability[item.origin] == ComputerReachability.Unreachable
        val connection = if (offline) stringResource(R.string.settings_computer_unreachable) else null
        val caption = listOfNotNull(connection, status).joinToString(" · ")
        val name = stringResource(R.string.settings_delivery_from, profile.name)
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Row(Modifier.weight(1f).testTag("settings-quick-profile-${profile.profileId}")
                .clickable(role = Role.Button, onClickLabel = name) { openProfile(profile.profileId) }
                .heightIn(min = 48.dp).padding(end = 8.dp, top = 5.dp, bottom = 5.dp),
                horizontalArrangement = Arrangement.spacedBy(9.dp), verticalAlignment = Alignment.CenterVertically) {
                ChatIcon(ChatGlyph.Monitor, modifier = Modifier.size(19.dp), tint = colors.text)
                Column(Modifier.weight(1f)) {
                    Text(profile.name, color = colors.text, style = MaterialTheme.typography.bodyMedium)
                    if (caption.isNotEmpty()) Text(caption, color = colors.muted, style = MaterialTheme.typography.bodySmall)
                }
            }
            Box(Modifier.testTag("settings-quick-delivery-${profile.profileId}")
                .semantics { contentDescription = name }
                .toggleable(item.delivery.enabled, enabled = item.delivery.available, role = Role.Switch,
                    onValueChange = item.actions::setEnabled)
                .heightIn(min = 48.dp), contentAlignment = Alignment.Center) {
                QuickSwitch(item.delivery.enabled, item.delivery.available)
            }
        }
    }
    PushQuietHoursSetting(controls.quietHours, controls.setQuietHours) { title, value, open ->
        SettingsValueRow(ChatGlyph.BellOff, title, value, "settings-quick-quiet-hours", open, compact = true)
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable private fun QuickThemeSelector(selected: String, select: (String) -> Unit) {
    val colors = overviewColors()
    BoxWithConstraints(Modifier.fillMaxWidth().selectableGroup().background(colors.symbol,
        RoundedCornerShape(15.dp)).padding(4.dp)) {
        val columns = if (maxWidth < 238.dp * LocalDensity.current.fontScale) 1 else 3
        FlowRow(Modifier.fillMaxWidth(), maxItemsInEachRow = columns,
            horizontalArrangement = Arrangement.spacedBy(3.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
            listOf("system", "light", "dark").forEach { theme ->
                val active = theme == selected
                Box(Modifier.weight(1f).clip(RoundedCornerShape(11.dp))
                    .background(if (active) colors.surface else Color.Transparent)
                    .testTag("settings-quick-theme-$theme")
                    .selectable(active, role = Role.RadioButton) { select(theme) }
                    .heightIn(min = 48.dp).padding(horizontal = 2.dp, vertical = 6.dp), contentAlignment = Alignment.Center) {
                    Text(stringResource(themeTitle(theme)), color = if (active) colors.accent else colors.text,
                        style = MaterialTheme.typography.labelMedium.copy(fontSize = 13.sp),
                        textAlign = TextAlign.Center)
                }
            }
        }
    }
}
