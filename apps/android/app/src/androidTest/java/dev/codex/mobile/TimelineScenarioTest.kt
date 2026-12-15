package dev.codex.mobile

import android.icu.text.ListFormatter
import android.os.Bundle
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class TimelineScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private lateinit var controller: MobileController
    private fun waitForPage() {
        try { compose.waitUntil(15000) { controller.state.value.timelines["chat-01-turn-35"]?.let { it.current && it.page?.grouped == true } == true } }
        catch (error: Throwable) {
            val state = controller.state.value
            val stored = kotlinx.coroutines.runBlocking { EncryptedStore(compose.activity).load() }
            InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply {
                putString("timelineInitialState", "ready=${state.ready} selected=${state.selectedId} stored=${stored.selectedId} session=${state.session != null} history=${state.history?.threadId} timelines=${state.timelines.keys} freshness=${state.freshness} historyError=${state.historyError}")
            })
            throw error
        }
    }
    private fun visibleRows() = controller.state.value.let { state ->
        conversationRows(state, state.historyPosition.expandedWork.toSet())
    }
    private fun rowAtBottom(eventId: String) {
        val index = compose.runOnIdle { visibleRows().asReversed().indexOfFirst { it.event?.id == eventId } }
        assertTrue("Source event must be loaded: $eventId", index >= 0)
        compose.onNodeWithTag("history-list").performScrollToIndex(index)
    }
    private fun openCommandGroup(turnId: String, itemId: String) {
        val key = "work:$turnId:$itemId"
        fun descriptor(reading: ScreenState) = reading.timelines[turnId]?.page?.events?.firstNotNullOfOrNull {
            it.group?.takeIf { candidate -> candidate.key == key }
        }
        val state = controller.state.value
        val root = state.timelines.getValue(turnId).page!!
        val group = requireNotNull(descriptor(state))
        assertEquals("actions", group.kind)
        assertFalse(root.events.any { it.id == itemId })
        assertNull(state.historyGroups[group.id]?.page)
        try {
            compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag(key))
            tapExposedRow(key)
            compose.waitUntil(15000) {
                val current = controller.state.value
                descriptor(current)?.let { current.historyGroups[it.id] }?.let { window ->
                    window.current && window.page?.events?.any { it.activity?.id == itemId } == true
                } == true
            }
        } catch (failure: Throwable) {
            val current = controller.state.value
            val latest = descriptor(current)
            val window = latest?.let { current.historyGroups[it.id] }
            InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply {
                putString("timelineCommandGroup", "key=$key expanded=${key in current.historyPosition.expandedWork} " +
                    "initialId=${group.id.take(12)} currentId=${latest?.id?.take(12)} " +
                    "busy=${window?.busy} current=${window?.current} events=${window?.page?.events?.size} error=${window?.error?.take(160)}")
            })
            throw failure
        }
    }
    private fun displayedBefore(first: String, second: String) {
        val left = compose.onNodeWithTag("timeline-event-$first").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val right = compose.onNodeWithTag("timeline-event-$second").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        assertTrue("Source order must match actual vertical placement: $first before $second", left.bottom <= right.top + 1f)
    }
    private fun tapExposedRow(tag: String) {
        val list = compose.onNodeWithTag("history-list")
        val node = compose.onNodeWithTag(tag)
        val density = compose.activity.resources.displayMetrics.density
        repeat(5) {
            val row = node.getUnclippedBoundsInRoot()
            val viewport = list.fetchSemanticsNode().boundsInRoot
            val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
            val composer = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot
            val safeTop = maxOf(viewport.top, header.bottom) + 8f
            val safeBottom = minOf(viewport.bottom, composer.top) - 8f
            val center = (row.top.value + row.bottom.value) * density / 2f
            if (row.top.value * density >= safeTop && row.bottom.value * density <= safeBottom) {
                val point = Offset((row.left.value + (row.right.value - row.left.value) * .25f) * density, center)
                val latest = compose.onAllNodesWithTag("scroll-to-latest").fetchSemanticsNodes().singleOrNull()?.boundsInRoot
                assertTrue("The tap must stay outside the floating latest button", latest?.contains(point) != true)
                node.assertIsDisplayed().assertIsEnabled().performTouchInput { click(Offset(width * .25f, centerY)) }
                return
            }
            val shift = center - (safeTop + safeBottom) / 2f
            val reverse = list.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].reverseScrolling
            list.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, if (reverse) -shift else shift) }
            compose.waitForIdle()
        }
        throw AssertionError("Could not expose the complete history row: $tag")
    }
    private fun capture(name: String) {
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        clearKnownLauncherDialog(compose.activity, device, name)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "$name.png")))
    }
    private fun detailEvidence(checkpoint: String) {
        val state = controller.state.value
        val source = turnEvents(state, "chat-01-turn-35").find { it.id == "chat-01-older-terminal" }
        val bounds = runCatching { compose.onNodeWithTag("activity-item-chat-01-older-terminal").fetchSemanticsNode().boundsInWindow.toString() }.getOrDefault("not composed")
        val header = runCatching { compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInWindow.toString() }.getOrDefault("not composed")
        val composer = runCatching { compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInWindow.toString() }.getOrDefault("not composed")
        val latest = runCatching { compose.onNodeWithTag("scroll-to-latest").fetchSemanticsNode().boundsInWindow.toString() }.getOrDefault("not composed")
        val text = "$checkpoint selected=${state.selectedId} source=${source?.activity?.id}/${source?.activity?.kind} target=${state.activityDetailTarget} detail=${state.activityDetail?.itemId} current=${state.activityDetailCurrent} busy=${state.activityDetailBusy} error=${state.activityDetailError} row=$bounds header=$header composer=$composer latest=$latest anchor=${state.historyPosition}"
        File(compose.activity.getExternalFilesDir(null), "older-command-diagnostic.txt").appendText(text + "\n")
        InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putString("olderCommandDiagnostic", text) })
    }
    @Test fun adjacentFinishedSubagentsShareOneRowAndKeepIndividualDestinations() {
        val turn = Turn("agent-turn", "inProgress", messages = emptyList())
        fun finished(id: String, title: String) = TimelineEvent("$id-finished", "subagent",
            participant = ActivityParticipant(SubagentSummary(id, "parent", title, phase = "idle", updatedAt = 1),
                eventId = "$id-source", event = "completed"))
        val first = finished("design", "Design review")
        val second = finished("tests", "Integration checks")
        val boundary = Message("comment", "assistant", "Reviewing the result")
        val separate = finished("review", "Dependency review")
        val page = TimelinePage(1, "parent", turn.id,
            listOf(first, second, TimelineEvent(boundary.id, "message", message = boundary), separate),
            revision = "timeline", observedAt = 1, grouped = true)
        val state = ScreenState(selectedId = "parent", history = HistoryPage(1, "parent", listOf(turn), revision = "history", observedAt = 1),
            timelines = mapOf(turn.id to TimelineWindow(page, page, current = true)))
        val opened = mutableListOf<Pair<String, String>>()
        compose.runOnIdle {
            val activity = compose.activity
            val mobile = ViewModelProvider(activity)[MobileViewModel::class.java].controller
            val actions = object : HistoryTimelineUiActions by ControllerHistoryTimelineUiActions(mobile) {
                override fun openTimelineChild(turnId: String, eventId: String) { opened += turnId to eventId }
            }
            activity.setContent {
                ChatTheme("dark") {
                    Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                        Column(Modifier.safeDrawingPadding().padding(horizontal = 16.dp)) {
                            conversationRows(state).forEach { row ->
                                ConversationTimelineRow(row, state.historyRowUi(row), actions)
                            }
                        }
                    }
                }
            }
        }
        val group = compose.onNodeWithTag("timeline-subagent-group-${first.id}")
        val names = ListFormatter.getInstance(compose.activity.resources.configuration.locales[0])
            .format(first.participant!!.agent.title, second.participant!!.agent.title)
        group.assertIsDisplayed().assertTextEquals(compose.activity.getString(R.string.timeline_subagents_finished, names))
        val firstIcon = compose.onNodeWithTag("timeline-subagent-icon-${first.id}", useUnmergedTree = true)
            .assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val secondIcon = compose.onNodeWithTag("timeline-subagent-icon-${second.id}", useUnmergedTree = true)
            .assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        assertTrue("Each icon must occupy its own slot in the same row",
            firstIcon.right <= secondIcon.left || secondIcon.right <= firstIcon.left)
        assertEquals(firstIcon.center.y, secondIcon.center.y, 1f)
        displayedBefore(first.id, boundary.id)
        displayedBefore(boundary.id, separate.id)
        compose.onNodeWithTag("timeline-subagent-${separate.id}").assertIsDisplayed()
        capture("grouped-subagent-timeline")

        listOf(first, second).forEach { event ->
            group.assertIsEnabled().performClick()
            compose.onNodeWithTag("timeline-subagent-choice-${event.id}").assertIsDisplayed().assertIsEnabled().performClick()
        }
        compose.runOnIdle { assertEquals(listOf(turn.id to first.id, turn.id to second.id), opened) }
    }

    @Test fun commentsToolsAndNamedAgentEventsStayChronologicalWithOlderDetailsAndReturn() {
        compose.openRetainedChat()
        val turnId = "chat-01-turn-35"
        compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        waitForPage()
        assertEquals("chat-01", controller.state.value.selectedId)
        val draft = controller.state.value.draft
        val initial = controller.state.value
        InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply {
            putString("timelineReadingWindow", "position=${initial.historyPosition} readableTurns=${historySlice(initial).turns.map { it.id }}")
        })
        // The vertical preparation deliberately leaves an older reading anchor.
        // Start this latest-turn journey through the real user navigation action.
        if (compose.onAllNodesWithTag("scroll-to-latest").fetchSemanticsNodes().isNotEmpty())
            compose.onNodeWithTag("scroll-to-latest").assertIsEnabled().performClick()
        openCommandGroup(turnId, "chat-01-terminal")
        rowAtBottom("chat-01-terminal")
        displayedBefore("chat-01-timeline-before", "agent-design-started")
        displayedBefore("agent-design-started", "chat-01-terminal")
        compose.onNodeWithTag("timeline-subagent-agent-design-started").assertTextContains("Design", substring = true)
        compose.onNodeWithTag("activity-item-chat-01-terminal").assertTextContains("Inspecting synthetic source files", substring = true)
        capture("ordered-timeline")
        rowAtBottom("chat-01-timeline-after")
        displayedBefore("chat-01-terminal", "agent-tests-completed")
        displayedBefore("agent-tests-completed", "chat-01-timeline-after")

        openCommandGroup(turnId, "chat-01-older-terminal")
        val events = compose.runOnIdle { visibleRows().filter { it.turn.id == turnId }.mapNotNull { it.event?.id } }
        assertTrue(events.size > 30); assertEquals(events.size, events.distinct().size)
        assertTrue(events.indexOf("chat-01-older-terminal") < events.indexOf("chat-01-timeline-before"))
        rowAtBottom("chat-01-older-terminal")
        detailEvidence("before-click")
        capture("older-command-before-click")
        tapExposedRow("activity-item-chat-01-older-terminal")
        detailEvidence("after-click")
        try {
            compose.waitUntil(15000) { controller.state.value.activityDetail?.itemId == "chat-01-older-terminal" && controller.state.value.activityDetailCurrent }
        } catch (failure: Throwable) {
            detailEvidence("timeout")
            capture("older-command-failure")
            throw failure
        }
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("activity-detail-output"))
        compose.onNodeWithTag("activity-detail-output").assertIsDisplayed().assertTextEquals("Older synthetic command completed.")
        capture("older-command-detail")
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("activity-detail-close"))
        compose.onNodeWithTag("activity-detail-close").performClick()

        rowAtBottom("agent-design-started")
        val before = compose.onNodeWithTag("timeline-subagent-agent-design-started").assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top
        tapExposedRow("timeline-subagent-agent-design-started")
        compose.waitUntil(15000) { controller.state.value.selectedId == "agent-design" && controller.state.value.history != null }
        compose.onNodeWithTag("chat-switcher").assertTextContains("Design", substring = true)
        compose.onNodeWithTag("subagent-back").performClick()
        compose.waitUntil(15000) { controller.state.value.let { it.selectedId == "chat-01" && turnEvents(it, turnId).any { event -> event.id == "chat-01-older-terminal" } } }
        val returned = compose.onNodeWithTag("timeline-subagent-agent-design-started").assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top
        assertTrue("Returning must preserve the event reading anchor", kotlin.math.abs(before - returned) <= 4f)
        compose.onNodeWithTag("draft-input").assertTextContains(draft)
        compose.onNodeWithTag("scroll-to-latest").performClick()
    }
}
