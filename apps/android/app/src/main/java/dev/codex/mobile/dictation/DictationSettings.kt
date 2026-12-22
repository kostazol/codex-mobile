package dev.codex.mobile

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties
import kotlinx.coroutines.launch

private val DictationProviderUiState.displayAddress: String
    get() = if (endpoint.endsWith("/v1/audio/transcriptions")) endpoint.removeSuffix("/audio/transcriptions") else endpoint

@Composable internal fun ServerDictationStatus(state: ScreenState, origin: String) {
    val message = when (state.dictationServerStatuses[origin]) {
        DictationServerStatus.Available -> R.string.dictation_server_available
        DictationServerStatus.Legacy -> R.string.dictation_server_legacy
        DictationServerStatus.Unavailable -> R.string.dictation_server_unavailable
        DictationServerStatus.Unknown -> R.string.dictation_server_unknown
        null -> if (state.dictationCapabilitiesBusy) R.string.dictation_server_checking else R.string.dictation_server_unknown
    }
    Text(stringResource(message), style = MaterialTheme.typography.labelMedium,
        color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.testTag("dictation-server-$origin"))
}

@Composable internal fun DictationSettings(
    state: ScreenState,
    refresh: () -> Unit,
    save: suspend (String, String, String?) -> Boolean,
    clear: suspend () -> Boolean
) {
    val saved = state.dictationProvider
    val serverProviders = state.savedServers.filter { origin ->
        val status = state.dictationServerStatuses[origin]
        status == DictationServerStatus.Available || status == DictationServerStatus.Legacy
    }
    val configured = saved.endpoint.isNotBlank()
    var editingProvider by remember { mutableStateOf(false) }

    Column(Modifier.fillMaxSize().imePadding().verticalScroll(rememberScrollState())
        .padding(horizontal = 24.dp, vertical = 16.dp).testTag("dictation-settings"),
        verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.dictation_providers_title), style = MaterialTheme.typography.titleMedium,
                modifier = Modifier.weight(1f).testTag("dictation-providers-title"))
            if (state.savedServers.isNotEmpty()) {
                IconButton(onClick = refresh, enabled = !state.dictationCapabilitiesBusy,
                    modifier = Modifier.size(48.dp).testTag("dictation-servers-refresh")) {
                    ChatIcon(ChatGlyph.Retry, stringResource(R.string.dictation_servers_refresh))
                }
            }
        }
        if (serverProviders.isNotEmpty() || configured) {
            Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.surfaceContainer,
                modifier = Modifier.fillMaxWidth()) {
                Column {
                    serverProviders.forEachIndexed { index, origin ->
                        if (index > 0) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                        Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 10.dp),
                            verticalArrangement = Arrangement.spacedBy(2.dp)) {
                            val name = state.serverNames[origin]
                            Text(name ?: origin, style = MaterialTheme.typography.bodyMedium)
                            if (name != null) Text(origin, style = MaterialTheme.typography.labelMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant)
                            ServerDictationStatus(state, origin)
                        }
                    }
                    if (configured) {
                        if (serverProviders.isNotEmpty()) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                        Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 4.dp, top = 10.dp, bottom = 10.dp),
                            verticalAlignment = Alignment.CenterVertically) {
                            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                Text(stringResource(R.string.dictation_provider_custom), style = MaterialTheme.typography.bodyMedium)
                                Text(saved.displayAddress, style = MaterialTheme.typography.labelMedium,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                            }
                            TextButton(onClick = { editingProvider = true }, modifier = Modifier.testTag("dictation-provider-edit")) {
                                Text(stringResource(R.string.dictation_provider_edit))
                            }
                        }
                    }
                }
            }
        }
        if (state.dictationCapabilitiesBusy) LinearProgressIndicator(Modifier.fillMaxWidth())
        if (!configured) {
            OutlinedButton(onClick = { editingProvider = true }, modifier = Modifier.testTag("dictation-provider-add")) {
                Text(stringResource(R.string.dictation_provider_add))
            }
        }
    }
    if (editingProvider) {
        DictationProviderDialog(saved, save, clear) { editingProvider = false }
    }
}

@Composable private fun DictationProviderDialog(
    saved: DictationProviderUiState,
    save: suspend (String, String, String?) -> Boolean,
    clear: suspend () -> Boolean,
    dismiss: () -> Unit
) {
    val configured = saved.endpoint.isNotBlank()
    val savedAddress = saved.displayAddress
    var endpoint by remember { mutableStateOf(savedAddress) }
    var model by remember { mutableStateOf(saved.model) }
    var apiKey by remember { mutableStateOf("") }
    var saving by remember { mutableStateOf(false) }
    var failure by remember { mutableStateOf<Int?>(null) }
    val scope = rememberCoroutineScope()
    val keyboard = LocalSoftwareKeyboardController.current
    val changed = endpoint.trim() != savedAddress || model.trim() != saved.model || apiKey.isNotBlank()

    fun submit(onFailure: Int, operation: suspend () -> Boolean) {
        keyboard?.hide()
        saving = true
        failure = null
        scope.launch {
            try {
                if (operation()) dismiss() else failure = onFailure
            } finally {
                saving = false
            }
        }
    }

    AlertDialog(
        onDismissRequest = dismiss,
        properties = DialogProperties(dismissOnBackPress = !saving, dismissOnClickOutside = !saving),
        title = { Text(stringResource(R.string.dictation_provider_title)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.dictation_provider_hint))
                OutlinedTextField(endpoint, { endpoint = it; failure = null },
                    modifier = Modifier.fillMaxWidth().testTag("dictation-provider-endpoint"),
                    enabled = !saving, singleLine = true,
                    label = { Text(stringResource(R.string.dictation_provider_endpoint)) },
                    placeholder = { Text(stringResource(R.string.dictation_provider_address_example)) },
                    supportingText = { Text(stringResource(R.string.dictation_provider_address_help)) },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri))
                OutlinedTextField(model, { model = it; failure = null },
                    modifier = Modifier.fillMaxWidth().testTag("dictation-provider-model"),
                    enabled = !saving, singleLine = true,
                    label = { Text(stringResource(R.string.dictation_provider_model)) })
                OutlinedTextField(apiKey, { apiKey = it; failure = null },
                    modifier = Modifier.fillMaxWidth().testTag("dictation-provider-key"),
                    enabled = !saving, singleLine = true,
                    label = { Text(stringResource(R.string.dictation_provider_key)) },
                    supportingText = if (saved.hasApiKey) {
                        { Text(stringResource(R.string.dictation_provider_key_saved)) }
                    } else null,
                    visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password))
                failure?.let {
                    Text(stringResource(it), color = MaterialTheme.colorScheme.error, modifier = Modifier.testTag("dictation-provider-error"))
                }
                if (configured) {
                    TextButton(onClick = { submit(R.string.dictation_provider_remove_failed, clear) },
                        enabled = !saving, modifier = Modifier.testTag("dictation-provider-remove")) {
                        Text(stringResource(R.string.dictation_provider_remove))
                    }
                }
            }
        },
        confirmButton = {
            TextButton(
                onClick = {
                    submit(R.string.dictation_provider_save_failed) {
                        save(endpoint.trim(), model.trim(), apiKey.trim().ifEmpty { null })
                    }
                },
                enabled = !saving && changed && endpoint.isNotBlank() && model.isNotBlank(),
                modifier = Modifier.testTag("dictation-provider-save")
            ) {
                Text(stringResource(R.string.dictation_provider_save))
            }
        },
        dismissButton = {
            TextButton(onClick = dismiss, enabled = !saving, modifier = Modifier.testTag("dictation-provider-cancel")) {
                Text(stringResource(R.string.ui_cancel))
            }
        }
    )
}
