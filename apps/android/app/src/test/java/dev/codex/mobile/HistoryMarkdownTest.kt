package dev.codex.mobile

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.font.FontWeight
import java.lang.management.ManagementFactory
import org.junit.Assert.*
import org.junit.Test

class HistoryMarkdownTest {
    private fun parse(text: String) = inlineMarkdown(text, Color.DarkGray, Color.White)
    @Test fun importedLinkAndSpaceEntityRenderAsReadableText() {
        val text = parse("Review [https://example.com/mobile](https://example.com/mobile)&#x20;and PWA.")
        assertEquals("Review https://example.com/mobile and PWA.", text.text)
        assertEquals("https://example.com/mobile", (text.getLinkAnnotations(0, text.length).single().item as LinkAnnotation.Url).url)
    }
    @Test fun entitiesDecodeOnceOutsideLiteralCodeAndInLinkDestinations() {
        val text = parse("&lt;b&gt; &#32; &#x1F600; &nbsp; &amp;lt; `&#x20;` [A &amp; B](https://example.com/?a=1&amp;b=2)")
        assertEquals("<b>   😀 \u00a0 &lt; &#x20; A & B", text.text)
        assertEquals("https://example.com/?a=1&b=2", (text.getLinkAnnotations(0, text.length).single().item as LinkAnnotation.Url).url)
        assertEquals("&#xno; &unknown; � �", parse("&#xno; &unknown; &#0; &#xD800;").text)
    }
    @Test fun nestedLabelPreservesEmphasisAndExactDestination() {
        val text = parse("[Release **notes**](https://example.com/release_(test))")
        assertEquals("Release notes", text.text)
        assertEquals("https://example.com/release_(test)", (text.getLinkAnnotations(0, text.length).single().item as LinkAnnotation.Url).url)
        assertTrue(text.spanStyles.any { it.item.fontWeight == FontWeight.Bold && text.text.substring(it.start, it.end) == "notes" })
    }
    @Test fun literalEscapesCodeAndUnsupportedSchemesStayUnlinked() {
        val text = parse("\\*literal\\* `https://example.com` [local](file:///private) [script](javascript:alert(1)) snake_case")
        assertTrue(text.getLinkAnnotations(0, text.length).isEmpty())
        assertEquals("*literal* https://example.com [local](file:///private) [script](javascript:alert(1)) snake_case", text.text)
    }
    @Test fun sentencePunctuationIsNotPartOfPlainUrl() {
        val text = parse("Read (https://example.com/doc_(v2)).")
        assertEquals("Read (https://example.com/doc_(v2)).", text.text)
        assertEquals("https://example.com/doc_(v2)", (text.getLinkAnnotations(0, text.length).single().item as LinkAnnotation.Url).url)
    }
    @Test fun onlyServerDescribedFileDestinationsBecomeNativeActions() {
        val target = "C:/workspace/My Report.md:12"
        var clicked = false
        val text = inlineMarkdown("[Report](<$target>) [Unknown](C:/private/file.txt)", Color.DarkGray, Color.White,
            fileLinks = mapOf(target to { clicked = true }))
        assertEquals("Report [Unknown](C:/private/file.txt)", text.text)
        val link = text.getLinkAnnotations(0, text.length).single().item
        assertTrue(link is LinkAnnotation.Clickable)
        link.linkInteractionListener!!.onClick(link)
        assertTrue(clicked)
    }

    @Test fun recognizesExactDesktopControlsAndRejectsLookalikes() {
        val id = "019a0000-0000-7000-8000-000000000001"
        val completed = """::browser-complete{title="Checked \"settings\""}"""
        assertEquals(HistoryDesktopMarkup.BrowserCompleted("Checked \"settings\""), historyDesktopMarkup(completed))
        assertEquals(HistoryDesktopMarkup.CreatedThread(id), historyDesktopMarkup("  ::created-thread{threadId=\"$id\"}\t"))
        listOf("    $completed", "`$completed`", "Prefix $completed", "$completed suffix",
            """::browser-complete{title="Done" other="ignored"}""",
            """::browser-complete{title="Bad\nline"}""",
            """::browser-complete{title="Bad\xescape"}""",
            """::created-thread{threadId="https://example.com"}""").forEach { assertNull(it, historyDesktopMarkup(it)) }
    }

    @Test fun onlyCanonicalThreadLinksUseTheNativeNavigationAction() {
        val id = "019a0000-0000-7000-8000-000000000001"
        val valid = "[Created chat](codex://threads/$id)"
        val wake = "[Wake](codex://threads/wake/$id)"
        val query = "[Query](codex://threads/$id?extra=true)"
        val literal = "[Example](codex://threads/$id)"
        var target: String? = null
        val text = inlineMarkdown("$valid $wake $query `$literal`", Color.DarkGray, Color.White,
            openThread = { target = it })
        assertEquals("Created chat $wake $query $literal", text.text)
        val link = text.getLinkAnnotations(0, text.length).single().item
        assertTrue(link is LinkAnnotation.Clickable)
        link.linkInteractionListener!!.onClick(link)
        assertEquals(id, target)
        assertEquals(valid, parse(valid).text)
    }

    @Test fun oldBridgeVisualizationShapeRetainsNoPathInThePresentationModel() {
        val start = "\uE200visualize\uE202"
        val end = "\uE201"
        val marker = start + """{"path":"C:/example/other-thread/design.html","title":"Illustration"}""" + end
        assertSame(HistoryDesktopMarkup.UnavailableVisualization, historyDesktopMarkup(marker))
        listOf("    $marker", "`$marker`", "Prefix $marker", "$marker suffix", marker.dropLast(1),
            start + """{"path":17}""" + end, start + """{"title":"Illustration"}""" + end,
            start + """{"path":"${"x".repeat(4097)}"}""" + end).forEach { assertNull(historyDesktopMarkup(it)) }
    }

    @Test fun imageMarkdownUsesAltTextAndTheExistingFileAction() {
        val target = "/C:/example/phone preview.png"
        var opened = false
        val text = inlineMarkdown("![Phone preview](<$target>) ![Unlinked](C:/outside.png)", Color.DarkGray, Color.White,
            fileLinks = mapOf(target to { opened = true }))
        assertEquals("Phone preview ![Unlinked](C:/outside.png)", text.text)
        val link = text.getLinkAnnotations(0, text.length).single().item
        assertTrue(link is LinkAnnotation.Clickable)
        link.linkInteractionListener!!.onClick(link)
        assertTrue(opened)
    }

    @Test fun unbackedAssistantLocalImageUsesInertAltText() {
        val local = "![**Phone preview**](</C:/outside/phone preview.png>)"
        val otherScheme = "![Private](file:///outside/phone.png)"
        val text = inlineMarkdown("$local $otherScheme `$local`", Color.DarkGray, Color.White, localImageAltText = true)
        assertEquals("Phone preview $otherScheme $local", text.text)
        assertTrue(text.getLinkAnnotations(0, text.length).isEmpty())
        assertEquals(local, parse(local).text)
    }

    @Test fun escapedTablePipesKeepCellBoundariesAndLiteralCode() {
        val source = """
            | Left \| right | `code\|value` |
            | --- | --- |
            | **bold\|text** | \|edge\| |
            | \\ | tail\\\|end |
        """.trimIndent()
        val table = markdownBlocks(source).single() as MarkdownBlock.Table
        assertEquals(2, table.columns)
        assertEquals(listOf(2, 2, 2), table.rows.map { it.size })
        assertEquals(listOf(listOf("Left | right", "code|value"), listOf("bold|text", "|edge|"),
            listOf("\\", "tail\\|end")), table.rows.map { row -> row.map { parse(it).text } })
        assertEquals("outside | cell", parse("outside \\| cell").text)
        assertTrue(markdownBlocks("one \\| cell\n---").none { it is MarkdownBlock.Table })
        val emptyCell = markdownBlocks("|| Last |\n| --- | --- |\n| value | final |").single() as MarkdownBlock.Table
        assertEquals(listOf("", "Last"), emptyCell.rows.first())
        assertEquals(2, emptyCell.columns)
    }

    @Test fun commonMarkCandidateParsesSafeOrdinaryBlocksAndTablesButLeavesNativeActionsToTheExistingRenderer() {
        val source = """
            # Report

            A **strong** [link](https://example.com/release) and `literal`.

            | Task | Result |
            | --- | --- |
            | A \| B | `x\|y` |

            - first
            - second

            > A quoted note.

            ```text
            print(value)
            ```
        """.trimIndent()
        with(CommonMarkHistoryCandidate) {
            val parsed = requireNotNull(candidate(source))
            assertEquals(existing(source).visible(), parsed.visible())
            val line = parsed.first { it.kind == "paragraph" }.texts.single()
            assertTrue(line.spanStyles.any { it.item.fontWeight == FontWeight.Bold })
            assertEquals("https://example.com/release", (line.getLinkAnnotations(0, line.length).single().item as LinkAnnotation.Url).url)
            val native = "::created-thread{threadId=\"019a0000-0000-7000-8000-000000000001\"}"
            assertNull(candidate(native))
            assertTrue(markdownBlocks(native, renderDesktopMarkup = true).single() is MarkdownBlock.Desktop)
            assertNull(candidate("[script](javascript:alert(1))"))
            assertNull(candidate("[PC report](<C:/private/report.md>)"))
            assertNull(candidate("![image](https://example.com/image.png)"))
        }
    }

    @Test fun comparesMarkdownParserCostOnTheSameLongResponseWithoutTimingThresholds() {
        val response = buildString {
            repeat(120) { index ->
                append("# Step ${index + 1}\n\n**Result** of the documented [check](https://example.com/check/$index) and `value`.\n\n")
                append("| Stage | Summary |\n| --- | --- |\n| Input \\| data | **OK** |\n| Output | Notes $index |\n\n")
                append("- inspect the record\n- compare the output\n\n```text\nresult=$index\n```\n\n")
            }
        }
        val bean = ManagementFactory.getThreadMXBean() as? com.sun.management.ThreadMXBean
        val allocationAvailable = bean?.isThreadAllocatedMemorySupported == true && bean?.isThreadAllocatedMemoryEnabled == true
        fun allocated(): Long? = if (allocationAvailable) bean?.getThreadAllocatedBytes(Thread.currentThread().id)?.takeIf { it >= 0 } else null
        data class Sample(val nanos: Long, val bytes: Long?)
        with(CommonMarkHistoryCandidate) {
            val expected = existing(response).visible()
            assertEquals(expected, requireNotNull(candidate(response)).visible())
            fun measure(parseResponse: (String) -> List<CommonMarkHistoryCandidate.Block>): Sample {
                val beforeBytes = allocated()
                val start = System.nanoTime()
                val parsed = parseResponse(response)
                val elapsed = System.nanoTime() - start
                val afterBytes = allocated()
                assertEquals(expected, parsed.visible())
                return Sample(elapsed, if (beforeBytes != null && afterBytes != null) afterBytes - beforeBytes else null)
            }
            val legacy = mutableListOf<Sample>()
            val common = mutableListOf<Sample>()
            // Alternating paired order avoids attributing all JIT warmup to one parser.
            repeat(3) { existing(response); requireNotNull(candidate(response)) }
            repeat(7) { index ->
                if (index % 2 == 0) {
                    legacy += measure(::existing); common += measure { requireNotNull(candidate(it)) }
                } else {
                    common += measure { requireNotNull(candidate(it)) }; legacy += measure(::existing)
                }
            }
            fun report(samples: List<Sample>): String = "medianNs=${samples.map { it.nanos }.sorted()[samples.size / 2]} " +
                "medianAllocatedBytes=${samples.mapNotNull { it.bytes }.sorted().let { it.getOrNull(it.size / 2) } ?: "unavailable"} " +
                "ns=${samples.map { it.nanos }} allocatedBytes=${samples.map { it.bytes }}"
            println("MARKDOWN_PARSER_COMPARISON chars=${response.length} blocks=${expected.size} warmup=3 pairs=7 existing ${report(legacy)} commonmark ${report(common)}")
        }
    }
}
