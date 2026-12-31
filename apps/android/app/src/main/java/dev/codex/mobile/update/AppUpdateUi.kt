package dev.codex.mobile

import android.content.ActivityNotFoundException
import android.widget.Toast
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.IconButton
import androidx.compose.material3.Surface
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle

internal val LocalAppUpdater = staticCompositionLocalOf<AppUpdateViewModel?> { null }

@Composable internal fun AppUpdateSettingsRow(openUpdates: () -> Unit) {
    val model = LocalAppUpdater.current ?: return
    val state by model.state.collectAsStateWithLifecycle()
    val version = state.available?.version
    SettingsSectionRow(stringResource(R.string.app_updates_title), "settings-app-updates", openUpdates, ChatGlyph.Retry) {
        SettingsRowSubtitle(
            if (version != null) stringResource(R.string.app_update_available, version)
            else stringResource(R.string.app_update_summary)
        )
    }
}

@Composable internal fun AppUpdateSettingsRoute() {
    val model = LocalAppUpdater.current ?: return
    val state by model.state.collectAsStateWithLifecycle()
    val context = LocalContext.current
    AppUpdateSettings(state, model::setToken, model::setAutomatic, model::setPreload, model::check) {
        model.installFrom(context)
    }
}

@Composable internal fun AppUpdateShortcuts(
    state: AppUpdateUiState,
    model: AppUpdateViewModel
) {
    val context = LocalContext.current
    val repository = state.repository
    if (repository == null) {
        Text(stringResource(R.string.app_update_channel_unavailable), style = MaterialTheme.typography.bodyMedium)
        return
    }
    if (state.loaded) {
        SettingsToggle(stringResource(R.string.settings_preload), "settings-quick-preload",
            state.preload, model::setPreload, enabled = state.work == null && state.automatic,
            subtitle = stringResource(if (state.automatic) R.string.app_update_preload_hint else R.string.settings_enable_checks))
    }
    AppUpdateStatus(state)
    AppUpdateInstallButton(state, "settings-quick-install") { model.installFrom(context) }
    if (state.loaded || state.problem != null) {
        SettingsLink(R.string.app_update_check, "settings-quick-check", enabled = state.work == null,
            glyph = ChatGlyph.Retry, click = model::check)
    }
    AppUpdateReleasesLink(repository)
}

@Composable internal fun AppUpdateSettings(
    state: AppUpdateUiState,
    setToken: (String?) -> Unit,
    setAutomatic: (Boolean) -> Unit,
    setPreload: (Boolean) -> Unit,
    check: () -> Unit,
    install: () -> Unit,
) {
    var editingToken by remember { mutableStateOf(false) }
    val idle = state.loaded && state.work == null
    val repository = state.repository
    SettingsColumn {
        Text(stringResource(R.string.settings_app_version, BuildConfig.VERSION_NAME, BuildConfig.VERSION_CODE),
            style = MaterialTheme.typography.bodyMedium, modifier = Modifier.testTag("app-update-version"))
        if (repository == null) {
            Text(stringResource(R.string.app_update_channel_unavailable), style = MaterialTheme.typography.bodyMedium)
            return@SettingsColumn
        }
        if (state.loaded) {
            SettingsGroup(R.string.app_update_channel) {
                UpdateSwitch(R.string.app_update_automatic, state.automatic, idle, "app-update-automatic", setAutomatic)
                HorizontalDivider(Modifier.padding(horizontal = 16.dp), color = MaterialTheme.colorScheme.outlineVariant)
                UpdateSwitch(R.string.app_update_preload, state.preload, idle && state.automatic, "app-update-preload", setPreload)
            }
        }
        Text(stringResource(R.string.app_update_preload_hint), style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        AppUpdateStatus(state)
        AppUpdateInstallButton(state, "app-update-install", install)
        if (state.loaded || state.problem != null) {
            OutlinedButton(onClick = check, enabled = state.work == null, modifier = Modifier.fillMaxWidth().testTag("app-update-check")) {
                Text(stringResource(R.string.app_update_check))
            }
            if (state.loaded && state.privateChannel) {
                OutlinedButton(onClick = { editingToken = true }, enabled = idle,
                    modifier = Modifier.fillMaxWidth().testTag("app-update-edit-token")) {
                    Text(stringResource(if (state.configured) R.string.app_update_change_token else R.string.app_update_add_token))
                }
            }
        }
        AppUpdateReleasesLink(repository)
    }
    if (editingToken && repository != null && state.privateChannel) {
        AppUpdateTokenDialog(repository, state.configured, setToken) { editingToken = false }
    }
}

@Composable private fun AppUpdateReleasesLink(repository: String) {
    val context = LocalContext.current
    val uriHandler = LocalUriHandler.current
    SettingsLink(R.string.app_update_open_releases, "app-update-github-releases") {
        runCatching { uriHandler.openUri("https://github.com/$repository/releases") }
            .onFailure { Toast.makeText(context, R.string.app_update_open_releases_failed, Toast.LENGTH_SHORT).show() }
    }
}

@Composable private fun AppUpdateInstallButton(state: AppUpdateUiState, tag: String, install: () -> Unit) {
    if (state.available == null) return
    Button(onClick = install, enabled = state.loaded && state.work == null, modifier = Modifier.fillMaxWidth().testTag(tag)) {
        Text(stringResource(when {
            state.installPermissionNeeded -> R.string.app_update_install_again
            state.ready -> R.string.app_update_install_ready
            else -> R.string.app_update_install
        }))
    }
}

@Composable private fun AppUpdateStatus(state: AppUpdateUiState) {
    val release = state.available
    val error = state.problem?.let {
        when (it) {
            AppUpdateProblem.ChannelUnavailable -> R.string.app_update_channel_unavailable
            AppUpdateProblem.Credentials -> if (state.configured) R.string.app_update_credentials_error else R.string.app_update_setup_note
            AppUpdateProblem.Network -> R.string.app_update_network_error
            AppUpdateProblem.InvalidRelease -> R.string.app_update_invalid_release
            AppUpdateProblem.Install -> R.string.app_update_install_error
            AppUpdateProblem.Storage -> R.string.app_update_storage_error
        }
    }
    val status = when {
        state.work == AppUpdateWork.Check -> stringResource(R.string.app_update_checking)
        state.work == AppUpdateWork.Download -> stringResource(R.string.app_update_downloading)
        state.work == AppUpdateWork.Confirmation -> stringResource(R.string.app_update_confirm)
        state.installCancelled -> stringResource(R.string.app_update_cancelled)
        state.installPermissionNeeded -> stringResource(R.string.app_update_install_permission)
        release != null && state.ready -> stringResource(R.string.app_update_verified, release.version)
        release != null -> stringResource(R.string.app_update_available, release.version)
        state.checked && error == null -> stringResource(R.string.app_update_current)
        else -> null
    }
    if (state.work != null && state.work != AppUpdateWork.Confirmation) LinearProgressIndicator(Modifier.fillMaxWidth())
    if (status != null) Text(status, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.testTag("app-update-status"))
    if (error != null) Text(stringResource(error), color = MaterialTheme.colorScheme.error,
        style = MaterialTheme.typography.bodyMedium, modifier = Modifier.testTag("app-update-error"))
}

@Composable private fun AppUpdateTokenDialog(repository: String, configured: Boolean, setToken: (String?) -> Unit, close: () -> Unit) {
    var token by remember { mutableStateOf("") }
    val uriHandler = LocalUriHandler.current
    val normalized = token.trim()
    AlertDialog(
        onDismissRequest = close,
        title = { Text(stringResource(R.string.app_update_channel)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.app_update_token_note, repository))
                TextButton(onClick = {
                    runCatching { uriHandler.openUri("https://github.com/settings/personal-access-tokens/new") }
                }) { Text(stringResource(R.string.app_update_create_token)) }
                OutlinedTextField(token, { if (it.length <= 512) token = it },
                    label = { Text(stringResource(R.string.app_update_token)) },
                    singleLine = true,
                    visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                    modifier = Modifier.fillMaxWidth().testTag("app-update-token"))
                if (configured) TextButton(onClick = { setToken(null); close() },
                    modifier = Modifier.testTag("app-update-remove-token")) {
                    Text(stringResource(R.string.app_update_remove_token))
                }
            }
        },
        confirmButton = {
            TextButton(onClick = { setToken(normalized); close() }, enabled = validUpdateToken(normalized),
                modifier = Modifier.testTag("app-update-save-token")) { Text(stringResource(R.string.app_update_save)) }
        },
        dismissButton = { TextButton(onClick = close) { Text(stringResource(R.string.app_update_cancel)) } },
    )
}

private fun AppUpdateViewModel.installFrom(context: android.content.Context) {
    startInstall()?.let { intent ->
        try {
            context.startActivity(intent)
        } catch (_: ActivityNotFoundException) {
            systemIntentFailed()
        } catch (_: SecurityException) {
            systemIntentFailed()
        }
    }
}

@Composable private fun UpdateSwitch(title: Int, checked: Boolean, enabled: Boolean, tag: String, onChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().toggleable(checked, enabled = enabled, role = Role.Switch, onValueChange = onChange)
        .testTag(tag).heightIn(min = 60.dp).padding(horizontal = 16.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(14.dp)) {
        Text(stringResource(title), Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge,
            color = if (enabled) MaterialTheme.colorScheme.onSurface else MaterialTheme.colorScheme.onSurfaceVariant)
        Switch(checked = checked, onCheckedChange = null, enabled = enabled)
    }
}

@Composable private fun DownloadIcon() {
    val tint = MaterialTheme.colorScheme.onSurface
    Canvas(Modifier.size(21.dp)) {
        val scale = size.width / 24f
        fun line(x: Int, y: Int, toX: Int, toY: Int) = drawLine(tint,
            Offset(x * scale, y * scale), Offset(toX * scale, toY * scale), scale * 1.9f, StrokeCap.Round)
        line(12, 3, 12, 15)
        line(7, 10, 12, 15)
        line(17, 10, 12, 15)
        line(4, 17, 4, 20)
        line(4, 20, 20, 20)
        line(20, 20, 20, 17)
    }
}

/** Non-modal, below the chat switcher. Only explicit taps can request Android installation. */
@Composable internal fun AppUpdateNotice() {
    val model = LocalAppUpdater.current ?: return
    val state by model.state.collectAsStateWithLifecycle()
    val release = state.available ?: return
    if (!state.automatic || state.deferred || state.work != null) return
    val context = LocalContext.current
    val colors = MaterialTheme.colorScheme
    val title = when {
        state.problem == AppUpdateProblem.Install -> R.string.app_update_install_error
        state.ready -> R.string.app_update_ready
        state.problem != null -> R.string.app_update_download_failed
        else -> R.string.app_update_new
    }
    val version = stringResource(R.string.app_update_notice_version, release.version)
    Box(Modifier.fillMaxWidth().windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal))
        .padding(start = 12.dp, end = 12.dp, top = 76.dp), contentAlignment = Alignment.TopCenter) {
        Surface(modifier = Modifier.widthIn(max = 440.dp).fillMaxWidth().testTag("app-update-notice")
            .semantics { liveRegion = LiveRegionMode.Polite }, shape = RoundedCornerShape(22.dp),
            color = colors.surfaceContainerHigh, border = BorderStroke(1.dp, colors.outlineVariant), shadowElevation = 6.dp) {
            Row(Modifier.padding(start = 14.dp, end = 4.dp, top = 8.dp, bottom = 8.dp),
                verticalAlignment = Alignment.CenterVertically) {
                DownloadIcon()
                Column(Modifier.weight(1f).padding(horizontal = 10.dp)) {
                    Text(stringResource(title), style = MaterialTheme.typography.titleSmall)
                    Text(version, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                }
                Button(onClick = { if (state.ready) model.installFrom(context) else model.download() },
                    colors = ButtonDefaults.buttonColors(containerColor = colors.onSurface, contentColor = colors.surface),
                    contentPadding = PaddingValues(horizontal = 14.dp, vertical = 8.dp),
                    modifier = Modifier.testTag(if (state.ready) "app-update-notice-install" else "app-update-notice-download")) {
                    Text(stringResource(if (state.ready) R.string.app_update_install_ready else R.string.app_update_download),
                        style = MaterialTheme.typography.labelLarge)
                }
                IconButton(onClick = model::deferNotice, modifier = Modifier.testTag("app-update-notice-later")) {
                    ChatIcon(ChatGlyph.Close, stringResource(R.string.app_update_later), modifier = Modifier.size(18.dp),
                        tint = colors.onSurfaceVariant)
                }
            }
        }
    }
}
