package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class MarkdownFileDocumentTest {
    @Test fun recognizesAuthenticatedMarkdownWithGenericMimeAndRefusesBinaryOrOversizedPreviews() {
        val attachment = MessageAttachment("report", "answer", "report.MARKDOWN", "file", canOpen = true)
        val body = MessageMediaBody("# Заголовок".encodeToByteArray(), "application/octet-stream")
        assertTrue(attachment.isMarkdownFile(body))
        assertFalse(attachment.copy(canOpen = false).isMarkdownFile(body))
        assertFalse(attachment.copy(name = "report.txt").isMarkdownFile(body))
        assertTrue(attachment.copy(name = "report").isMarkdownFile(body.copy(mimeType = "text/markdown; charset=utf-8")))
        assertNull(markdownFileDocument(byteArrayOf(0xc3.toByte(), 0x28)))
        assertNull(markdownFileDocument(byteArrayOf(0)))
        assertNull(markdownFileDocument(ByteArray(MAX_MARKDOWN_FILE_BYTES + 1)))
        val longLine = requireNotNull(markdownFileDocument(("x".repeat(2046) + "Проверка" + "x".repeat(2048)).encodeToByteArray()))
        assertNull(longLine.blocks)
        val match = markdownFileMatches(longLine, sourceMode = true, query = "проверка").single()
        assertEquals(2046..2047, match.range)
        assertEquals(MarkdownFileMatch(1, 0, 0..5), match.continuation.single())
    }

    @Test fun indexesVisibleTextSourceTableCodeAndOutlineInDocumentOrder() {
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
        assertEquals(listOf(MarkdownFileHeading(0, 1, "Проверка"), MarkdownFileHeading(4, 2, "Итог")), document.headings)
        val rendered = markdownFileMatches(document, sourceMode = false, query = "пРоВеРкА")
        assertEquals(listOf(0, 1, 2, 3), rendered.map { it.row })
        assertEquals(3, rendered[2].slot)
        assertEquals(3, markdownFileMatches(document, sourceMode = true, query = "пРоВеРкА").size)
        assertEquals(4, markdownFileMatches(document, sourceMode = true, query = "**").size)
        assertTrue(markdownFileMatches(document, sourceMode = false, query = "**").isEmpty())
    }
}
