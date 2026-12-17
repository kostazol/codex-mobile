package dev.codex.mobile

import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.Surface
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import kotlinx.coroutines.Dispatchers
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class MarkdownFilePreviewScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun genericMarkdownAttachmentSupportsReadingSearchAndSource() {
        val filler = (1..18).map { "Справочный абзац $it." }
        val text = (listOf("# Краткий отчёт", "Первая **Проверка**.") + filler +
            listOf("## Результаты", "Вторая ПРОВЕРКА.", "Третья проверка.")).joinToString("\n\n")
        showFile(text.encodeToByteArray(), MobileExecution(computation = Dispatchers.Main.immediate))

        compose.waitUntil(5000) { compose.onAllNodesWithText("Краткий отчёт").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("markdown-file-body").assertIsDisplayed()
        compose.onNodeWithText("Краткий отчёт").assertIsDisplayed()
        compose.onNodeWithText("Первая Проверка.").assertIsDisplayed()
        compose.onNodeWithTag("message-media-open").assertIsDisplayed().assertIsEnabled()

        compose.onNodeWithTag("markdown-file-source-mode").assertIsEnabled().performClick()
        compose.onNodeWithText("# Краткий отчёт", substring = true).assertIsDisplayed()
        compose.onNodeWithText("**Проверка**", substring = true).assertIsDisplayed()
        compose.onNodeWithTag("markdown-file-preview-mode").assertIsEnabled().performClick()
        compose.onNodeWithText("# Краткий отчёт", substring = true).assertDoesNotExist()
        compose.onNodeWithText("Краткий отчёт").assertIsDisplayed()

        val resultsHeadingTag = "markdown-file-heading-${2 + filler.size}"
        compose.onNodeWithText("Результаты").assertIsNotDisplayed()
        compose.onNodeWithTag("markdown-file-outline").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag(resultsHeadingTag).assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag(resultsHeadingTag).assertDoesNotExist()
        compose.onNodeWithText("Результаты").assertIsDisplayed()

        compose.onNodeWithTag("markdown-file-search").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("markdown-file-query").assertIsDisplayed().assertIsEnabled().performTextReplacement("пРоВеРкА")
        compose.onNodeWithTag("markdown-file-match-count").assertTextEquals("1 / 3")
        compose.onNodeWithText("Первая Проверка.").assertIsDisplayed()
        compose.onNodeWithTag("markdown-file-next").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("markdown-file-match-count").assertTextEquals("2 / 3")
        compose.onNodeWithText("Вторая ПРОВЕРКА.").assertIsDisplayed()
        compose.onNodeWithTag("markdown-file-previous").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("markdown-file-match-count").assertTextEquals("1 / 3")
        compose.onNodeWithText("Первая Проверка.").assertIsDisplayed()

        compose.onNodeWithTag("markdown-file-source-mode").assertIsEnabled().performClick()
        compose.onNodeWithTag("markdown-file-query").performTextReplacement("**Проверка**")
        compose.onNodeWithTag("markdown-file-match-count").assertTextEquals("1 / 1")
        compose.onNodeWithTag("markdown-file-preview-mode").assertIsEnabled().performClick()
        compose.onNodeWithTag("markdown-file-match-count").assertTextEquals("0 / 0")

        compose.onNodeWithTag("message-media-close").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("message-media-preview").assertDoesNotExist()
    }

    @Test fun largeMarkdownStartsAsSourceAndFormatsOnDemand() {
        val heading = "Длинный отчёт"
        val repeatedLine = "Полный исходник содержит эту строку."
        val prefix = "# $heading\n\n$repeatedLine\n\n```text\n".encodeToByteArray()
        val row = ("Example line. ".repeat(70) + "\n").encodeToByteArray()
        val suffix = "```\n\n$repeatedLine\n".encodeToByteArray()
        val rowCount = AUTO_MARKDOWN_PREVIEW_BYTES / row.size + 1
        val bytes = ByteArray(prefix.size + rowCount * row.size + suffix.size)
        prefix.copyInto(bytes)
        repeat(rowCount) { row.copyInto(bytes, prefix.size + it * row.size) }
        suffix.copyInto(bytes, bytes.size - suffix.size)
        assertTrue("The fixture must fit the normal attachment preview transport", bytes.size <= MAX_MESSAGE_FILE_PREVIEW_BYTES)
        showFile(bytes, MobileExecution())

        val rawHeading = "# $heading"
        compose.waitUntil(15000) { compose.onAllNodesWithText(rawHeading, substring = true).fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("file-preview-truncated").assertIsDisplayed()
        compose.onNodeWithText(rawHeading, substring = true).assertIsDisplayed()
        compose.onNodeWithText(heading).assertDoesNotExist()

        compose.onNodeWithTag("markdown-file-preview-mode").assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(15000) { compose.onAllNodesWithText(heading).fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithText(heading).assertIsDisplayed()
        compose.onNodeWithText(rawHeading, substring = true).assertDoesNotExist()

        compose.onNodeWithTag("markdown-file-source-mode").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithText(rawHeading, substring = true).assertIsDisplayed()
        compose.onNodeWithText(heading).assertDoesNotExist()

        compose.onNodeWithTag("markdown-file-full-source").assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(15000) { compose.onAllNodesWithTag("file-preview-truncated").fetchSemanticsNodes().isEmpty() }
        compose.onNodeWithTag("markdown-file-search").assertIsEnabled().performClick()
        compose.onNodeWithTag("markdown-file-query").performTextReplacement(repeatedLine)
        compose.waitUntil(15000) { compose.onAllNodesWithText("1 / 2").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("markdown-file-match-count").assertTextEquals("1 / 2")
        compose.onNodeWithTag("markdown-file-preview-mode").assertIsEnabled().performClick()
        compose.onNodeWithTag("file-preview-truncated").assertIsDisplayed()
        compose.waitUntil(15000) { compose.onAllNodesWithText("1 / 1").fetchSemanticsNodes().isNotEmpty() }
    }

    @Test fun largePlainTextShowsAShortenedPreviewAndCanOpenTheOriginal() {
        val text = "Beginning of the file\n" + "Ж".repeat(MAX_PLAIN_TEXT_PREVIEW_CHARS)
        showFile(text.encodeToByteArray(), MobileExecution(), name = "report.txt", mime = "text/plain")
        compose.waitUntil(5000) { compose.onAllNodesWithTag("file-preview-truncated").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("file-preview-truncated").assertIsDisplayed()
        compose.onNodeWithTag("message-file-text").assertTextContains("Beginning of the file", substring = true)
        compose.onNodeWithTag("message-media-open").assertIsDisplayed().assertIsEnabled()
    }

    private fun showFile(bytes: ByteArray, execution: MobileExecution, name: String = "report.md", mime: String = "application/octet-stream") {
        val target = MessageMediaTarget("reference-chat", "turn", "answer", "report")
        val attachment = MessageAttachment(target.attachmentId, target.messageId, name, "file",
            mimeType = mime, canOpen = true, linkTarget = "C:/workspace/$name")
        val history = HistoryPage(1, target.threadId, listOf(Turn(target.turnId, "completed", messages = listOf(
            Message(target.messageId, "assistant", "", attachments = listOf(attachment))))),
            revision = "markdown-preview", observedAt = 1)
        val body = MessageMediaBody(bytes, mime)
        val state = mutableStateOf(ScreenState(selectedId = target.threadId, history = history, theme = "dark",
            mediaActive = true, mediaPreview = target, messageMedia = mapOf(target to MessageMediaState(body = body))))
        val actions = object : MessageMediaUiActions {
            override fun currentMessageMediaOwner() = state.value.messageMediaUiOwner()
            override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun closeMessagePreview() { state.value = state.value.copy(mediaPreview = null) }
        }
        compose.setFixtureContent {
            ChatTheme("dark") {
                Surface(Modifier.fillMaxSize()) {
                    CompositionLocalProvider(LocalMobileExecution provides execution) {
                        MessageAttachmentPreview(state.value.messageMediaUi(includePreview = true), actions)
                    }
                }
            }
        }
    }
}
