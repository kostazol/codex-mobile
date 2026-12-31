package dev.codex.mobile

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.Constraints
import androidx.compose.ui.unit.dp

/** Moves the same editor between compact and expanded geometry without recreating it. */
@Composable internal fun ComposerControlLayout(expanded: Boolean, leading: @Composable () -> Unit, editor: @Composable () -> Unit, trailing: @Composable () -> Unit, settings: @Composable () -> Unit = {}, replacement: (@Composable () -> Unit)? = null) {
    val description = editorLayoutDescription(expanded)
    Layout(modifier = Modifier.fillMaxWidth().padding(vertical = 2.dp).testTag("composer-controls").semantics { stateDescription = description }, content = {
        Box { if (replacement == null) leading() }; Box { editor() }; Box { if (replacement == null) trailing() }; Box { if (expanded && replacement == null) settings() }
        Box { replacement?.invoke() }
    }) { children, constraints ->
        val width = constraints.maxWidth
        // Round each touch target independently so the two expanded side groups
        // reserve exactly the same number of pixels at every display density.
        val actionWidth = 48.dp.roundToPx()
        val actions = 2 * actionWidth
        val side = if (expanded) actions else actionWidth
        val left = children[0].measure(Constraints.fixedWidth(side))
        val right = children[2].measure(Constraints.fixedWidth(actions))
        val input = children[1].measure(Constraints.fixedWidth(if (expanded) width else (width - side - actions).coerceAtLeast(1)))
        val middle = children[3].measure(Constraints.fixedWidth((width - side - actions).coerceAtLeast(1)))
        val overlay = children[4].measure(Constraints.fixedWidth(width))
        val controlsHeight = maxOf(left.height, right.height, middle.height, if (expanded) 0 else input.height)
        val inputHeight = if (expanded) input.height else 0
        layout(width, if (replacement != null) overlay.height else inputHeight + controlsHeight) {
            if (replacement != null) {
                // Retain the same focused editor/input connection while voice replaces
                // its pixels. Removing or disabling it dismisses the user's IME.
                input.placeRelativeWithLayer(0, 0) { alpha = 0f }
                overlay.placeRelative(0, 0, zIndex = 1f)
            } else {
                input.placeRelative(if (expanded) 0 else side, if (expanded) 0 else (controlsHeight - input.height) / 2)
                left.placeRelative(0, inputHeight + (controlsHeight - left.height) / 2)
                right.placeRelative(width - actions, inputHeight + (controlsHeight - right.height) / 2)
                if (expanded) middle.placeRelative(side, inputHeight + (controlsHeight - middle.height) / 2)
            }
        }
    }
}
