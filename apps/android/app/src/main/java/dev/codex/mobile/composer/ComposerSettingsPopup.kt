package dev.codex.mobile

import android.view.View
import android.view.ViewTreeObserver
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.unit.*
import androidx.compose.ui.window.Popup
import androidx.compose.ui.window.PopupPositionProvider
import androidx.compose.ui.window.PopupProperties
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat

/** The original menu overlaps the IME while retaining the editor's input connection. */
@Composable internal fun ComposerSettingsPopup(onDismiss: () -> Unit, scroll: ScrollState, tag: String = "model-settings-menu", alignEnd: Boolean = true, content: @Composable ColumnScope.() -> Unit) {
    val view = LocalView.current
    val density = LocalDensity.current
    val margin = with(density) { 12.dp.roundToPx() }
    val root = view.rootView
    fun safeBounds(): IntRect {
        // A non-nested Compose Popup is an attached Android window. Its
        // anchor and returned position are relative to the host window.
        val origin = IntArray(2).also(root::getLocationInWindow)
        val bars = ViewCompat.getRootWindowInsets(root)?.getInsets(WindowInsetsCompat.Type.systemBars())
        val left = origin[0] + (bars?.left ?: 0) + margin
        val top = origin[1] + (bars?.top ?: 0) + margin
        return IntRect(left, top,
            (origin[0] + root.width - (bars?.right ?: 0) - margin).coerceAtLeast(left),
            (origin[1] + root.height - (bars?.bottom ?: 0) - margin).coerceAtLeast(top))
    }
    var bounds by remember(root, margin) { mutableStateOf(safeBounds()) }
    DisposableEffect(root, margin) {
        // Window size and system bars can change without recreating the Activity.
        // A root relayout can precede its final window geometry/insets. Observe
        // both the layout change and the resulting frame without replacing
        // Compose's window-insets listener.
        val tree = root.viewTreeObserver
        val layout = View.OnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> bounds = safeBounds() }
        val preDraw = ViewTreeObserver.OnPreDrawListener { bounds = safeBounds(); true }
        root.addOnLayoutChangeListener(layout)
        tree.addOnPreDrawListener(preDraw)
        bounds = safeBounds()
        onDispose {
            root.removeOnLayoutChangeListener(layout)
            if (tree.isAlive) tree.removeOnPreDrawListener(preDraw)
        }
    }
    if (bounds.width == 0 || bounds.height == 0) return
    val maxWidth = minOf(320.dp, with(density) { bounds.width.toDp() })
    val maxHeight = minOf(540.dp, with(density) { bounds.height.toDp() })
    val provider = remember(root, bounds, alignEnd) {
        object : PopupPositionProvider {
            override fun calculatePosition(anchorBounds: IntRect, windowSize: IntSize, layoutDirection: LayoutDirection, popupContentSize: IntSize): IntOffset {
                // This menu uses window bounds with system-bar margins and can
                // overlap the IME while the editor retains the input connection.
                // Position calculation can run before the asynchronous
                // recomposition which updates the popup's size constraints.
                val (left, top, right, bottom) = safeBounds()
                val x = if ((layoutDirection == LayoutDirection.Ltr) == alignEnd) right - popupContentSize.width else left
                val y = (anchorBounds.center.y - popupContentSize.height / 2).coerceIn(top, (bottom - popupContentSize.height).coerceAtLeast(top))
                return IntOffset(x.coerceAtLeast(left), y)
            }
        }
    }
    Popup(popupPositionProvider = provider, onDismissRequest = onDismiss,
        properties = PopupProperties(focusable = false, clippingEnabled = false, usePlatformDefaultWidth = false)) {
        Surface(shape = RoundedCornerShape(24.dp), color = MaterialTheme.colorScheme.surfaceContainer,
            shadowElevation = 6.dp, modifier = Modifier.widthIn(min = minOf(256.dp, maxWidth), max = maxWidth).width(IntrinsicSize.Max).heightIn(max = maxHeight).testTag(tag)) {
            Column(Modifier.verticalScroll(scroll).padding(vertical = 8.dp), content = content)
        }
    }
}
