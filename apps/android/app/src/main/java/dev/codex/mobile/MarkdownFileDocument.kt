package dev.codex.mobile

import androidx.compose.ui.graphics.Color
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive

internal const val AUTO_MARKDOWN_PREVIEW_BYTES = 5 * 1024 * 1024
private const val MAX_MARKDOWN_CLIPBOARD_BYTES = 512 * 1024
private const val MAX_MARKDOWN_ROW_CHARS = 2048
private const val MAX_MARKDOWN_ROW_LINES = 24
private const val MAX_MARKDOWN_RENDER_LINES = 200_000

internal fun MessageAttachment.isMarkdownFile(body: MessageMediaBody?): Boolean {
    if (!canOpen || kind != "file" || isVisualization()) return false
    val mime = body?.mimeType?.substringBefore(';')?.trim() ?: mimeType
    return name.endsWith(".md", true) || name.endsWith(".markdown", true) ||
        mime.equals("text/markdown", true) || mime.equals("text/x-markdown", true)
}

internal data class MarkdownFileDocument(
    val source: String,
    val sourceRows: List<MarkdownFileRow>,
    val formatOnOpen: Boolean,
    val canCopySource: Boolean,
)

internal data class MarkdownFileRendering(
    val blocks: List<MarkdownBlock>,
    val headings: List<MarkdownFileHeading>,
)

internal data class MarkdownFileHeading(val row: Int, val level: Int, val text: String)
internal data class MarkdownFileRow(val start: Int, val text: String)
internal data class MarkdownFileMatch(val slot: Int, val range: IntRange)
internal data class MarkdownTextSearch(val ranges: List<IntRange>, val active: IntRange?)

internal class MarkdownBlockSearch(rowMatches: List<MarkdownFileMatch>, active: MarkdownFileMatch?) {
    private val bySlot = rowMatches.groupBy({ it.slot }, { it.range })
    private val current = active

    fun matches(slot: Int): MarkdownTextSearch? =
        bySlot[slot]?.let { MarkdownTextSearch(it, current?.takeIf { match -> match.slot == slot }?.range) }
}

internal fun markdownFileDocument(bytes: ByteArray): MarkdownFileDocument? {
    if (bytes.size > MAX_MESSAGE_MEDIA_BYTES) return null
    val source = runCatching { bytes.decodeToString(throwOnInvalidSequence = true) }.getOrNull()
        ?.removePrefix("\uFEFF") ?: return null
    if (source.any { it.isISOControl() && it !in "\r\n\t" }) return null
    return MarkdownFileDocument(
        source,
        markdownTextRows(source),
        formatOnOpen = bytes.size <= AUTO_MARKDOWN_PREVIEW_BYTES,
        canCopySource = bytes.size <= MAX_MARKDOWN_CLIPBOARD_BYTES,
    )
}

internal suspend fun MarkdownFileDocument.render(): MarkdownFileRendering? {
    val work = currentCoroutineContext()
    for ((index, line) in source.lineSequence().withIndex()) {
        if (index >= MAX_MARKDOWN_RENDER_LINES || line.length > MAX_MARKDOWN_ROW_CHARS) return null
        if (index % 256 == 0) work.ensureActive()
    }
    work.ensureActive()
    val blocks = buildList {
        markdownBlocks(source).forEachIndexed { index, block ->
            work.ensureActive()
            if (block is MarkdownBlock.Table && block.columns > 40) return null
            addAll(markdownFileBlockRows(index, block, canCopySource))
        }
    }
    val headings = blocks.mapIndexedNotNull { index, block ->
        if (block is MarkdownBlock.Heading) {
            work.ensureActive()
            MarkdownFileHeading(index, block.level, block.searchableText().single())
        } else null
    }
    return MarkdownFileRendering(blocks, headings)
}

private fun markdownFileBlockRows(index: Int, block: MarkdownBlock, canCopySource: Boolean): List<MarkdownBlock> = when (block) {
    is MarkdownBlock.Paragraph -> markdownTextRows(block.text).map { MarkdownBlock.Paragraph(it.text) }
    is MarkdownBlock.Code -> markdownTextRows(block.text).mapIndexed { part, row ->
        val canCopyCode = canCopySource || block.text.length <= MAX_MARKDOWN_CLIPBOARD_BYTES / 3
        block.copy(text = row.text, copyText = block.text.takeIf { part == 0 && canCopyCode }, wrap = true)
    }
    is MarkdownBlock.ListBlock -> block.items.chunked(MAX_MARKDOWN_ROW_LINES).map { MarkdownBlock.ListBlock(it.toMutableList()) }
    is MarkdownBlock.Table -> {
        val columns = block.rows.maxOf { it.size }
        block.rows.chunked((160 / columns).coerceIn(1, MAX_MARKDOWN_ROW_LINES)).mapIndexed { part, rows ->
            MarkdownBlock.Table(rows, hasHeader = part == 0, columns = columns, scrollGroup = index)
        }
    }
    else -> listOf(block)
}

// Keep layout work bounded while retaining the original document for copying
// and export. Line boundaries are preferred, including on the source tab.
private fun markdownTextRows(text: String): List<MarkdownFileRow> = buildList {
    var start = 0
    var newlines = 0
    var lastBreak = -1
    var index = 0
    while (index < text.length) {
        val lineBreak = text[index] == '\n' || text[index] == '\r' && text.getOrNull(index + 1) != '\n'
        if (lineBreak) {
            lastBreak = index
            newlines++
        }
        if (index - start >= MAX_MARKDOWN_ROW_CHARS || newlines == MAX_MARKDOWN_ROW_LINES) {
            var end = if (lastBreak >= start) lastBreak else index
            if (end > start && text[end].isLowSurrogate() && text[end - 1].isHighSurrogate()) end--
            val breakLength = if (lastBreak == end) 1 else 0
            val row = text.substring(start, end)
            add(MarkdownFileRow(start, if (breakLength > 0) row.removeSuffix("\r") else row))
            start = end + breakLength
            newlines = 0
            lastBreak = -1
            index = start
        } else index++
    }
    add(MarkdownFileRow(start, text.substring(start)))
}

private fun MarkdownBlock.searchableText(): List<String> {
    fun inline(text: String) = inlineMarkdown(text, Color.Unspecified, Color.Unspecified).text
    return when (this) {
        is MarkdownBlock.Heading -> listOf(inline(text))
        is MarkdownBlock.Paragraph -> listOf(inline(text))
        is MarkdownBlock.Quote -> listOf(inline(text))
        is MarkdownBlock.Code -> listOf(text)
        is MarkdownBlock.ListBlock -> items.map { "${it.marker} ${inline(it.text)}" }
        is MarkdownBlock.Table -> rows.flatten().map(::inline)
        else -> emptyList()
    }
}

private data class MarkdownRowMatches(val firstIndex: Int, val ranges: List<MarkdownFileMatch>)

internal class MarkdownFileSearch private constructor(
    private val counts: IntArray,
    private val readRow: (Int) -> MarkdownRowMatches?,
) {
    val matchCount get() = counts.last()

    fun rowAt(index: Int): Int? {
        if (index !in 0 until matchCount) return null
        var first = 0
        var last = counts.lastIndex
        while (first < last) {
            val middle = (first + last) / 2
            if (counts[middle + 1] <= index) first = middle + 1 else last = middle
        }
        return first
    }

    fun matches(row: Int, activeIndex: Int): MarkdownBlockSearch? {
        val matches = readRow(row) ?: return null
        val active = if (activeIndex >= counts[row]) matches.ranges.getOrNull(activeIndex - matches.firstIndex) else null
        return MarkdownBlockSearch(matches.ranges, active)
    }

    companion object {
        // Retain counts and the first offset per row. Only visible rows need
        // individual ranges, even if a one-character query has millions of hits.
        suspend fun source(document: MarkdownFileDocument, query: String): MarkdownFileSearch {
            require(query.isNotBlank())
            val work = currentCoroutineContext()
            val text = document.source
            val rows = document.sourceRows
            val counts = IntArray(rows.size + 1)
            val firstOffsets = IntArray(rows.size)
            val firstIndices = IntArray(rows.size)
            var next = text.indexOf(query, ignoreCase = true)
            var previous = -1
            for ((row, part) in rows.withIndex()) {
                work.ensureActive()
                val rowEnd = part.start + part.text.length
                val crossing = previous >= 0 && previous + query.length > part.start
                var first = if (crossing) previous else -1
                var count = counts[row]
                if (part.text.isNotEmpty()) {
                    while (next >= 0 && next < rowEnd) {
                        val end = next + query.length
                        // A match starting at a removed chunk delimiter belongs
                        // to the first row that can display part of the match.
                        if (end > part.start) {
                            if (first < 0) first = next
                            count++
                            previous = next
                        }
                        next = text.indexOf(query, end, ignoreCase = true)
                    }
                }
                firstOffsets[row] = first
                firstIndices[row] = if (crossing) counts[row] - 1 else counts[row]
                counts[row + 1] = count
            }
            return MarkdownFileSearch(counts) { row ->
                val first = firstOffsets[row]
                if (first < 0) return@MarkdownFileSearch null
                val part = rows[row]
                val firstIndex = firstIndices[row]
                var absolute = first
                val ranges = buildList {
                    for (index in firstIndex until counts[row + 1]) {
                        val start = (absolute - part.start).coerceAtLeast(0)
                        val end = (absolute + query.length - part.start).coerceAtMost(part.text.length)
                        if (start < end) add(MarkdownFileMatch(0, start until end))
                        if (index + 1 < counts[row + 1]) absolute = text.indexOf(query, absolute + query.length, ignoreCase = true)
                    }
                }
                MarkdownRowMatches(firstIndex, ranges)
            }
        }

        suspend fun rendered(rendering: MarkdownFileRendering, query: String): MarkdownFileSearch {
            require(query.isNotBlank())
            val work = currentCoroutineContext()
            val blocks = rendering.blocks
            val counts = IntArray(blocks.size + 1)
            for ((row, block) in blocks.withIndex()) {
                work.ensureActive()
                var count = counts[row]
                for (text in block.searchableText()) text.forEachMarkdownMatch(query) { _, _ -> count++ }
                counts[row + 1] = count
            }
            return MarkdownFileSearch(counts) { row ->
                if (counts[row] == counts[row + 1]) return@MarkdownFileSearch null
                val ranges = buildList {
                    blocks[row].searchableText().forEachIndexed { slot, text ->
                        text.forEachMarkdownMatch(query) { start, end -> add(MarkdownFileMatch(slot, start until end)) }
                    }
                }
                MarkdownRowMatches(counts[row], ranges)
            }
        }
    }
}

private inline fun String.forEachMarkdownMatch(query: String, visit: (start: Int, end: Int) -> Unit) {
    var start = indexOf(query, ignoreCase = true)
    while (start >= 0) {
        val end = start + query.length
        visit(start, end)
        start = indexOf(query, startIndex = end, ignoreCase = true)
    }
}
