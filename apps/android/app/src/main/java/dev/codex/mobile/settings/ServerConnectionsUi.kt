package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties
import kotlinx.coroutines.launch

@Composable internal fun ServerConnections(
    state: ScreenState,
    select: (String) -> Unit
) {
    val enabled = state.canChangeSavedComputers
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.surfaceContainer) {
            Column {
                state.savedServers.forEachIndexed { index, origin ->
                    if (index > 0) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                    val active = state.session != null && state.serverUrl == origin
                    val name = state.serverNames[origin]
                    val address = state.serverAddress(origin)
                    val action = if (active) Modifier else Modifier.clickable(enabled = enabled, role = Role.Button) { select(origin) }
                    Row(Modifier.fillMaxWidth().testTag("saved-server-$origin").then(action).heightIn(min = 52.dp)
                        .padding(horizontal = 16.dp, vertical = 10.dp),
                        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Column(Modifier.weight(1f)) {
                            Text(name ?: address, style = MaterialTheme.typography.bodyMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                            if (name != null) {
                                Text(address, style = MaterialTheme.typography.labelMedium, maxLines = 1,
                                    overflow = TextOverflow.Ellipsis, color = MaterialTheme.colorScheme.onSurfaceVariant)
                            }
                            if (active) Text(stringResource(R.string.servers_active), style = MaterialTheme.typography.labelMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant)
                            ServerDictationStatus(state, origin)
                        }
                        if (active) ChatIcon(ChatGlyph.Check, modifier = Modifier.size(20.dp))
                    }
                }
            }
        }
        ServerSwitchStatus(state)
    }
}

internal val ScreenState.canChangeSavedComputers: Boolean
    get() = !serverSwitchBusy && !pairing && !privateClearPending && !privateClearBusy

@Composable internal fun ServerSwitchStatus(state: ScreenState) {
    if (state.serverSwitchBusy) LinearProgressIndicator(Modifier.fillMaxWidth())
    if (state.serverSwitchError != null) Text(stringResource(R.string.servers_switch_failed),
        style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.error,
        modifier = Modifier.testTag("server-switch-error"))
}

@Composable internal fun RenameServerDialog(
    origin: String,
    current: String?,
    enabled: Boolean,
    rename: suspend (String, String) -> Boolean,
    address: String = origin,
    dismiss: () -> Unit
) {
    var name by rememberSaveable(origin) { mutableStateOf(current.orEmpty()) }
    var saving by remember { mutableStateOf(false) }
    var failed by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val trimmed = name.trim()
    val valid = validServerName(trimmed)
    val canSave = enabled && !saving && valid && trimmed != current.orEmpty()
    val save: () -> Unit = {
        if (canSave) {
            saving = true
            failed = false
            scope.launch {
                try {
                    if (rename(origin, trimmed)) dismiss() else failed = true
                } finally {
                    saving = false
                }
            }
        }
    }
    AlertDialog(
        modifier = Modifier.testTag("server-rename-dialog"),
        onDismissRequest = dismiss,
        properties = DialogProperties(dismissOnBackPress = !saving, dismissOnClickOutside = !saving),
        title = { Text(stringResource(R.string.servers_rename_title)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(address, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                OutlinedTextField(name, { name = it; failed = false },
                    label = { Text(stringResource(R.string.servers_name)) },
                    supportingText = { Text(if (valid) stringResource(R.string.servers_name_hint)
                        else stringResource(R.string.servers_name_invalid, MAX_SERVER_NAME_LENGTH)) },
                    enabled = enabled && !saving, singleLine = true, isError = !valid,
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
                    keyboardActions = KeyboardActions(onDone = { save() }),
                    modifier = Modifier.fillMaxWidth().testTag("server-name-input"))
                if (failed) {
                    Text(stringResource(R.string.servers_rename_failed), color = MaterialTheme.colorScheme.error)
                }
            }
        },
        confirmButton = {
            TextButton(onClick = save, enabled = canSave, modifier = Modifier.testTag("server-name-save")) {
                Text(stringResource(if (saving) R.string.chat_rename_saving else R.string.chat_rename_save))
            }
        },
        dismissButton = {
            TextButton(onClick = dismiss, enabled = !saving) { Text(stringResource(R.string.ui_cancel)) }
        }
    )
}

@Composable internal fun ServerPicker(state: ScreenState, select: (String) -> Unit, onDismiss: () -> Unit) {
    val dismiss = { if (!state.serverSwitchBusy) onDismiss() }
    AlertDialog(onDismissRequest = dismiss,
        title = { Text(stringResource(R.string.servers_title)) },
        text = { Column(Modifier.verticalScroll(rememberScrollState())) { ServerConnections(state, select) } },
        confirmButton = { TextButton(onClick = dismiss, enabled = !state.serverSwitchBusy) { Text(stringResource(R.string.ui_close)) } })
}

@Composable internal fun AddServerDialog(state: ScreenState, pair: (String, String) -> Unit, onDismiss: () -> Unit) {
    val busy = state.pairing || state.serverSwitchBusy
    val dismiss = { if (!busy) onDismiss() }
    AlertDialog(onDismissRequest = dismiss,
        title = { Text(stringResource(R.string.servers_add)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                PairServerForm(state, initialOrigin = "", pair = pair)
            }
        },
        confirmButton = { TextButton(onClick = dismiss, enabled = !busy, modifier = Modifier.testTag("server-add-cancel")) {
            Text(stringResource(R.string.ui_cancel))
        } })
}

@Composable internal fun EditServerAddressDialog(state: ScreenState, origin: String, submit: (String) -> Unit,
    close: () -> Unit) {
    val original = rememberSaveable(origin) { state.serverAddress(origin) }
    var address by rememberSaveable(origin) { mutableStateOf(original) }
    val current = state.serverAddress(origin)
    LaunchedEffect(current, state.pairing) {
        if (!state.pairing && current != original) close()
    }
    val dismiss = { if (!state.pairing) close() }
    val keyboard = LocalSoftwareKeyboardController.current
    val canSave = state.canChangeSavedComputers && address.isNotBlank() && address.trim() != original
    val save: () -> Unit = {
        if (canSave) {
            keyboard?.hide()
            submit(address)
        }
    }
    AlertDialog(modifier = Modifier.testTag("server-address-dialog"), onDismissRequest = dismiss,
        properties = DialogProperties(dismissOnBackPress = !state.pairing, dismissOnClickOutside = !state.pairing),
        title = { Text(stringResource(R.string.servers_edit_address)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                OutlinedTextField(address, { address = it },
                    label = { Text(stringResource(R.string.ui_https_server)) },
                    enabled = state.canChangeSavedComputers, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Done),
                    keyboardActions = KeyboardActions(onDone = { save() }),
                    modifier = Modifier.fillMaxWidth().testTag("server-address-input"))
                state.pairError?.let {
                    Text(userErrorText(it), color = MaterialTheme.colorScheme.error,
                        modifier = Modifier.testTag("server-address-error"))
                }
            }
        },
        confirmButton = {
            TextButton(onClick = save, enabled = canSave, modifier = Modifier.testTag("server-address-save")) {
                if (state.pairing) CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
                else Text(stringResource(R.string.servers_save_address))
            }
        },
        dismissButton = {
            TextButton(onClick = dismiss, enabled = !state.pairing) { Text(stringResource(R.string.ui_cancel)) }
        })
}

@Composable internal fun PairServerForm(state: ScreenState, initialOrigin: String, pair: (String, String) -> Unit,
    cleanup: @Composable () -> Unit = {}) {
    var useLink by rememberSaveable { mutableStateOf(true) }
    var server by rememberSaveable { mutableStateOf(initialOrigin.ifEmpty { "https://" }) }
    var secret by remember { mutableStateOf("") }
    var invitation by remember { mutableStateOf<PhonePairingLink?>(null) }
    var invalidLink by remember { mutableStateOf(false) }
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()
    val keyboard = LocalSoftwareKeyboardController.current
    val focus = LocalFocusManager.current
    val enabled = !state.pairing && !state.serverSwitchBusy && !state.privateClearPending && !state.privateClearBusy
    val pasted = invitation
    val canSubmit = enabled && !invalidLink && (if (useLink) pasted != null else secret.isNotBlank())
    val submit: () -> Unit = {
        keyboard?.hide()
        if (useLink) pasted?.let { pair(it.origin, it.secret) } else pair(server, secret)
    }
    fun importLink(value: CharSequence?) {
        val link = parsePhonePairingLink(value)
        invalidLink = link == null
        invitation = link
        if (link != null) {
            useLink = true
            focus.clearFocus()
            keyboard?.hide()
        }
    }
    fun selectMode(linkMode: Boolean) {
        useLink = linkMode
        invalidLink = false
        focus.clearFocus()
        keyboard?.hide()
    }
    SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
        SegmentedButton(selected = useLink, onClick = { selectMode(true) }, enabled = enabled,
            shape = SegmentedButtonDefaults.itemShape(index = 0, count = 2), modifier = Modifier.testTag("pair-mode-link")) {
            Text(stringResource(R.string.servers_pair_by_link))
        }
        SegmentedButton(selected = !useLink, onClick = { selectMode(false) }, enabled = enabled,
            shape = SegmentedButtonDefaults.itemShape(index = 1, count = 2), modifier = Modifier.testTag("pair-mode-manual")) {
            Text(stringResource(R.string.servers_pair_manually))
        }
    }
    if (useLink) {
        val pasteLink: () -> Unit = {
            scope.launch {
                val clip = clipboard.getClipEntry()?.clipData
                if (useLink) importLink(clip?.takeIf { it.itemCount == 1 }?.getItemAt(0)?.text)
            }
        }
        val pasteModifier = Modifier.fillMaxWidth().heightIn(min = 52.dp).testTag("pair-link-paste")
        if (pasted == null) {
            if (!invalidLink) Text(stringResource(R.string.servers_pair_link_hint),
                style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            PairingScanner(enabled, ::importLink)
            OutlinedButton(onClick = pasteLink, enabled = enabled, modifier = pasteModifier) {
                Text(stringResource(R.string.servers_paste_pairing_link))
            }
        } else {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(stringResource(R.string.ui_https_server), style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                Text(pasted.origin, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.testTag("pair-link-origin"))
            }
            OutlinedButton(onClick = { invitation = null }, enabled = enabled, modifier = pasteModifier) {
                Text(stringResource(R.string.servers_replace_pairing_link))
            }
        }
    } else {
        OutlinedTextField(server, {
            if (isPhonePairingLink(it)) importLink(it)
            else { server = it; invalidLink = false }
        }, label = { Text(stringResource(R.string.ui_https_server)) },
            enabled = enabled, shape = RoundedCornerShape(16.dp), singleLine = true,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Next),
            modifier = Modifier.fillMaxWidth().testTag("server-input"))
        OutlinedTextField(secret, {
            if (isPhonePairingLink(it)) importLink(it)
            else { secret = it; invalidLink = false }
        }, label = { Text(stringResource(R.string.ui_pair_secret)) },
            enabled = enabled, shape = RoundedCornerShape(16.dp), singleLine = true, visualTransformation = PasswordVisualTransformation(),
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ImeAction.Done),
            keyboardActions = KeyboardActions(onDone = { if (canSubmit) submit() }), modifier = Modifier.fillMaxWidth().testTag("secret-input"))
    }
    val error = when {
        state.privateClearPending -> stringResource(R.string.private_clear_failed)
        invalidLink -> stringResource(R.string.servers_invalid_pairing_link)
        state.pairServerAlreadyActive -> stringResource(R.string.servers_already_active)
        state.serverSwitchError != null -> stringResource(R.string.servers_switch_failed)
        else -> state.pairError?.let { userErrorText(it) }
    }
    if (error != null) Text(error, color = MaterialTheme.colorScheme.error, modifier = Modifier.testTag("pair-error"))
    cleanup()
    if (!useLink || pasted != null) {
        Button(onClick = submit, enabled = canSubmit, shape = RoundedCornerShape(28.dp),
            modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp).testTag("pair-button")) {
            if (state.pairing || state.serverSwitchBusy) CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
            else Text(stringResource(R.string.ui_pair))
        }
    }
    if (!useLink) Text(stringResource(R.string.ui_pair_note),
        style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
}
