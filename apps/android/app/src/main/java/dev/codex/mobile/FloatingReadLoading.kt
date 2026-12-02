package dev.codex.mobile

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp

/** First read only. Overlays content without moving navigation or the reader. */
@Composable internal fun FloatingReadLoading(description: String, modifier: Modifier = Modifier) {
    Surface(modifier.size(48.dp).semantics { contentDescription = description }, shape = CircleShape,
        color = MaterialTheme.colorScheme.surfaceContainerHigh, shadowElevation = 4.dp) {
        Box(contentAlignment = Alignment.Center) {
            CircularProgressIndicator(Modifier.size(22.dp), strokeWidth = 2.dp, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}
