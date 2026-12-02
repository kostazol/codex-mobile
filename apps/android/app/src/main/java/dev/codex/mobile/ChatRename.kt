package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties

internal interface ChatRenameUiActions {
    fun editChatName(name: String)
    fun saveChatName()
    fun dismissChatRename()
    fun editUnconfirmedChatName()
}
internal class ControllerChatRenameUiActions(private val controller: MobileController) : ChatRenameUiActions {
    override fun editChatName(name: String) = controller.editChatName(name)
    override fun saveChatName() = controller.saveChatName()
    override fun dismissChatRename() = controller.dismissChatRename()
    override fun editUnconfirmedChatName() = controller.editUnconfirmedChatName()
}

@Composable internal fun ChatRenameDialog(state: ChatRenameState, actions: ChatRenameUiActions) {
    val valid = validChatName(state.name.trim())
    AlertDialog(onDismissRequest = actions::dismissChatRename,
        properties = DialogProperties(dismissOnBackPress = !state.busy, dismissOnClickOutside = !state.busy),
        modifier = Modifier.testTag("chat-rename-dialog"),
        title = { Text(stringResource(R.string.chat_rename)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                OutlinedTextField(value = state.name, onValueChange = actions::editChatName,
                    enabled = !state.busy && !state.uncertain, singleLine = true,
                    label = { Text(stringResource(R.string.chat_name)) },
                    isError = !valid, modifier = Modifier.fillMaxWidth().testTag("chat-rename-input"))
                if (!valid) Text(stringResource(R.string.chat_name_invalid), color = MaterialTheme.colorScheme.error)
                if (state.error != null) Text(stringResource(R.string.chat_rename_failed), color = MaterialTheme.colorScheme.error)
                if (state.uncertain) {
                    Text(stringResource(R.string.chat_rename_uncertain))
                    TextButton(onClick = actions::editUnconfirmedChatName, enabled = !state.busy) { Text(stringResource(R.string.chat_rename_edit)) }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = actions::saveChatName, enabled = !state.busy && valid, modifier = Modifier.testTag("chat-rename-save")) {
                Text(stringResource(when { state.busy -> R.string.chat_rename_saving; state.uncertain -> R.string.new_chat_retry; else -> R.string.chat_rename_save }))
            }
        },
        dismissButton = { TextButton(onClick = actions::dismissChatRename, enabled = !state.busy,
            modifier = Modifier.testTag("chat-rename-cancel")) { Text(stringResource(R.string.chat_rename_cancel)) } })
}
