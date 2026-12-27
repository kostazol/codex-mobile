package dev.codex.mobile

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class SessionStatusModelTest {
    private val reply = Turn("turn", "inProgress", messages = emptyList(),
        settings = TurnSettings("actual", "high", serviceTier = "priority"))
    private val history = HistoryPage(1, "chat", listOf(reply), revision = "h", observedAt = 1)
    private val activity = ActivityPage(1, "chat", "turn", "running", emptyList(), revision = "a", observedAt = 1)
    private val options = ComposerOptions(
        models = listOf(ComposerModel("next", "Next model"), ComposerModel("actual", "Reply model")),
        selectedModel = "next", selectedEffort = "low", speed = ComposerSpeed(known = true),
        lastSavedDesktopSettings = SavedDesktopComposerSettings("saved", "medium"))
    private val state = ScreenState(selectedId = "chat", history = history, activity = activity, activityCurrent = true,
        composer = options, selectedModel = "draft", selectedEffort = "minimal")

    @Test fun currentAndCompletedRepliesUseTheirOwnModelAndEffort() {
        val expected = SessionStatusReply(true, "actual", "Reply model", "high")
        assertEquals(expected, state.sessionStatusUi().reply)
        val finished = state.copy(activity = activity.copy(phase = "idle"),
            history = history.copy(turns = listOf(reply.copy(status = "completed"))))
        assertEquals(expected.copy(active = false), finished.sessionStatusUi().reply)
        assertEquals(expected.copy(active = false, modelLabel = null), finished.copy(composer = null).sessionStatusUi().reply)
    }

    @Test fun advancingActivityWaitsForTheExactTurnWithoutBorrowingPreviousOrDraftSettings() {
        val newer = state.copy(activity = activity.copy(turnId = "new"))
        assertNull(newer.sessionStatusUi().reply)
        val previous = reply.copy(status = "completed")
        val current = reply.copy(id = "new", settings = null)
        val pending = newer.copy(history = history.copy(turns = listOf(previous, current)))
        assertEquals(SessionStatusReply(true, null, null, null), pending.sessionStatusUi().reply)
        val updated = current.copy(settings = TurnSettings("new-model", "medium"))
        val confirmed = pending.copy(history = history.copy(turns = listOf(previous, updated)))
        assertEquals(SessionStatusReply(true, "new-model", null, "medium"), confirmed.sessionStatusUi().reply)
    }

    @Test fun staleConflictingOrUnrelatedHistoryCannotIdentifyAReply() {
        assertNull(state.copy(retainedHistory = true).sessionStatusUi().reply)
        assertNull(state.copy(historyError = "Offline").sessionStatusUi().reply)
        assertNull(state.copy(history = history.copy(threadId = "other")).sessionStatusUi().reply)
        assertNull(state.copy(activity = activity.copy(threadId = "other")).sessionStatusUi().reply)
        assertNull(state.copy(activity = activity.copy(phase = "idle")).sessionStatusUi().reply)
        for (status in listOf("failed", "interrupted", "completed")) {
            assertNull(state.copy(history = history.copy(turns = listOf(reply.copy(status = status)))).sessionStatusUi().reply)
        }
    }

    @Test fun chatSpeedUsesOnlyConfirmedComposerSpeedIndependentlyOfTheTurnTier() {
        assertEquals("default", state.sessionStatusUi().speedTier)
        assertNull(state.copy(composer = options.copy(speed = ComposerSpeed(false, "priority"))).sessionStatusUi().speedTier)
        assertNull(state.copy(composer = options.copy(speed = ComposerSpeed(true, "unknown-tier"))).sessionStatusUi().speedTier)
        assertNull(state.copy(composer = options.copy(queueOnly = true)).sessionStatusUi().speedTier)
        assertNull(state.copy(settingsBusy = true).sessionStatusUi().speedTier)
        assertNull(state.copy(composerErrorIsLoad = true).sessionStatusUi().speedTier)
        assertNull(state.copy(composer = null).sessionStatusUi().speedTier)
        val fast = options.copy(speed = ComposerSpeed(true, "fast"))
        assertEquals("priority", state.copy(history = null, composer = fast).sessionStatusUi().speedTier)
    }
}
