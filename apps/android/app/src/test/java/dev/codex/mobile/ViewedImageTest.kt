package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class ViewedImageTest {
    private val image = MessageAttachment("a".repeat(64), "view", "screenshot.png", "image", "image/png", true)
    private val activity = ActivityItem("view", "tool", "Viewed an image", "", "completed", image = image)
    private val page = TimelinePage(1, "chat", "turn", listOf(TimelineEvent("view", "activity", activity = activity)), revision = "v", observedAt = 1)
    private val state = ScreenState(selectedId = "chat", timelines = mapOf("turn" to TimelineWindow(page)))
    @Test fun viewedImageResolvesOnlyItsOwnThreadTurnItemAndAttachment() {
        val target = MessageMediaTarget("chat", "turn", "view", image.id)
        validateTimeline(page, "chat", "turn")
        assertEquals(image, messageAttachment(state, target))
        assertNull(messageAttachment(state, target.copy(threadId = "foreign")))
        assertNull(messageAttachment(state, target.copy(turnId = "other")))
        assertNull(messageAttachment(state, target.copy(messageId = "other")))
        assertNull(messageAttachment(state, target.copy(attachmentId = "b".repeat(64))))
    }
    @Test fun invalidActivityMediaCannotBorrowAFileOrAnotherItemsImage() {
        assertThrows(IllegalArgumentException::class.java) { validateActivityImage(activity.copy(image = image.copy(kind = "file"))) }
        assertThrows(IllegalArgumentException::class.java) { validateActivityImage(activity.copy(image = image.copy(itemId = "other"))) }
        assertThrows(IllegalArgumentException::class.java) { validateActivityImage(activity.copy(image = image.copy(linkTarget = "/outside.png"))) }
    }
    @Test fun currentActivityAndSavedSummaryRetainTheImageWithoutInventingMessages() {
        val target = MessageMediaTarget("chat", "turn", "view", image.id)
        val history = HistoryPage(1, "chat", listOf(Turn("turn", "completed", messages = emptyList(), activity = listOf(activity))), revision = "h", observedAt = 1)
        assertEquals(image, messageAttachment(ScreenState(selectedId = "chat", history = history), target))
        val live = ActivityPage(1, "chat", "turn", "running", listOf(activity), revision = "a", observedAt = 1)
        assertEquals(image, messageAttachment(ScreenState(selectedId = "chat", activity = live), target))
    }
}
