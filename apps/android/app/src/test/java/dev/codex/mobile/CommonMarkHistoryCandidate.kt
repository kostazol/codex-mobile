package dev.codex.mobile

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.withLink
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.sp
import org.commonmark.ext.gfm.tables.TableBlock
import org.commonmark.ext.gfm.tables.TableBody
import org.commonmark.ext.gfm.tables.TableCell
import org.commonmark.ext.gfm.tables.TableHead
import org.commonmark.ext.gfm.tables.TableRow
import org.commonmark.ext.gfm.tables.TablesExtension
import org.commonmark.node.*
import org.commonmark.parser.Parser

/** Experimental JVM-only projection for a comparable safe subset. It cannot replace native rendering
 * until unsupported structures and source-bound actions have explicit parity evidence. */
internal object CommonMarkHistoryCandidate {
    private val parser = Parser.builder().extensions(listOf(TablesExtension.create())).build()
    private val codeColor = Color.DarkGray
    private val linkColor = Color.White

    data class Block(val kind: String, val texts: List<AnnotatedString>)
    data class VisibleBlock(val kind: String, val texts: List<String>, val links: List<List<String>>)

    fun List<Block>.visible(): List<VisibleBlock> = map { block ->
        VisibleBlock(block.kind, block.texts.map { it.text }, block.texts.map { text ->
            text.getLinkAnnotations(0, text.length).mapNotNull { (it.item as? LinkAnnotation.Url)?.url }
        })
    }

    fun existing(source: String): List<Block> {
        fun inline(text: String) = inlineMarkdown(text, codeColor, linkColor)
        return markdownBlocks(source, renderDesktopMarkup = true).map { block ->
            when (block) {
                is MarkdownBlock.Paragraph -> Block("paragraph", listOf(inline(block.text)))
                is MarkdownBlock.Heading -> Block("heading:${block.level}", listOf(inline(block.text)))
                is MarkdownBlock.Quote -> Block("quote", listOf(inline(block.text)))
                is MarkdownBlock.Code -> Block("code:${block.language}", listOf(AnnotatedString(block.text)))
                is MarkdownBlock.ListBlock -> Block("list", block.items.map { item ->
                    buildAnnotatedString { append("${item.marker} "); append(inline(item.text)) }
                })
                is MarkdownBlock.Table -> Block("table:${block.columns}", block.rows.flatten().map(::inline))
                MarkdownBlock.Rule -> Block("rule", emptyList())
                else -> error("The comparison corpus must contain ordinary Markdown blocks")
            }
        }
    }

    fun candidate(source: String): List<Block>? {
        // Desktop actions require original source checks and exact descriptors,
        // which CommonMark does not provide in the experiment.
        if (source.lineSequence().any { historyDesktopMarkup(it) != null } || '\uE200' in source) return null
        return try { parser.parse(source).children().map(::block).toList() }
        catch (_: UnsupportedCandidate) { null }
    }

    private fun block(node: Node): Block = when (node) {
        is Paragraph -> Block("paragraph", listOf(inline(node)))
        is Heading -> Block("heading:${node.level}", listOf(inline(node)))
        is BlockQuote -> Block("quote", listOf(inline(onlyParagraph(node))))
        is FencedCodeBlock -> Block("code:${node.info.trim().take(24)}", listOf(AnnotatedString(node.literal.removeSuffix("\n"))))
        is BulletList -> Block("list", node.children().map { item ->
            if (item !is ListItem) throw UnsupportedCandidate()
            buildAnnotatedString { append("• "); append(inline(onlyParagraph(item))) }
        }.toList())
        is TableBlock -> {
            val rows = node.children().flatMap { section ->
                if (section !is TableHead && section !is TableBody) throw UnsupportedCandidate()
                section.children().map { row ->
                    if (row !is TableRow) throw UnsupportedCandidate()
                    row.children().map { cell ->
                        if (cell !is TableCell) throw UnsupportedCandidate()
                        inline(cell)
                    }.toList()
                }
            }.toList()
            Block("table:${rows.firstOrNull()?.size ?: 0}", rows.flatten())
        }
        is ThematicBreak -> Block("rule", emptyList())
        else -> throw UnsupportedCandidate()
    }

    private fun onlyParagraph(node: Node): Paragraph = node.children().singleOrNull() as? Paragraph ?: throw UnsupportedCandidate()

    private fun inline(node: Node): AnnotatedString = buildAnnotatedString {
        val links = TextLinkStyles(style = SpanStyle(color = linkColor, textDecoration = TextDecoration.Underline))
        fun visit(child: Node) {
            when (child) {
                is Text -> append(child.literal)
                is Code -> withStyle(SpanStyle(fontFamily = FontFamily.Monospace, background = codeColor, fontSize = 14.sp)) { append(child.literal) }
                is StrongEmphasis -> withStyle(SpanStyle(fontWeight = FontWeight.Bold)) { child.children().forEach(::visit) }
                is Emphasis -> withStyle(SpanStyle(fontStyle = FontStyle.Italic)) { child.children().forEach(::visit) }
                is SoftLineBreak, is HardLineBreak -> append('\n')
                is Link -> {
                    val url = child.destination
                    val uri = runCatching { java.net.URI(url) }.getOrNull()
                    if (uri?.scheme?.lowercase() !in listOf("http", "https") || uri?.host.isNullOrBlank()) throw UnsupportedCandidate()
                    withLink(LinkAnnotation.Url(url, links)) { child.children().forEach(::visit) }
                }
                else -> throw UnsupportedCandidate()
            }
        }
        node.children().forEach(::visit)
    }

    private fun Node.children(): Sequence<Node> = generateSequence(firstChild) { it.next }
    private class UnsupportedCandidate : RuntimeException()
}
