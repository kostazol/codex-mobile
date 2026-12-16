package dev.codex.mobile

import androidx.compose.ui.graphics.Color

internal const val MAX_MARKDOWN_FILE_BYTES = 512 * 1024
private const val MAX_MARKDOWN_ROW_CHARS = 2048
private const val MAX_MARKDOWN_ROW_LINES = 24

internal fun MessageAttachment.isMarkdownFile(body: MessageMediaBody?): Boolean {
    if (!canOpen || kind != "file" || isVisualization()) return false
    val mime = body?.mimeType?.substringBefore(';')?.trim() ?: mimeType
    return name.endsWith(".md", true) || name.endsWith(".markdown", true) ||
        mime.equals("text/markdown", true) || mime.equals("text/x-markdown", true)
}

internal data class MarkdownFileDocument(
    val source: String,
    val sourceRows: List<MarkdownFileRow>,
    val blocks: List<MarkdownBlock>?,
    val renderedRows: List<List<String>>,
    val headings: List<MarkdownFileHeading>,
)

internal data class MarkdownFileHeading(val row: Int, val level: Int, val text: String)
internal data class MarkdownFileRow(val start: Int, val text: String)
internal data class MarkdownFileMatch(
    val row: Int,
    val slot: Int,
    val range: IntRange,
    val continuation: List<MarkdownFileMatch> = emptyList(),
)
internal data class MarkdownTextSearch(val ranges: List<IntRange>, val active: IntRange?)

internal class MarkdownBlockSearch(rowMatches: List<MarkdownFileMatch>, active: MarkdownFileMatch?) {
    private val bySlot = rowMatches.groupBy({ it.slot }, { it.range })
    private val current = active

    fun matches(slot: Int): MarkdownTextSearch? =
        bySlot[slot]?.let { MarkdownTextSearch(it, current?.takeIf { match -> match.slot == slot }?.range) }
}

internal fun markdownFileDocument(bytes: ByteArray): MarkdownFileDocument? {
    if (bytes.size > MAX_MARKDOWN_FILE_BYTES) return null
    val source = runCatching { bytes.decodeToString(throwOnInvalidSequence = true) }.getOrNull()
        ?.removePrefix("\uFEFF") ?: return null
    if (source.any { it.isISOControl() && it !in "\r\n\t" }) return null
    val blocks = if (source.lineSequence().any { it.length > MAX_MARKDOWN_ROW_CHARS }) null else {
        val parsed = markdownBlocks(source)
        if (parsed.any { it is MarkdownBlock.Table && it.rows.any { row -> row.size > 40 } }) null
        else parsed.flatMapIndexed(::markdownFileBlockRows)
    }
    val rendered = blocks?.map { it.searchableText() }.orEmpty()
    val headings = blocks.orEmpty().mapIndexedNotNull { index, block ->
        (block as? MarkdownBlock.Heading)?.let { MarkdownFileHeading(index, it.level, rendered[index].single()) }
    }
    return MarkdownFileDocument(source, markdownTextRows(source), blocks, rendered, headings)
}

private fun markdownFileBlockRows(index: Int, block: MarkdownBlock): List<MarkdownBlock> = when (block) {
    is MarkdownBlock.Paragraph -> markdownTextRows(block.text).map { MarkdownBlock.Paragraph(it.text) }
    is MarkdownBlock.Code -> markdownTextRows(block.text).mapIndexed { part, row ->
        block.copy(text = row.text, copyText = block.text.takeIf { part == 0 }, wrap = true)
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

internal fun markdownFileMatches(document: MarkdownFileDocument, sourceMode: Boolean, query: String): List<MarkdownFileMatch> {
    if (query.isBlank()) return emptyList()
    return buildList {
        if (sourceMode) {
            addSourceMatches(document, query)
        } else {
            document.renderedRows.forEachIndexed { row, texts ->
                texts.forEachIndexed { slot, text -> addMarkdownMatches(row, slot, text, query) }
            }
        }
    }
}

private fun MutableList<MarkdownFileMatch>.addSourceMatches(document: MarkdownFileDocument, query: String) {
    val rows = document.sourceRows
    var row = 0
    var start = document.source.indexOf(query, ignoreCase = true)
    while (start >= 0) {
        val end = start + query.length
        while (row + 1 < rows.size && rows[row].start + rows[row].text.length <= start) row++
        var index = row
        val pieces = buildList {
            while (index < rows.size && rows[index].start < end) {
                val part = rows[index]
                val from = (start - part.start).coerceAtLeast(0)
                val to = (end - part.start).coerceAtMost(part.text.length)
                if (from < to) add(MarkdownFileMatch(index, 0, from until to))
                index++
            }
        }
        pieces.firstOrNull()?.let { add(if (pieces.size == 1) it else it.copy(continuation = pieces.drop(1))) }
        start = document.source.indexOf(query, startIndex = end, ignoreCase = true)
    }
}

private fun MutableList<MarkdownFileMatch>.addMarkdownMatches(row: Int, slot: Int, text: String, query: String) {
    var start = text.indexOf(query, ignoreCase = true)
    while (start >= 0) {
        val end = start + query.length
        add(MarkdownFileMatch(row, slot, start until end))
        start = text.indexOf(query, startIndex = end, ignoreCase = true)
    }
}
