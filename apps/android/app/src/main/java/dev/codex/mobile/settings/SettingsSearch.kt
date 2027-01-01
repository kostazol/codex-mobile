package dev.codex.mobile

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp

private data class SettingResult(
    val id: String,
    val glyph: ChatGlyph,
    val title: String,
    val value: String = "",
    val aliases: String = "",
    val open: () -> Unit = {}
)

private fun String.searchableSetting() = lowercase().replace('ё', 'е')

@Composable internal fun SettingsSearch(
    state: ScreenState,
    notifications: NotificationControls,
    reachability: Map<String, ComputerReachability>,
    openPage: (SettingsPage) -> Unit,
    inspectComputer: (String) -> Unit
) {
    val colors = overviewColors()
    var query by rememberSaveable { mutableStateOf("") }
    val focus = remember { FocusRequester() }
    val focusManager = LocalFocusManager.current
    val scroll = rememberScrollState()
    LaunchedEffect(Unit) { focus.requestFocus() }
    LaunchedEffect(query) { scroll.scrollTo(0) }

    val pc = state.serverLabel(state.serverUrl)
    val dictation = preferredDictationServer(state.dictationServerStatuses)?.let(state::serverLabel).orEmpty()
    val theme = stringResource(themeTitle(state.theme))
    val results = mutableListOf(
        SettingResult("computers", ChatGlyph.Monitor, stringResource(R.string.settings_computers), pc,
            listOf(stringResource(R.string.settings_add_computer), stringResource(R.string.ui_connection),
                stringResource(R.string.settings_usage_limit_auto_title))
                .joinToString(" ")) { openPage(SettingsPage.Computers) },
        SettingResult("notifications", ChatGlyph.Bell, stringResource(R.string.push_settings_title),
            notifications.summary(), listOf(stringResource(R.string.push_system_settings),
                stringResource(R.string.settings_allow_notifications), stringResource(R.string.push_pc_delivery_title))
                .joinToString(" ")) { openPage(SettingsPage.Notifications) },
        SettingResult("dictation", ChatGlyph.Mic, stringResource(R.string.settings_dictation_tab), dictation,
            stringResource(R.string.settings_dictation_summary)) { openPage(SettingsPage.Dictation) },
        SettingResult("appearance", ChatGlyph.Palette, stringResource(R.string.ui_appearance), theme,
            listOf(stringResource(R.string.settings_theme), stringResource(R.string.ui_system),
                stringResource(R.string.ui_light), stringResource(R.string.ui_dark)).joinToString(" ")) {
            openPage(SettingsPage.Appearance)
        },
        SettingResult("quiet-hours", ChatGlyph.BellOff, stringResource(R.string.push_quiet_hours)),
        SettingResult("vibration", ChatGlyph.Bell, stringResource(R.string.push_vibration),
            stringResource(notifications.vibration.label)),
        SettingResult("screen", ChatGlyph.Monitor, stringResource(R.string.settings_keep_awake),
            stringResource(if (state.keepAwake) R.string.settings_on else R.string.settings_off),
            stringResource(R.string.ui_keep_screen_on)) { openPage(SettingsPage.Appearance) }
    )
    if (LocalAppUpdater.current != null) {
        results += SettingResult("updates", ChatGlyph.Download, stringResource(R.string.settings_updates),
            BuildConfig.VERSION_NAME, listOf(stringResource(R.string.app_update_check),
                stringResource(R.string.app_update_automatic), stringResource(R.string.app_update_channel),
                stringResource(R.string.settings_app_version, BuildConfig.VERSION_NAME, BuildConfig.VERSION_CODE))
                .joinToString(" ")) { openPage(SettingsPage.Updates) }
        results += SettingResult("preload", ChatGlyph.Download, stringResource(R.string.settings_preload),
            aliases = stringResource(R.string.app_update_preload)) { openPage(SettingsPage.Updates) }
    }
    state.savedServers.forEachIndexed { index, origin ->
        results += SettingResult("computer-$index", ChatGlyph.Monitor, state.serverLabel(origin),
            connectionLabel(reachability[origin]), listOf(state.serverAddress(origin), stringResource(R.string.servers_edit_address))
                .joinToString(" ")) { inspectComputer(origin) }
    }
    val terms = query.searchableSetting().split(' ').filter(String::isNotBlank)
    val matches = results.filter { item ->
        val text = "${item.title} ${item.value} ${item.aliases}".searchableSetting()
        terms.all { it in text }
    }

    Box(Modifier.fillMaxSize().background(colors.background), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = 560.dp).fillMaxSize().imePadding().padding(horizontal = 16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)) {
            OutlinedTextField(
                value = query, onValueChange = { query = it }, singleLine = true,
                modifier = Modifier.fillMaxWidth().focusRequester(focus).testTag("settings-search-input"),
                leadingIcon = { ChatIcon(ChatGlyph.Search, tint = colors.muted) },
                placeholder = { Text(stringResource(R.string.settings_search_hint), color = colors.muted) },
                trailingIcon = if (query.isBlank()) null else ({
                    IconButton(onClick = { query = ""; focus.requestFocus() },
                        modifier = Modifier.testTag("settings-search-clear")) {
                        ChatIcon(ChatGlyph.Close, stringResource(R.string.settings_search_clear), tint = colors.muted)
                    }
                }),
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                keyboardActions = KeyboardActions(onSearch = { focusManager.clearFocus() }),
                colors = OutlinedTextFieldDefaults.colors(
                    focusedContainerColor = colors.surface, unfocusedContainerColor = colors.surface,
                    focusedBorderColor = colors.accent, unfocusedBorderColor = colors.border,
                    cursorColor = colors.accent
                ), shape = RoundedCornerShape(20.dp)
            )
            Column(Modifier.weight(1f).fillMaxWidth().verticalScroll(scroll).padding(bottom = 14.dp)) {
                if (matches.isEmpty()) {
                    Text(stringResource(R.string.settings_search_empty),
                        Modifier.padding(12.dp).testTag("settings-search-empty"), color = colors.muted,
                        style = MaterialTheme.typography.bodyMedium)
                } else Surface(shape = RoundedCornerShape(19.dp), color = colors.surface,
                    border = BorderStroke(1.dp, colors.border)) {
                    Column {
                        matches.forEachIndexed { index, item ->
                            if (index > 0) HorizontalDivider(Modifier.padding(start = 42.dp), color = colors.border)
                            key(item.id) {
                                val tag = "settings-search-${item.id}"
                                when (item.id) {
                                    "quiet-hours" -> PushQuietHoursSetting(notifications.quietHours,
                                        notifications.setQuietHours) { title, value, open ->
                                        SettingsValueRow(item.glyph, title, value, tag, { focusManager.clearFocus(); open() })
                                    }
                                    "vibration" -> PushVibrationPicker(notifications.vibration,
                                        notifications.setVibration) { title, value, open ->
                                        SettingsValueRow(item.glyph, title, value, tag, { focusManager.clearFocus(); open() })
                                    }
                                    else -> SettingsValueRow(item.glyph, item.title, item.value, tag,
                                        { focusManager.clearFocus(); item.open() })
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
