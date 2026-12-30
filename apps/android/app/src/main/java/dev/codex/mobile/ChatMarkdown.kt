package dev.codex.mobile

import androidx.compose.ui.res.stringResource

import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.DisableSelection
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.ParagraphStyle
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextIndent
import androidx.compose.ui.text.withLink
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

internal sealed interface MarkdownBlock {
    data class Paragraph(val text: String) : MarkdownBlock
    data class Heading(val text: String, val level: Int) : MarkdownBlock
    data class Code(val text: String, val language: String, val copyText: String? = text, val wrap: Boolean = false) : MarkdownBlock
    data class Quote(val text: String) : MarkdownBlock
    data class ListBlock(val items: MutableList<MarkdownListItem>) : MarkdownBlock
    data class Table(
        val rows: List<List<String>>,
        val hasHeader: Boolean = true,
        val columns: Int = rows.maxOfOrNull { it.size } ?: 0,
        val scrollGroup: Int? = null,
    ) : MarkdownBlock
    data class Visualization(val target: String) : MarkdownBlock
    data class Desktop(val markup: HistoryDesktopMarkup) : MarkdownBlock
    data object Rule : MarkdownBlock
}

internal data class MarkdownListItem(val marker: String, val text: String)
private val standaloneFileLink = Regex(""" {0,3}\[[^\]\r\n]+\]\(<([^>\r\n]+)>\)[ \t]*""")
private val fenceLine = Regex("""[ \t]*(`{3,}|~{3,})(.*)""")

private fun openingFence(line: String): MatchResult? = fenceLine.matchEntire(line)?.takeUnless {
    it.groupValues[1].first() == '`' && '`' in it.groupValues[2]
}

private fun isClosingFence(line: String, marker: String): Boolean {
    val candidate = fenceLine.matchEntire(line) ?: return false
    return candidate.groupValues[1].startsWith(marker) && candidate.groupValues[2].isBlank()
}

private fun codeSpanAfter(line: String, initial: Int): Int {
    var delimiter = initial
    var index = 0
    while (index < line.length) {
        val next = line.getOrNull(index + 1)
        if (delimiter == 0 && line[index] == '\\' && (next == '\\' || next == '`')) {
            index += 2
        } else if (line[index] == '`') {
            val start = index
            while (index < line.length && line[index] == '`') index++
            val length = index - start
            if (delimiter == 0) delimiter = length else if (delimiter == length) delimiter = 0
        } else index++
    }
    return delimiter
}

private data class MarkdownTableLine(val cells: List<String>, val separated: Boolean)

/** A pipe preceded by an odd run of backslashes belongs to the cell, even inside code spans. */
private fun markdownTableLine(source: String): MarkdownTableLine {
    val line = source.trim()
    val cells = mutableListOf<String>()
    val cell = StringBuilder()
    var backslashes = 0
    var leading = false
    var trailing = false
    var separated = false
    line.forEachIndexed { index, char ->
        if (char == '|') {
            if (backslashes % 2 == 0) {
                separated = true
                leading = leading || index == 0
                trailing = index == line.lastIndex
                cells += cell.toString().trim()
                cell.clear()
            } else {
                // GFM removes the delimiter escape before inline parsing. The
                // remaining escapes and code span content are left to that parser.
                cell.deleteCharAt(cell.lastIndex)
                cell.append(char)
            }
        } else cell.append(char)
        backslashes = if (char == '\\') backslashes + 1 else 0
    }
    cells += cell.toString().trim()
    return MarkdownTableLine(cells.drop(if (leading) 1 else 0).dropLast(if (trailing) 1 else 0), separated)
}

/** Render Markdown natively and recognize only source-backed visualization actions. */
internal fun markdownBlocks(text: String, visualizationTargets: Set<String> = emptySet(), renderDesktopMarkup: Boolean = false): List<MarkdownBlock> {
    val lines = text.replace("\r\n", "\n").lines()
    val result = mutableListOf<MarkdownBlock>()
    var index = 0
    val heading = Regex("^(#{1,6})\\s+(.+)$")
    val bullet = Regex("^\\s*([-*+] |[0-9]+[.)] )(.+)$")
    val tableDivider = Regex(":?-{3,}:?")
    fun tableHeader(at: Int): List<String>? {
        if (at + 1 >= lines.size || '|' !in lines[at]) return null
        val header = markdownTableLine(lines[at])
        if (!header.separated || header.cells.isEmpty()) return null
        val divider = markdownTableLine(lines[at + 1]).cells
        return header.cells.takeIf { it.size == divider.size && divider.all(tableDivider::matches) }
    }
    fun visualizationTarget(line: String): String? {
        if (visualizationTargets.isEmpty()) return null
        return standaloneFileLink.matchEntire(line)?.groupValues?.get(1)?.takeIf(visualizationTargets::contains)
    }
    fun desktopMarkup(line: String) = if (renderDesktopMarkup && ':' in line) historyDesktopMarkup(line) else null
    while (index < lines.size) {
        val line = lines[index]
        val visualization = visualizationTarget(line)
        val desktop = desktopMarkup(line)
        val fence = openingFence(line)
        val header = tableHeader(index)
        when {
            line.isBlank() -> index++
            fence != null -> {
                val marker = fence.groupValues[1]
                val language = fence.groupValues[2].trim().take(24)
                val code = mutableListOf<String>(); index++
                while (index < lines.size && !isClosingFence(lines[index], marker)) code += lines[index++]
                if (index < lines.size) index++
                result += MarkdownBlock.Code(code.joinToString("\n"), language)
            }
            visualization != null -> {
                result += MarkdownBlock.Visualization(visualization)
                index++
            }
            desktop != null -> {
                result += MarkdownBlock.Desktop(desktop)
                index++
            }
            header != null -> {
                val rows = mutableListOf(header); index += 2
                while (index < lines.size && '|' in lines[index] && desktopMarkup(lines[index]) == null) rows += markdownTableLine(lines[index++]).cells
                result += MarkdownBlock.Table(rows)
            }
            heading.matches(line) -> { val match = heading.find(line)!!; result += MarkdownBlock.Heading(match.groupValues[2], match.groupValues[1].length); index++ }
            line.trim().matches(Regex("([-*_])(?:\\s*\\1){2,}")) -> { result += MarkdownBlock.Rule; index++ }
            line.trimStart().startsWith("> ") -> { result += MarkdownBlock.Quote(line.trimStart().removePrefix("> ")); index++ }
            bullet.matches(line) -> {
                val match = bullet.find(line)!!
                val marker = match.groupValues[1].trim()
                val item = MarkdownListItem(if (marker.first().isDigit()) marker else "•", match.groupValues[2])
                val list = result.lastOrNull() as? MarkdownBlock.ListBlock
                if (list == null) result += MarkdownBlock.ListBlock(mutableListOf(item)) else list.items.add(item)
                index++
            }
            else -> {
                val paragraph = mutableListOf(line); index++
                var codeSpan = if (renderDesktopMarkup) codeSpanAfter(line, 0) else 0
                while (index < lines.size) {
                    val next = lines[index]
                    if (next.isBlank() || openingFence(next) != null || heading.matches(next) ||
                        bullet.matches(next) || next.trimStart().startsWith("> ") || visualizationTarget(next) != null ||
                        codeSpan == 0 && desktopMarkup(next) != null ||
                        tableHeader(index) != null
                    ) break
                    paragraph += next
                    if (renderDesktopMarkup) codeSpan = codeSpanAfter(next, codeSpan)
                    index++
                }
                result += MarkdownBlock.Paragraph(paragraph.joinToString("\n"))
            }
        }
    }
    return result
}

private val characterEntity = Regex("&(?:#[xX][0-9a-fA-F]{1,6}|#[0-9]{1,7}|[A-Za-z][A-Za-z0-9]{1,31});")
private val namedEntities = mapOf("amp" to "&", "lt" to "<", "gt" to ">", "quot" to "\"", "apos" to "'", "nbsp" to "\u00a0")
private fun decodeEntity(entity: String): String {
    val body = entity.substring(1, entity.length - 1)
    if (!body.startsWith('#')) return namedEntities[body] ?: entity
    val hex = body.startsWith("#x", ignoreCase = true)
    val point = body.drop(if (hex) 2 else 1).toIntOrNull(if (hex) 16 else 10) ?: return entity
    return if (point in 1..0x10ffff && point !in 0xd800..0xdfff) String(Character.toChars(point)) else "\uFFFD"
}
private fun decodeEntities(text: String) = characterEntity.replace(text) { decodeEntity(it.value) }

private fun absolutePcImagePath(value: String): Boolean =
    value.length > 1 && value[0] == '/' && value[1] != '/' && value[1] != '\\' ||
        value.length > 2 && (value[0] in 'A'..'Z' || value[0] in 'a'..'z') &&
        value[1] == ':' && (value[2] == '/' || value[2] == '\\')

/** Bounded recursive inline parsing; no HTML execution or arbitrary URI schemes. */
internal fun inlineMarkdown(
    text: String,
    codeBackground: Color,
    linkColor: Color,
    fileLinks: Map<String, () -> Unit> = emptyMap(),
    openThread: ((String) -> Unit)? = null,
    localImageAltText: Boolean = false,
): AnnotatedString = buildAnnotatedString {
    val linkStyle = TextLinkStyles(style = SpanStyle(color = linkColor, textDecoration = TextDecoration.Underline))
    fun supportedUrl(value: String): Boolean = runCatching {
        val uri = java.net.URI(value)
        uri.scheme?.lowercase() in listOf("http", "https") && !uri.host.isNullOrBlank()
    }.getOrDefault(false)
    fun render(input: String, depth: Int, insideLink: Boolean = false) {
        if (depth > 8) { append(input); return }
        var index = 0
        while (index < input.length) {
            if (input[index] == '\\' && index + 1 < input.length && input[index + 1] in "\\`*_{}[]()#+-.!>~&|") {
                append(input[index + 1]); index += 2; continue
            }
            if (input[index] == '`') {
                var markerEnd = index + 1
                while (input.getOrNull(markerEnd) == '`') markerEnd++
                val length = markerEnd - index
                val marker = "`".repeat(length)
                val end = input.indexOf(marker, index + length)
                if (end > index + length) {
                    withStyle(SpanStyle(fontFamily = FontFamily.Monospace, background = codeBackground, fontSize = 14.sp)) { append(input.substring(index + length, end)) }
                    index = end + length; continue
                }
            }
            val image = input[index] == '!' && input.getOrNull(index + 1) == '['
            if (!insideLink && (input[index] == '[' || image)) {
                val labelStart = index + if (image) 2 else 1
                val labelEnd = input.indexOf("](", labelStart)
                if (labelEnd >= 0) {
                    var end = labelEnd + 2
                    var balance = 1
                    val angle = input.getOrNull(end) == '<'
                    if (angle) {
                        val close = input.indexOf(">)", end + 1)
                        if (close >= 0) { end = close + 1; balance = 0 }
                    }
                    while (!angle && end < input.length && balance > 0 && !input[end].isWhitespace()) {
                        if (input[end] == '(') balance++
                        if (input[end] == ')') balance--
                        if (balance > 0) end++
                    }
                    val url = decodeEntities(input.substring(labelEnd + 2, end).let { if (angle) it.removeSurrounding("<", ">") else it })
                    val threadId = if (!image && openThread != null) desktopThreadLink(url) else null
                    val fileAction = fileLinks[url]
                    if (balance == 0 && (threadId != null || fileAction != null || supportedUrl(url))) {
                        val link = when {
                            threadId != null -> LinkAnnotation.Clickable(url, linkStyle) { openThread?.invoke(threadId) }
                            fileAction != null -> LinkAnnotation.Clickable(url, linkStyle) { fileAction() }
                            else -> LinkAnnotation.Url(url, linkStyle)
                        }
                        withLink(link) { render(input.substring(labelStart, labelEnd), depth + 1, true) }
                        index = end + 1; continue
                    }
                    if (balance == 0 && image) {
                        val alt = input.substring(labelStart, labelEnd)
                        if (localImageAltText && alt.isNotBlank() && absolutePcImagePath(url)) {
                            render(alt, depth + 1, true)
                        } else append(input.substring(index, end + 1))
                        index = end + 1; continue
                    }
                }
            }
            if (input[index] == '&') {
                val entity = characterEntity.matchAt(input, index)
                if (entity != null) { append(decodeEntity(entity.value)); index = entity.range.last + 1; continue }
            }
            if (!insideLink && (input.startsWith("https://", index, true) || input.startsWith("http://", index, true))) {
                var end = index
                while (end < input.length && !input[end].isWhitespace() && input[end] !in "<>\"") end++
                var url = input.substring(index, end).trimEnd('.', ',', ';', ':', '!', '?')
                while (url.endsWith(')') && url.count { it == ')' } > url.count { it == '(' } ||
                    url.endsWith(']') && url.count { it == ']' } > url.count { it == '[' }) url = url.dropLast(1)
                if (supportedUrl(url)) {
                    withLink(LinkAnnotation.Url(url, linkStyle)) { append(url) }
                    index += url.length; continue
                }
            }
            val marker = listOf("**", "__", "~~", "*", "_").firstOrNull { input.startsWith(it, index) &&
                !(it.contains('_') && index > 0 && input[index - 1].isLetterOrDigit()) }
            if (marker != null) {
                val end = input.indexOf(marker, index + marker.length)
                if (end > index + marker.length) {
                    val style = when (marker) {
                        "**", "__" -> SpanStyle(fontWeight = FontWeight.Bold)
                        "~~" -> SpanStyle(textDecoration = TextDecoration.LineThrough)
                        else -> SpanStyle(fontStyle = FontStyle.Italic)
                    }
                    withStyle(style) { render(input.substring(index + marker.length, end), depth + 1, insideLink) }
                    index = end + marker.length; continue
                }
            }
            append(input[index++])
        }
    }
    render(text, 0)
}

@Composable fun ChatMarkdown(
    text: String,
    modifier: Modifier = Modifier,
    fileLinks: Map<String, () -> Unit> = emptyMap(),
    visualizationTargets: Set<String> = emptySet(),
    renderDesktopMarkup: Boolean = false,
    openThread: ((String) -> Unit)? = null,
) {
    val blocks = remember(text, visualizationTargets, renderDesktopMarkup) { markdownBlocks(text, visualizationTargets, renderDesktopMarkup) }
    val colors = MaterialTheme.colorScheme
    val linkColor = LocalContentColor.current
    val currentFiles by rememberUpdatedState(fileLinks)
    val currentThreadAction by rememberUpdatedState(openThread)
    val stableFileLinks = remember(fileLinks.keys) { fileLinks.keys.associateWith { target -> { currentFiles[target]?.invoke(); Unit } } }
    val stableThreadAction: ((String) -> Unit)? = remember(openThread != null) {
        if (openThread == null) null else { id -> currentThreadAction?.invoke(id); Unit }
    }
    val renderInline: (String) -> AnnotatedString = remember(text, colors.surfaceContainerHigh, linkColor, stableFileLinks,
        stableThreadAction, renderDesktopMarkup) {
        val annotations = mutableMapOf<String, AnnotatedString>()
        val render: (String) -> AnnotatedString = { source -> annotations.getOrPut(source) {
            inlineMarkdown(source, colors.surfaceContainerHigh, linkColor, stableFileLinks, stableThreadAction, localImageAltText = renderDesktopMarkup)
        } }
        render
    }
    SelectionContainer {
        Column(modifier) {
            blocks.forEachIndexed { index, block ->
                if (index > 0) Spacer(Modifier.height(20.dp))
                MarkdownBlockContent(block, renderInline, fileLinks, openThread)
            }
        }
    }
}

@Composable internal fun MarkdownBlockContent(
    block: MarkdownBlock,
    renderInline: (String) -> AnnotatedString,
    fileLinks: Map<String, () -> Unit> = emptyMap(),
    openThread: ((String) -> Unit)? = null,
    search: MarkdownBlockSearch? = null,
    tableScroll: ScrollState? = null,
) {
    val colors = MaterialTheme.colorScheme
    val typography = MaterialTheme.typography
    when (block) {
        is MarkdownBlock.Code -> CodeBlock(block, search)
        is MarkdownBlock.Rule -> HorizontalDivider(Modifier.padding(vertical = 4.dp), color = colors.outlineVariant)
        is MarkdownBlock.Table -> MarkdownTable(block, renderInline, search, tableScroll ?: rememberScrollState())
        is MarkdownBlock.ListBlock -> MarkdownList(block.items, renderInline, search)
        is MarkdownBlock.Desktop -> DesktopMarkupBlock(block.markup, openThread)
        is MarkdownBlock.Visualization -> {
            val open = fileLinks[block.target]
            if (open != null) {
                DisableSelection {
                    FilledTonalButton(
                        onClick = open,
                        modifier = Modifier.heightIn(min = 48.dp).testTag("message-visualization-open"),
                    ) {
                        Text(stringResource(R.string.ui_visualization_open))
                        Spacer(Modifier.width(ButtonDefaults.IconSpacing))
                        ChatIcon(ChatGlyph.ChevronRight, modifier = Modifier.size(ButtonDefaults.IconSize))
                    }
                }
            }
        }
        is MarkdownBlock.Paragraph -> MarkdownText(renderInline(block.text), typography.bodyLarge, search?.matches(0))
        is MarkdownBlock.Heading -> {
            val style = if (block.level <= 2) typography.titleLarge else typography.titleMedium
            MarkdownText(renderInline(block.text), style.copy(fontWeight = FontWeight.SemiBold), search?.matches(0), Modifier.padding(top = 4.dp))
        }
        is MarkdownBlock.Quote -> {
            Row(Modifier.height(IntrinsicSize.Min), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                Box(Modifier.width(3.dp).fillMaxHeight().background(colors.outlineVariant, RoundedCornerShape(2.dp)))
                MarkdownText(renderInline(block.text), typography.bodyLarge.copy(color = colors.onSurfaceVariant), search?.matches(0))
            }
        }
    }
}

@Composable internal fun MarkdownText(
    text: AnnotatedString,
    style: TextStyle,
    search: MarkdownTextSearch?,
    modifier: Modifier = Modifier,
) {
    if (search == null) {
        Text(text, modifier, style = style)
        return
    }
    val colors = MaterialTheme.colorScheme
    val markedText = remember(text, search, colors) {
        buildAnnotatedString {
            append(text)
            for (range in search.ranges) {
                val style = if (range == search.active) SpanStyle(color = colors.onPrimaryContainer, background = colors.primaryContainer)
                    else SpanStyle(color = colors.onSecondaryContainer, background = colors.secondaryContainer)
                addStyle(style, range.first, range.last + 1)
            }
        }
    }
    val requester = remember { BringIntoViewRequester() }
    var matchBounds by remember(search.active, text) { mutableStateOf<Rect?>(null) }
    LaunchedEffect(search.active, matchBounds) {
        matchBounds?.let { requester.bringIntoView(it) }
    }
    Text(markedText, modifier.bringIntoViewRequester(requester), style = style, onTextLayout = { layout ->
        matchBounds = search.active?.first?.let(layout::getBoundingBox)
    })
}

@Composable private fun DesktopMarkupBlock(markup: HistoryDesktopMarkup, openThread: ((String) -> Unit)?) {
    when (markup) {
        is HistoryDesktopMarkup.BrowserCompleted -> Row(
            modifier = Modifier.testTag("history-browser-completed"),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            val color = MaterialTheme.colorScheme.onSurfaceVariant
            ChatIcon(ChatGlyph.Check, modifier = Modifier.size(18.dp), tint = color)
            Text(markup.title, color = color, style = MaterialTheme.typography.bodyMedium)
        }
        is HistoryDesktopMarkup.CreatedThread -> DisableSelection {
            if (openThread != null) {
                FilledTonalButton(
                    onClick = { openThread(markup.threadId) },
                    modifier = Modifier.testTag("history-created-thread"),
                ) { Text(stringResource(R.string.ui_history_open_created_thread)) }
            } else {
                Text(stringResource(R.string.ui_history_thread_created), style = MaterialTheme.typography.bodyMedium)
            }
        }
        HistoryDesktopMarkup.UnavailableVisualization -> DisableSelection {
            Text(
                stringResource(R.string.ui_visualization_open_failed),
                modifier = Modifier.testTag("history-visualization-unavailable"),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodyMedium,
            )
        }
    }
}

@Composable private fun MarkdownList(items: List<MarkdownListItem>, renderInline: (String) -> AnnotatedString, search: MarkdownBlockSearch?) {
    val style = MaterialTheme.typography.bodyLarge
    val measurer = rememberTextMeasurer()
    val density = LocalDensity.current
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        for ((index, item) in items.withIndex()) {
            // Compose inserts a newline between selected Text nodes. Keep each marker with its item.
            val prefix = "${item.marker} "
            val width = measurer.measure(prefix, style = style, softWrap = false).size.width
            val indent = with(density) { width.toSp() }
            val text = buildAnnotatedString {
                withStyle(ParagraphStyle(textIndent = TextIndent(restLine = indent))) {
                    append(prefix)
                    append(renderInline(item.text))
                }
            }
            MarkdownText(text, style, search?.matches(index), Modifier.fillMaxWidth())
        }
    }
}

@Composable private fun CodeBlock(block: MarkdownBlock.Code, search: MarkdownBlockSearch?) {
    val clipboard = LocalClipboardManager.current
    var copied by remember(block.copyText) { mutableStateOf(false) }
    Surface(shape = RoundedCornerShape(14.dp), color = MaterialTheme.colorScheme.surfaceContainerLow) {
        Column(Modifier.fillMaxWidth()) {
            if (block.copyText != null) DisableSelection {
                Row(Modifier.fillMaxWidth().background(MaterialTheme.colorScheme.surfaceContainer).padding(start = 14.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(block.language.ifBlank { stringResource(R.string.semantic_code) }, Modifier.weight(1f), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    TextButton(onClick = { clipboard.setText(AnnotatedString(block.copyText)); copied = true }) { ChatIcon(if (copied) ChatGlyph.Check else ChatGlyph.Copy, modifier = Modifier.size(15.dp)); Spacer(Modifier.width(6.dp)); Text(stringResource(if (copied) R.string.ui_copied else R.string.ui_copy), style = MaterialTheme.typography.labelMedium) }
                }
            }
            val style = LocalTextStyle.current.copy(fontFamily = FontFamily.Monospace, fontSize = 13.sp, lineHeight = 21.sp)
            val layout = if (block.wrap) Modifier.fillMaxWidth() else Modifier.horizontalScroll(rememberScrollState())
            Box(layout.padding(14.dp)) {
                MarkdownText(AnnotatedString(block.text), style, search?.matches(0))
            }
        }
    }
}

@Composable private fun MarkdownTable(
    block: MarkdownBlock.Table,
    renderInline: (String) -> AnnotatedString,
    search: MarkdownBlockSearch?,
    scroll: ScrollState,
) {
    var textIndex = 0
    Column(Modifier.horizontalScroll(scroll)) {
        block.rows.forEachIndexed { index, row ->
            val header = block.hasHeader && index == 0
            val style = MaterialTheme.typography.bodyMedium.copy(fontWeight = if (header) FontWeight.SemiBold else FontWeight.Normal)
            Row(Modifier.background(if (header) MaterialTheme.colorScheme.surfaceContainer else Color.Transparent)) {
                repeat(block.columns) { column ->
                    val slot = if (column < row.size) textIndex++ else null
                    MarkdownText(renderInline(row.getOrElse(column) { "" }), style, slot?.let { search?.matches(it) }, Modifier.width(180.dp).padding(12.dp))
                }
            }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
        }
    }
}
