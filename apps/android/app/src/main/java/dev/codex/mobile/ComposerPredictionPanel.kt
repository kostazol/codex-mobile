package dev.codex.mobile

import androidx.compose.foundation.BorderStroke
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
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp

@Composable
internal fun ComposerPredictionPanel(text: String, onUse: () -> Unit, onDismiss: () -> Unit) {
    val shape = RoundedCornerShape(18.dp)
    val color = MaterialTheme.colorScheme
    Surface(
        modifier = Modifier.fillMaxWidth().testTag("composer-prediction").clip(shape)
            .clickable(onClickLabel = stringResource(R.string.ui_use_composer_prediction), role = Role.Button, onClick = onUse),
        shape = shape,
        color = color.surfaceContainerHigh,
        border = BorderStroke(1.dp, color.outlineVariant),
    ) {
        Row {
            Column(
                Modifier.weight(1f).padding(start = 14.dp, top = 11.dp, bottom = 12.dp),
                verticalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                Text(stringResource(R.string.ui_composer_prediction_title), style = MaterialTheme.typography.labelMedium,
                    color = color.onSurfaceVariant)
                Text(
                    text = text,
                    style = MaterialTheme.typography.bodyMedium,
                    color = color.onSurface,
                    modifier = Modifier.fillMaxWidth().heightIn(max = 144.dp).verticalScroll(rememberScrollState())
                        .testTag("composer-prediction-text"),
                )
            }
            IconButton(onClick = onDismiss, modifier = Modifier.testTag("composer-prediction-dismiss")) {
                ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_dismiss_composer_prediction), modifier = Modifier.size(16.dp))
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
