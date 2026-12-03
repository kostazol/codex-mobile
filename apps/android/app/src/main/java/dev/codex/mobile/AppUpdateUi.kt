package dev.codex.mobile

import android.content.ActivityNotFoundException
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.SnackbarDuration
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.SnackbarResult
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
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
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle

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
    AppUpdateSettings(state, model::setToken, model::setAutomatic, { model.check() }) {
        model.startInstall()?.let { intent ->
            try {
                context.startActivity(intent)
            } catch (_: ActivityNotFoundException) {
                model.systemIntentFailed()
            } catch (_: SecurityException) {
                model.systemIntentFailed()
            }
        }
    }
}

@Composable internal fun AppUpdateSettings(
    state: AppUpdateUiState,
    setToken: (String?) -> Unit,
    setAutomatic: (Boolean) -> Unit,
    check: () -> Unit,
    install: () -> Unit,
) {
    var editingToken by remember { mutableStateOf(false) }
    val idle = state.loaded && state.work == null
    val release = state.available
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
                Row(Modifier.fillMaxWidth().padding(12.dp), verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text(stringResource(R.string.app_update_automatic), Modifier.weight(1f))
                    Switch(state.automatic, setAutomatic, enabled = idle, modifier = Modifier.testTag("app-update-automatic"))
                }
            }
        }
        AppUpdateStatus(state)
        if (release != null) {
            Button(onClick = install, enabled = idle, modifier = Modifier.fillMaxWidth().testTag("app-update-install")) {
                Text(stringResource(if (state.installPermissionNeeded) R.string.app_update_install_again else R.string.app_update_install))
            }
        }
        if (state.loaded) {
            OutlinedButton(onClick = check, enabled = idle, modifier = Modifier.fillMaxWidth().testTag("app-update-check")) {
                Text(stringResource(R.string.app_update_check))
            }
            if (state.privateChannel) {
                OutlinedButton(onClick = { editingToken = true }, enabled = idle,
                    modifier = Modifier.fillMaxWidth().testTag("app-update-edit-token")) {
                    Text(stringResource(if (state.configured) R.string.app_update_change_token else R.string.app_update_add_token))
                }
            }
        }
    }
    if (editingToken && repository != null && state.privateChannel) {
        AppUpdateTokenDialog(repository, state.configured, setToken) { editingToken = false }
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

@Composable internal fun AppUpdateNotice(host: SnackbarHostState, openUpdates: () -> Unit) {
    val model = LocalAppUpdater.current ?: return
    val state by model.state.collectAsStateWithLifecycle()
    val release = state.available ?: return
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val message = stringResource(R.string.app_update_available, release.version)
    val action = stringResource(R.string.app_updates_title)
    LaunchedEffect(model, lifecycle, release.tag) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            if (model.claimNotice(release.tag) &&
                host.showSnackbar(message, actionLabel = action, duration = SnackbarDuration.Long) == SnackbarResult.ActionPerformed) {
                openUpdates()
            }
        }
    }
}
