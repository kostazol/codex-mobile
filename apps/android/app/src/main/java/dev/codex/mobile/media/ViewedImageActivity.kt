package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp

/** Source imageView activity remains separate from user and assistant messages. */
@Composable internal fun ViewedImageActivity(turnId: String, item: ActivityItem, current: Boolean, state: MessageMediaUiState, controller: MessageMediaUiActions) {
    val image = item.image ?: return
    var expanded by rememberSaveable(state.selectedId, turnId, item.id) { mutableStateOf(false) }
    val disclosure = disclosureDescription(expanded)
    val title = stringResource(if (current && item.status == "running") R.string.history_viewing_image else R.string.history_viewed_image)
    Column(Modifier.fillMaxWidth()) {
        Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(role = Role.Button) { expanded = !expanded }
            .testTag("viewed-image-${item.id}").semantics { stateDescription = disclosure },
            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            ChatIcon(ChatGlyph.Image, modifier = Modifier.size(18.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
            Text(title, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
            ChatIcon(if (expanded) ChatGlyph.ChevronDown else ChatGlyph.ChevronRight, title, Modifier.size(14.dp), MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (expanded) HistoryAttachmentTile(item.id, image, turnId, state, controller, Modifier.padding(start = 24.dp, bottom = 8.dp).width(120.dp))
    }
}
