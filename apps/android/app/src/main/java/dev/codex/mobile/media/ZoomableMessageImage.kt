package dev.codex.mobile

import android.graphics.Bitmap
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculateCentroid
import androidx.compose.foundation.gestures.calculateCentroidSize
import androidx.compose.foundation.gestures.calculatePan
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.FilterQuality
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.withTransform
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.PointerInputScope
import androidx.compose.ui.input.pointer.positionChanged
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import kotlin.math.abs
import kotlin.math.roundToInt

/** A fitted image lets its enclosing gallery handle one-finger swipes. */
private suspend fun PointerInputScope.detectGalleryImageGestures(canPan: () -> Boolean, onGesture: (Offset, Offset, Float) -> Unit) {
    awaitEachGesture {
        awaitFirstDown(requireUnconsumed = false)
        var imageGesture = false
        var pastSlop = false
        var accumulatedZoom = 1f
        var accumulatedPan = Offset.Zero
        do {
            val event = awaitPointerEvent()
            if (event.changes.any { it.isConsumed }) break
            val multiplePointers = event.changes.count { it.pressed } > 1
            imageGesture = imageGesture || multiplePointers || canPan()
            if (imageGesture) {
                val zoom = event.calculateZoom()
                val pan = event.calculatePan()
                if (!pastSlop) {
                    accumulatedZoom *= zoom
                    accumulatedPan += pan
                    val zoomMotion = abs(1f - accumulatedZoom) * event.calculateCentroidSize(useCurrent = false)
                    pastSlop = zoomMotion > viewConfiguration.touchSlop || accumulatedPan.getDistance() > viewConfiguration.touchSlop
                }
                if (pastSlop && (zoom != 1f || pan != Offset.Zero)) onGesture(event.calculateCentroid(useCurrent = false), pan, zoom)
                if (pastSlop || multiplePointers) event.changes.forEach { if (it.positionChanged()) it.consume() }
            }
        } while (event.changes.any { it.pressed })
    }
}

@Composable internal fun ZoomableMessageImage(bitmap: Bitmap, name: String, transform: ImagePreviewTransform,
    allowGallerySwipe: Boolean = false, onTransform: (ImagePreviewTransform) -> Unit) {
    var viewport by remember { mutableStateOf(IntSize.Zero) }
    val latest by rememberUpdatedState(transform)
    val update by rememberUpdatedState(onTransform)
    val image = remember(bitmap) { bitmap.asImageBitmap() }
    val description = stringResource(R.string.ui_image_transform, (transform.zoom * 100).roundToInt(), transform.quarterTurns * 90)
    fun gesture(factor: Float, pan: Offset, focus: Offset) = latest.gesture(factor, pan.x, pan.y, focus.x, focus.y,
        bitmap.width.toFloat(), bitmap.height.toFloat(), viewport.width.toFloat(), viewport.height.toFloat())
    LaunchedEffect(viewport) { update(latest.bounded(bitmap.width.toFloat(), bitmap.height.toFloat(), viewport.width.toFloat(), viewport.height.toFloat())) }
    Canvas(Modifier.fillMaxSize().clipToBounds().onSizeChanged { viewport = it }.testTag("message-media-image")
        .semantics { contentDescription = name; stateDescription = description; role = Role.Image }
        .pointerInput(bitmap, allowGallerySwipe) {
            if (allowGallerySwipe) detectGalleryImageGestures(canPan = { latest.zoom > 1f }) { centroid, pan, zoom -> update(gesture(zoom, pan, centroid)) }
            else detectTransformGestures { centroid, pan, zoom, _ -> update(gesture(zoom, pan, centroid)) }
        }
        .pointerInput(bitmap) { detectTapGestures(onDoubleTap = { focus ->
            update(if (latest.zoom > 1f) latest.fit() else gesture(2.5f, Offset.Zero, focus))
        }) }) {
        val fitted = fittedPreviewImage(bitmap.width.toFloat(), bitmap.height.toFloat(), size.width, size.height, transform.quarterTurns)
        val width = fitted.width.roundToInt(); val height = fitted.height.roundToInt()
        if (width > 0 && height > 0) withTransform({
            translate(size.width / 2f + transform.x, size.height / 2f + transform.y)
            rotate(transform.quarterTurns * 90f, Offset.Zero)
            scale(transform.zoom, transform.zoom, Offset.Zero)
        }) { drawImage(image, dstOffset = IntOffset(-width / 2, -height / 2), dstSize = IntSize(width, height), filterQuality = FilterQuality.High) }
    }
}
