package dev.codex.mobile

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.font.FontWeight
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
}
