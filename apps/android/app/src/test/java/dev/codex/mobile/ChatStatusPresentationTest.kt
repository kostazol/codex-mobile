package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class ChatStatusPresentationTest {
    private val longTitle = "Почему-то не открываются картинки и документы в сообщениях, разберись с причиной и исправь отображение ".repeat(3)
    private fun state(phase: String = "running", current: Boolean = true, activityId: String = "selected") = ScreenState(
        selectedId = "selected", activityCurrent = current,
        activity = ActivityPage(1, activityId, "turn", phase, emptyList(), revision = "live", observedAt = 2000))

    @Test fun selectedLongAndShortNamesUseTheCurrentActivityInsteadOfAnIdleCatalogRow() {
        for (title in listOf(longTitle, "Короткий чат")) {
            val chat = Chat("selected", title, 1000, "idle", project = "Synthetic project")
            val displayed = displayChatSummary(state(), chat)
            assertEquals("running", displayed.phase); assertEquals(chat.copy(phase = "running"), displayed)
        }
    }
    @Test fun aCurrentIdleOrWaitingActivityReplacesAStaleRunningCatalogPhase() {
        val chat = Chat("selected", longTitle, 1000, "running")
        assertEquals("idle", displayChatSummary(state("idle"), chat).phase)
        assertEquals("waiting", displayChatSummary(state("waiting"), chat).phase)
    }
    @Test fun cachedOrAnotherChatsActivityCannotCreateCurrentActivityForThisRow() {
        val chat = Chat("selected", longTitle, 1000, "idle")
        assertEquals(chat, displayChatSummary(state(current = false), chat))
        assertEquals(chat, displayChatSummary(state(activityId = "retired"), chat))
        val other = chat.copy(id = "other")
        assertEquals(other, displayChatSummary(state(), other))
    }
}
