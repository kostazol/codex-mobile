package dev.codex.mobile

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp

@Composable
internal fun OutgoingMessageCard(message: OutgoingMessage) {
    Column(Modifier.fillMaxWidth().testTag("outgoing-message"), horizontalAlignment = Alignment.End,
        verticalArrangement = Arrangement.spacedBy(4.dp)) {
        BoxWithConstraints(Modifier.fillMaxWidth()) {
            Surface(Modifier.align(Alignment.CenterEnd).widthIn(max = maxWidth * .78f),
                shape = RoundedCornerShape(24.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh,
                contentColor = MaterialTheme.colorScheme.onSurface) {
                Column(Modifier.padding(horizontal = 16.dp, vertical = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    SelectionContainer {
                        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            if (message.text.isNotEmpty()) Text(message.text, style = MaterialTheme.typography.bodyLarge)
                            message.files.forEach { name ->
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                                    ChatIcon(ChatGlyph.Attachment, modifier = Modifier.size(18.dp))
                                    Text(name.ifBlank { stringResource(R.string.ui_file) }, style = MaterialTheme.typography.bodyMedium)
                                }
                            }
                        }
                    }
                }
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            if (message.status == OutgoingStatus.Sending) CircularProgressIndicator(Modifier.size(12.dp), strokeWidth = 2.dp)
            Text(stringResource(when (message.status) {
                OutgoingStatus.Sending -> R.string.message_sending
                OutgoingStatus.Unconfirmed -> R.string.message_delivery_unconfirmed
                OutgoingStatus.Accepted -> R.string.message_sent_syncing
                OutgoingStatus.Queued -> R.string.message_queued_syncing
            }), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.testTag(if (message.status == OutgoingStatus.Sending) "message-sending" else "outgoing-message-status"))
        }
    }
}
