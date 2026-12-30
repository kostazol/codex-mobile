package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class ConversationReadProblemsTest {
    @Test fun onlyAnUnconfirmedAgentGetsALastContactLabelAndFailuresNameTheirOwnSource() {
        val page = ActivityPage(1, "chat", "turn", "running", emptyList(), revision = "a", observedAt = 1000)
        val sync = ActivityObservation().confirmActivity(page, false, 3000, 0)
        val state = ScreenState(selectedId = "chat", activity = page, activitySync = sync)
        val failed = state.copy(activityError = FAILURE_DNS, queueError = FAILURE_DNS)
        val outage = failed.conversationProblemsUi()
        assertEquals(R.string.sync_dns, outage.problemTitle())
        assertEquals(3000L, outage.activityConfirmedAt)
        assertEquals(listOf(FAILURE_DNS), outage.messages)
        assertNull(failed.copy(selectedId = "another").conversationProblemsUi().activityConfirmedAt)
        val queue = state.copy(activityCurrent = true, queueError = "Unavailable").conversationProblemsUi()
        assertEquals(R.string.sync_queue, queue.problemTitle())
        assertNull(queue.activityConfirmedAt)
        assertEquals(R.string.sync_history, state.copy(historyError = "Unavailable").conversationProblemsUi().problemTitle())
        assertEquals(R.string.sync_activity, state.copy(activityError = "Unavailable").conversationProblemsUi().problemTitle())
        assertEquals(R.string.sync_save, state.copy(historyError = "Could not save local state.").conversationProblemsUi().problemTitle())
        assertEquals(R.string.sync_tls, state.copy(activityError = FAILURE_TLS).conversationProblemsUi().problemTitle())
        assertEquals(R.string.sync_timeout, state.copy(activityError = FAILURE_TIMEOUT).conversationProblemsUi().problemTitle())
    }

    @Test fun obsoleteEarlierPageFailuresDoNotLeaveAnUnretryableProblem() {
        val history = HistoryPage(1, "chat", emptyList(), nextCursor = "older", revision = "h", observedAt = 1)
        val state = ScreenState(selectedId = "chat", history = history, olderError = "Earlier page failed")
        assertEquals(listOf(ConversationReadArea.Older), conversationReadFailures(state).map { it.area })
        assertTrue(state.conversationProblemsUi().earlierOnly)
        assertFalse(state.copy(activityError = "Offline").conversationProblemsUi().earlierOnly)
        assertFalse(state.copy(history = history.copy(nextCursor = null)).conversationProblemsUi().earlierOnly)
        assertTrue(conversationReadFailures(state.copy(history = history.copy(nextCursor = null))).isEmpty())
    }
    @Test fun oneVisibleCauseRetainsAllReadTargetsAndPartialRecoveryKeepsOnlyCurrentFailures() {
        val state = ScreenState(selectedId = "chat", historyError = "Network unavailable", activityError = " Network  unavailable ",
            queueError = "Network unavailable", composerError = "Network unavailable", composerErrorIsLoad = true)
        val failures = conversationReadFailures(state)
        assertEquals(4, failures.size)
        assertEquals(listOf("Network unavailable"), conversationProblemMessages(failures))
        val partial = state.copy(historyError = null, activityError = null, composerError = null, composerErrorIsLoad = false)
        assertEquals(listOf(ConversationReadArea.Queue), conversationReadFailures(partial).map { it.area })
        assertTrue(conversationReadFailures(partial.copy(queueError = null)).isEmpty())
    }
    @Test fun onlyTransientBackgroundFailuresWithAvailableHistoryReceiveGrace() {
        val history = HistoryPage(1, "chat", emptyList(), nextCursor = "older", revision = "h", observedAt = 1)
        val transient = ApiFailure(503, "Connection unavailable", retryable = true)
        assertTrue(transient.isTransientReadFailure())
        assertFalse(ApiFailure(503, "Connection requires intervention").isTransientReadFailure())
        val state = ScreenState(selectedId = "chat", history = history, historyError = transient.message,
            backgroundReadErrors = mapOf(ConversationReadArea.History to transient.message))
        assertTrue(state.conversationProblemsUi().backgroundRetryOnly)
        assertFalse(state.copy(history = null).conversationProblemsUi().backgroundRetryOnly)
        assertFalse(state.copy(historyError = "Certificate rejected").conversationProblemsUi().backgroundRetryOnly)
        assertFalse(state.copy(olderError = transient.message).conversationProblemsUi().backgroundRetryOnly)
    }
    @Test fun collapsedBodiesAndTheirMediaAreNotRecoveryTargets() {
        val group = HistoryGroup("group", "work:turn:group", "actions", 1, categories = listOf("commands"))
        val outline = TimelinePage(1, "chat", "turn", listOf(TimelineEvent("descriptor", "group", group = group)), revision = "r", observedAt = 1, grouped = true)
        val body = outline.copy(events = listOf(TimelineEvent("message", "message", message = Message("message", "assistant", "Image"))), groupId = group.id)
        val media = MessageMediaTarget("chat", "turn", "message", "image")
        val state = ScreenState(selectedId = "chat", session = Session(1, "s", "a", Capabilities(timeline = true), "d", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE),
            history = HistoryPage(1, "chat", listOf(Turn("turn", "inProgress", messages = emptyList())), revision = "h", observedAt = 1),
            timelines = mapOf("turn" to TimelineWindow(page = outline)), historyGroups = mapOf(group.id to TimelineWindow(page = body, error = "Group unavailable")),
            messageMedia = mapOf(media to MessageMediaState(error = "Image unavailable")))
        assertTrue(conversationReadFailures(state).isEmpty())
        val opened = conversationReadFailures(state, setOf(group.key))
        assertEquals(setOf(ConversationReadArea.Group, ConversationReadArea.Media), opened.map { it.area }.toSet())
        assertEquals(group, opened.single { it.group != null }.group)
        assertTrue(conversationReadFailures(state.copy(historyPosition = HistoryPosition(expandedWork = listOf(group.key))), emptySet()).isEmpty())
    }
}
