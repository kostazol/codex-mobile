package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties

@Composable internal fun ChatCreationDialog(creation: ChatCreationState, controller: ChatCreationUiActions) {
    AlertDialog(onDismissRequest = { controller.dismissChatCreation() },
        properties = DialogProperties(dismissOnBackPress = !creation.busy, dismissOnClickOutside = !creation.busy),
        modifier = Modifier.testTag("new-chat-dialog"),
        title = { Text(stringResource(if (creation.created != null) R.string.new_chat_created else R.string.new_chat)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                when {
                    creation.busy -> { Text(stringResource(R.string.new_chat_creating)); LinearProgressIndicator(Modifier.fillMaxWidth()) }
                    creation.created != null -> Text(creation.created.project.orEmpty())
                    else -> {
                        creation.error?.let { Text(userErrorText(it), color = MaterialTheme.colorScheme.error) }
                        if (creation.uncertain) Text(stringResource(R.string.new_chat_uncertain))
                    }
                }
            }
        },
        confirmButton = { TextButton(enabled = !creation.busy, onClick = {
            when { creation.created != null -> controller.openCreatedChat(); creation.uncertain -> controller.retryChatCreation(); else -> controller.dismissChatCreation(forget = true) }
        }, modifier = Modifier.testTag("new-chat-retry")) {
            Text(stringResource(when { creation.busy -> R.string.new_chat_creating; creation.created != null -> R.string.new_chat_open; creation.uncertain -> R.string.new_chat_retry; else -> R.string.new_chat_close }))
        } },
        dismissButton = { if (!creation.busy && creation.uncertain) TextButton(onClick = { controller.dismissChatCreation(forget = true) }, modifier = Modifier.testTag("new-chat-forget")) { Text(stringResource(R.string.new_chat_finish_check)) } })
}
