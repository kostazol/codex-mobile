package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp

@Composable
internal fun ComposerPredictionPanel(
    text: String,
    sendBlock: ComposerPredictionSendBlock?,
    onUse: () -> Unit,
    onDismiss: () -> Unit,
    onSend: () -> Unit,
) {
    val color = MaterialTheme.colorScheme
    val editLabel = stringResource(R.string.ui_use_composer_prediction)
    Column(Modifier.fillMaxWidth().testTag("composer-prediction")) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(
                stringResource(R.string.ui_composer_prediction_title),
                modifier = Modifier.weight(1f),
                style = MaterialTheme.typography.labelMedium,
                color = color.onSurfaceVariant,
            )
            IconButton(onClick = onUse, modifier = Modifier.testTag("composer-prediction-edit")) {
                ChatIcon(ChatGlyph.Edit, editLabel, modifier = Modifier.size(18.dp))
            }
            IconButton(onClick = onDismiss, modifier = Modifier.testTag("composer-prediction-dismiss")) {
                ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_dismiss_composer_prediction), modifier = Modifier.size(18.dp))
            }
        }
        Text(
            text = text,
            style = MaterialTheme.typography.bodyLarge,
            color = color.onSurface,
            modifier = Modifier.fillMaxWidth().testTag("composer-prediction-text")
                .clickable(onClickLabel = editLabel, role = Role.Button, onClick = onUse),
        )
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End, verticalAlignment = Alignment.CenterVertically) {
            val reason = when (sendBlock) {
                ComposerPredictionSendBlock.PreviousSettingsUnavailable -> R.string.ui_composer_prediction_prior_settings_unavailable
                ComposerPredictionSendBlock.ModelUnavailable -> R.string.ui_composer_prediction_model_unavailable
                ComposerPredictionSendBlock.DesktopOwner -> R.string.ui_composer_prediction_desktop_owner
                ComposerPredictionSendBlock.ChatBusy -> R.string.ui_composer_prediction_chat_busy
                ComposerPredictionSendBlock.ConnectionUnavailable -> R.string.ui_composer_prediction_connection_unavailable
                ComposerPredictionSendBlock.Loading -> R.string.ui_composer_prediction_checking
                null -> null
            }
            if (reason != null) {
                Text(
                    stringResource(reason),
                    modifier = Modifier.weight(1f).padding(end = 8.dp).testTag("composer-prediction-send-reason"),
                    style = MaterialTheme.typography.labelMedium,
                    color = color.onSurfaceVariant,
                )
            }
            ComposerPrimaryAction(
                onClick = onSend,
                enabled = sendBlock == null,
                modifier = Modifier.testTag("composer-prediction-send"),
            ) {
                ComposerIcon(
                    ChatGlyph.Send,
                    stringResource(R.string.ui_send_composer_prediction),
                    tint = if (sendBlock == null) color.onPrimary else color.onSurfaceVariant,
                )
            }
        }
    }
}

@Composable
internal fun ComposerPredictionFeedback(busy: Boolean) {
    val text = stringResource(if (busy) R.string.ui_composer_prediction_generating else R.string.ui_composer_prediction_unavailable)
    Row(
        Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 6.dp)
            .testTag(if (busy) "composer-prediction-generating" else "composer-prediction-unavailable")
            .semantics { liveRegion = LiveRegionMode.Polite },
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        if (busy) CircularProgressIndicator(Modifier.size(14.dp), strokeWidth = 2.dp)
        Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}
