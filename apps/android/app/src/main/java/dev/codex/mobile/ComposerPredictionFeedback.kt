package dev.codex.mobile

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp

@Composable
internal fun ComposerPredictionSendReason(block: ComposerPredictionSendBlock) {
    val reason = when (block) {
        ComposerPredictionSendBlock.PreviousSettingsUnavailable -> R.string.ui_composer_prediction_prior_settings_unavailable
        ComposerPredictionSendBlock.ModelUnavailable -> R.string.ui_composer_prediction_model_unavailable
        ComposerPredictionSendBlock.DesktopOwner -> R.string.ui_composer_prediction_desktop_owner
        ComposerPredictionSendBlock.ChatBusy -> R.string.ui_composer_prediction_chat_busy
        ComposerPredictionSendBlock.ConnectionUnavailable -> R.string.ui_composer_prediction_connection_unavailable
        ComposerPredictionSendBlock.Loading -> R.string.ui_composer_prediction_checking
    }
    Text(
        stringResource(reason), Modifier.padding(horizontal = 16.dp, vertical = 6.dp)
            .testTag("composer-prediction-send-reason"),
        style = MaterialTheme.typography.labelMedium,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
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
