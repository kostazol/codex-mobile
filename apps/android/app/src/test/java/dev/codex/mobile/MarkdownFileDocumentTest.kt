package dev.codex.mobile

import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

class MarkdownFileDocumentTest {
    @Test fun recognizesAuthenticatedMarkdownWithGenericMimeAndRefusesBinaryOrOversizedPreviews() = runBlocking {
        val attachment = MessageAttachment("report", "answer", "report.MARKDOWN", "file", canOpen = true)
        val body = MessageMediaBody("# Заголовок".encodeToByteArray(), "application/octet-stream")
        assertTrue(attachment.isMarkdownFile(body))
        assertFalse(attachment.copy(canOpen = false).isMarkdownFile(body))
        assertFalse(attachment.copy(name = "report.txt").isMarkdownFile(body))
        assertTrue(attachment.copy(name = "report").isMarkdownFile(body.copy(mimeType = "text/markdown; charset=utf-8")))
        assertNull(markdownFileDocument(byteArrayOf(0xc3.toByte(), 0x28)))
        assertNull(markdownFileDocument(byteArrayOf(0)))
        assertNull(markdownFileDocument(ByteArray(MAX_MESSAGE_FILE_PREVIEW_BYTES + 1)))
        val longLine = requireNotNull(markdownFileDocument(("x".repeat(2046) + "Проверка" + "x".repeat(2048)).encodeToByteArray()))
        assertNull(longLine.render())
        val search = MarkdownFileSearch.source(longLine, "проверка")
        assertEquals(1, search.matchCount)
        assertEquals(0, search.rowAt(0))
        assertEquals(MarkdownTextSearch(listOf(2046..2047), 2046..2047), search.matches(0, 0)?.matches(0))
        assertEquals(MarkdownTextSearch(listOf(0..5), null), search.matches(1, 0)?.matches(0))

        val splitLines = requireNotNull(markdownFileDocument(("prefix\n".repeat(24) + "Continuation").encodeToByteArray()))
        val crossing = MarkdownFileSearch.source(splitLines, "\ncontinuation")
        assertEquals(1, crossing.matchCount)
        assertEquals(1, crossing.rowAt(0))
        assertNull(crossing.matches(0, 0))
        assertEquals(MarkdownTextSearch(listOf(0..11), 0..11), crossing.matches(1, 0)?.matches(0))
    }

    @Test fun indexesVisibleTextSourceTableCodeAndOutlineInDocumentOrder() = runBlocking {
        val source = listOf(
            "# **Проверка**",
            "",
            "Первая **про**верка.",
            "",
            "| Название | Результат |",
            "| --- | --- |",
            "| Строка | ПРОВЕРКА |",
            "",
            "```text",
            "проверка",
            "```",
            "",
            "## Итог",
        ).joinToString("\r\n")
        val document = requireNotNull(markdownFileDocument(source.encodeToByteArray()))
        assertEquals(source, document.source)
        val rendering = requireNotNull(document.render())
        assertEquals(listOf(MarkdownFileHeading(0, 1, "Проверка"), MarkdownFileHeading(4, 2, "Итог")), rendering.headings)
        val rendered = MarkdownFileSearch.rendered(rendering, "пРоВеРкА")
        assertEquals(listOf(0, 1, 2, 3), (0 until rendered.matchCount).map(rendered::rowAt))
        assertEquals(0..7, rendered.matches(2, 2)?.matches(3)?.active)
        assertEquals(3, MarkdownFileSearch.source(document, "пРоВеРкА").matchCount)
        assertEquals(4, MarkdownFileSearch.source(document, "**").matchCount)
        assertEquals(0, MarkdownFileSearch.rendered(rendering, "**").matchCount)
    }

    @Test fun largeSourceIndexesAllMatchesAndChoosesTheInitialModeByByteSize() = runBlocking {
        val atThreshold = requireNotNull(markdownFileDocument(ByteArray(AUTO_MARKDOWN_PREVIEW_BYTES) { 'x'.code.toByte() }))
        assertTrue(atThreshold.formatOnOpen)
        val document = requireNotNull(markdownFileDocument(ByteArray(MAX_MESSAGE_FILE_PREVIEW_BYTES) { 'x'.code.toByte() }, fullSource = true))
        assertFalse(document.formatOnOpen)
        assertFalse(document.canCopySource)
        val search = MarkdownFileSearch.source(document, "X")
        assertEquals(MAX_MESSAGE_FILE_PREVIEW_BYTES, search.matchCount)
        val lastIndex = search.matchCount - 1
        val lastRow = requireNotNull(search.rowAt(lastIndex))
        assertEquals(document.sourceRows.lastIndex, lastRow)
        val ranges = requireNotNull(search.matches(lastRow, lastIndex)?.matches(0))
        assertEquals(document.sourceRows[lastRow].text.length, ranges.ranges.size)
        val lastChar = document.sourceRows[lastRow].text.lastIndex
        assertEquals(lastChar..lastChar, ranges.active)
    }

    @Test fun textPreviewUsesUtf16UnitsAndDoesNotSplitEmoji() {
        val limit = MAX_PLAIN_TEXT_PREVIEW_CHARS
        val prefix = "Ж".repeat(limit - 2)
        val exact = "$prefix😀"
        assertEquals(AttachmentTextExcerpt(exact, truncated = false), ("\uFEFF" + exact).encodeToByteArray().previewUtf8Text(limit))
        assertEquals(AttachmentTextExcerpt(exact, truncated = true), (exact + "a").encodeToByteArray().previewUtf8Text(limit))
        assertEquals(AttachmentTextExcerpt(prefix + "a", truncated = true), (prefix + "a😀").encodeToByteArray().previewUtf8Text(limit))
    }

    @Test fun markdownPreviewAndFullSourceHaveIndependentSearchBoundaries() = runBlocking {
        val exact = ("paragraph\n\n".repeat(12_000)).take(MAX_MARKDOWN_PREVIEW_CHARS)
        assertFalse(requireNotNull(markdownFileDocument(exact.encodeToByteArray())).truncated)
        val suffix = "\n\nMatch only in full source"
        val bytes = (exact + suffix).encodeToByteArray()
        val preview = requireNotNull(markdownFileDocument(bytes))
        assertTrue(preview.truncated)
        assertEquals(exact, preview.source)
        assertFalse(preview.canCopySource)
        assertEquals(0, MarkdownFileSearch.source(preview, suffix.trim()).matchCount)

        val full = requireNotNull(markdownFileDocument(bytes, fullSource = true))
        assertFalse(full.truncated)
        assertTrue(full.canCopySource)
        assertEquals(1, MarkdownFileSearch.source(full, suffix.trim()).matchCount)
    }
}
