package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class ImagePreviewTransformTest {
    @Test fun genericFilesUseImageSignaturesRatherThanTheirNamesOrOctetStreamMime() {
        val file = MessageAttachment("png", "answer", "picture.png", "file", canOpen = true)
        val png = ByteArray(24).apply {
            intArrayOf(137, 80, 78, 71, 13, 10, 26, 10).forEachIndexed { index, value -> this[index] = value.toByte() }
            byteArrayOf(73, 72, 68, 82).copyInto(this, 12)
        }
        val body = MessageMediaBody(png, "application/octet-stream")
        assertEquals("image/png", messageImageMime(png)); assertSame(body, previewImageBody(file, body))
        assertNull(previewImageBody(file, MessageMediaBody("not an image".toByteArray(), "image/png")))
        assertNull(previewImageBody(file, null))
        assertNull(previewImageBody(file, MessageMediaBody(ByteArray(MAX_MESSAGE_MEDIA_BYTES + 1), "image/png")))
        for (size in 0 until png.size) assertNull(messageImageMime(png.copyOf(size)))
        assertEquals("image/jpeg", messageImageMime(byteArrayOf(-1, -40, -1, 0)))
        assertEquals("image/gif", messageImageMime("GIF89a".toByteArray() + ByteArray(7)))
        assertEquals("image/webp", messageImageMime("RIFF0000WEBPVP8 ".toByteArray()))
    }
    @Test fun pinchKeepsItsFocusAndPanCannotLoseTheImageBeyondTheViewport() {
        val zoomed = ImagePreviewTransform().gesture(2f, 0f, 0f, 100f, 200f, 400f, 400f, 400f, 400f)
        assertEquals(2f, zoomed.zoom, .001f); assertEquals(100f, zoomed.x, .001f)
        val edge = zoomed.gesture(1f, 10000f, -10000f, 200f, 200f, 400f, 400f, 400f, 400f)
        assertEquals(200f, edge.x, .001f); assertEquals(-200f, edge.y, .001f)
        assertEquals(ImagePreviewTransform(), edge.gesture(.001f, 0f, 0f, 200f, 200f, 400f, 400f, 400f, 400f))
        assertEquals(8f, zoomed.gesture(100f, 0f, 0f, 200f, 200f, 400f, 400f, 400f, 400f).zoom, .001f)
        assertEquals(zoomed, zoomed.gesture(Float.NaN, 0f, 0f, 0f, 0f, 400f, 400f, 400f, 400f))
    }
    @Test fun clockwiseRotationFitsAllFourPositionsAndResetsZoomAndPan() {
        var view = ImagePreviewTransform(3f, 100f, -20f)
        repeat(4) { index ->
            view = view.rotateClockwise()
            assertEquals((index + 1) % 4, view.quarterTurns)
            assertEquals(1f, view.zoom, .001f); assertEquals(0f, view.x, .001f); assertEquals(0f, view.y, .001f)
            val fitted = fittedPreviewImage(1200f, 400f, 400f, 600f, view.quarterTurns)
            val odd = view.quarterTurns % 2 != 0
            val width = if (odd) fitted.height else fitted.width
            val height = if (odd) fitted.width else fitted.height
            assertTrue(width <= 400.01f && height <= 600.01f)
            assertTrue(kotlin.math.abs(width - 400f) < .01f || kotlin.math.abs(height - 600f) < .01f)
        }
        assertEquals(ImagePreviewTransform(), view)
    }
}
