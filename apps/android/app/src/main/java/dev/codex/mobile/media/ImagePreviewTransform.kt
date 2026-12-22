package dev.codex.mobile

internal data class PreviewImageSize(val width: Float, val height: Float)

/** Size before rotation; odd quarter turns fit against the exchanged viewport axes. */
internal fun fittedPreviewImage(width: Float, height: Float, viewportWidth: Float, viewportHeight: Float, quarterTurns: Int): PreviewImageSize {
    if (width <= 0f || height <= 0f || viewportWidth <= 0f || viewportHeight <= 0f) return PreviewImageSize(0f, 0f)
    val odd = quarterTurns % 2 != 0
    val fit = minOf((if (odd) viewportHeight else viewportWidth) / width, (if (odd) viewportWidth else viewportHeight) / height)
    return PreviewImageSize(width * fit, height * fit)
}

/** Screen-space offsets keep dragging natural in all four orientations. */
internal data class ImagePreviewTransform(val zoom: Float = 1f, val x: Float = 0f, val y: Float = 0f, val quarterTurns: Int = 0) {
    fun rotateClockwise() = ImagePreviewTransform(quarterTurns = (quarterTurns + 1) % 4)
    fun fit() = ImagePreviewTransform(quarterTurns = quarterTurns)
    fun bounded(imageWidth: Float, imageHeight: Float, viewportWidth: Float, viewportHeight: Float): ImagePreviewTransform {
        val fitted = fittedPreviewImage(imageWidth, imageHeight, viewportWidth, viewportHeight, quarterTurns)
        val odd = quarterTurns % 2 != 0
        val limitX = maxOf(0f, ((if (odd) fitted.height else fitted.width) * zoom - viewportWidth) / 2f)
        val limitY = maxOf(0f, ((if (odd) fitted.width else fitted.height) * zoom - viewportHeight) / 2f)
        return copy(x = if (limitX == 0f) 0f else x.coerceIn(-limitX, limitX), y = if (limitY == 0f) 0f else y.coerceIn(-limitY, limitY))
    }
    fun gesture(factor: Float, panX: Float, panY: Float, focusX: Float, focusY: Float,
        imageWidth: Float, imageHeight: Float, viewportWidth: Float, viewportHeight: Float): ImagePreviewTransform {
        if (!factor.isFinite() || factor <= 0f || !panX.isFinite() || !panY.isFinite() || !focusX.isFinite() || !focusY.isFinite()) return this
        val nextZoom = (zoom * factor).coerceIn(1f, 8f)
        val ratio = nextZoom / zoom
        val cx = focusX - viewportWidth / 2f; val cy = focusY - viewportHeight / 2f
        return copy(zoom = nextZoom, x = cx + (x - cx) * ratio + panX, y = cy + (y - cy) * ratio + panY)
            .bounded(imageWidth, imageHeight, viewportWidth, viewportHeight)
    }
}
