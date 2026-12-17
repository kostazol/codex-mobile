package dev.codex.mobile

import java.io.InputStreamReader
import java.nio.charset.CharacterCodingException

internal const val MAX_PLAIN_TEXT_PREVIEW_CHARS = 65_536
internal const val MAX_MARKDOWN_PREVIEW_CHARS = 128_000

internal data class AttachmentTextExcerpt(val text: String, val truncated: Boolean)

internal fun ByteArray.previewUtf8Text(limit: Int): AttachmentTextExcerpt? {
    val prefix = CharArray(limit + 2)
    return try {
        InputStreamReader(inputStream(), Charsets.UTF_8.newDecoder()).use { reader ->
            var count = 0
            while (count < prefix.size) {
                val read = reader.read(prefix, count, prefix.size - count)
                if (read < 0) break
                count += read
            }
            val start = if (count > 0 && prefix[0] == '\uFEFF') 1 else 0
            var end = minOf(start + limit, count)
            val truncated = end < count
            if (truncated && prefix[end - 1].isHighSurrogate() && prefix[end].isLowSurrogate()) end--
            AttachmentTextExcerpt(String(prefix, start, end - start), truncated)
        }
    } catch (_: CharacterCodingException) {
        null
    }
}

private const val MAX_ATTACHMENT_ROW_CHARS = 2048
private const val MAX_ATTACHMENT_ROW_LINES = 24

internal data class AttachmentTextRow(val start: Int, val text: String)

/** Split on line boundaries where possible and keep only offsets for offscreen rows. */
internal class AttachmentTextRows(private val source: String) : AbstractList<AttachmentTextRow>() {
    private var bounds = IntArray(64)
    override var size: Int = 0
        private set

    init {
        var start = 0
        var newlines = 0
        var lastBreak = -1
        var index = 0
        while (index < source.length) {
            val lineBreak = source[index] == '\n' || source[index] == '\r' && source.getOrNull(index + 1) != '\n'
            if (lineBreak) {
                lastBreak = index
                newlines++
            }
            if (index - start >= MAX_ATTACHMENT_ROW_CHARS || newlines == MAX_ATTACHMENT_ROW_LINES) {
                var end = if (lastBreak >= start) lastBreak else index
                if (end > start && source[end - 1].isHighSurrogate() && source[end].isLowSurrogate()) end--
                val atBreak = lastBreak == end
                val trimCr = atBreak && end > start && source[end - 1] == '\r'
                addBounds(start, if (trimCr) end - 1 else end)
                start = if (atBreak) end + 1 else end
                newlines = 0
                lastBreak = -1
                index = start
            } else index++
        }
        addBounds(start, source.length)
    }

    fun start(index: Int): Int = bounds[index * 2]
    fun end(index: Int): Int = bounds[index * 2 + 1]

    override fun get(index: Int): AttachmentTextRow {
        if (index !in indices) throw IndexOutOfBoundsException("Invalid attachment row: $index")
        return AttachmentTextRow(start(index), source.substring(start(index), end(index)))
    }

    private fun addBounds(start: Int, end: Int) {
        if (size * 2 == bounds.size) bounds = bounds.copyOf(bounds.size * 2)
        bounds[size * 2] = start
        bounds[size * 2 + 1] = end
        size++
    }
}
