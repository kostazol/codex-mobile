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

    @Test fun durationRequiresMatchingCurrentTurnAndUsesElapsedTimeInsteadOfPhoneClock() {
        val turn = Turn("turn", "inProgress", startedAt = 500, messages = emptyList())
        val history = HistoryPage(1, "selected", listOf(turn), revision = "h", observedAt = 1900)
        val page = state().activity!!
        val first = ActivityObservation().confirmActivity(page, false, 9_000_000L, 10_000_000L)
        val next = ActivityObservation(page = page, sync = first).confirmActivity(page, true, 1_000L, 2_010_000_000L)
        val live = state().copy(history = history, activitySync = next)
        assertEquals(3500L, live.activityProgressUi().timing?.elapsedMs)
        assertNull(live.activityProgressUi().timing?.progressAt)
        for (invalid in listOf(turn.copy(id = "prior"), turn.copy(status = "completed"),
            turn.copy(startedAt = null), turn.copy(startedAt = 5000))) {
            assertNull(live.copy(history = history.copy(turns = listOf(invalid))).activityProgressUi().timing)
        }
        assertNull(live.copy(retainedHistory = true).activityProgressUi().timing)
        assertNull(live.copy(activity = page.copy(phase = "idle")).activityProgressUi().timing)
        assertNull(live.copy(activitySync = next.copy(threadId = "other")).activityProgressUi().timing)
        assertNull(live.copy(activitySync = next.copy(turnId = "prior")).activityProgressUi().timing)
        val restored = ActivityObservation(page = page).confirmActivity(page, true, 20_000L, 1_000_000L)
        assertEquals(20_000L, restored.confirmedAt)
        assertNull("Persisted observations cannot establish elapsed time across restarts", restored.sourceAt)
    }

    @Test fun failedStatusReadPreservesLastPhaseWithoutMakingItCurrentOrClaimingCompletion() {
        val idle = Chat("selected", "Chat", 500, "idle")
        val catalog = ChatPage(1, emptyList(), listOf(idle), revision = "c", observedAt = 500, activityCoverage = "observed")
        for (phase in listOf("running", "waiting")) {
            val saved = state(phase, current = false).copy(activityError = FAILURE_OFFLINE, catalog = catalog, catalogCurrent = true)
            val status = saved.activityProgressUi()
            assertEquals("idle", status.phase)
            assertEquals(phase, status.lastKnownPhase)
            assertEquals(phase, saved.copy(catalogCurrent = false).activityProgressUi().lastKnownPhase)
            assertFalse(status.activityCurrent)
            assertNull(status.timing)
            val other = saved.copy(selectedId = "other").activityProgressUi()
            assertNull(other.lastKnownPhase)
            assertNull(other.phase)
        }
    }

    @Test fun anUnchangedOutlineAndAUserPromptAreNotNewAgentSteps() {
        val page = state().activity!!
        val sync = ActivityObservation().confirmActivity(page, false, 3000, 0)
        val agent = TimelineEvent("step", "activity", activity = ActivityItem("step", "tool", "Test", "", "running"))
        val outline = TimelinePage(1, "selected", "turn", listOf(agent), revision = "r", observedAt = 1500)
        val current = TimelineWindow(outline, outline, current = true)
        fun seen(window: TimelineWindow) = state().copy(activitySync = sync, timelines = mapOf("turn" to window)).activeTiming()?.progressAt
        assertEquals(1500L, seen(current.admitLatest(outline.copy(observedAt = 1999), followLatest = true)))
        assertNull(seen(current.copy(current = false)))
        assertNull(seen(current.copy(page = outline.copy(threadId = "other"))))
        val user = TimelineEvent("prompt", "message", message = Message("prompt", "user", "Request"))
        assertNull(seen(current.copy(page = outline.copy(events = listOf(user)))))
    }
}
