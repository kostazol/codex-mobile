package dev.codex.mobile

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

class HistoryPagingScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()

    private data class ReadingWindow(val turns: List<String>, val keys: List<String>, val firstMessage: String, val earlier: EarlierHistory)

    @Test fun oneTopBoundarySupportsButtonAndRealGestureWithoutMovingTheReadMessage() {
        lateinit var controller: MobileController
        compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.history != null }
        val original = controller.state.value.selectedId!!
        fun window() = compose.runOnIdle {
            val state = controller.state.value
            val history = requireNotNull(state.history)
            val earlier = requireNotNull(historySlice(state).earlier)
            assertNull("Loaded Desktop outlines should lead to the earlier-turn boundary", earlier.turnId)
            val rows = conversationRows(state)
            ReadingWindow(history.turns.map { it.id }, rows.map { it.key },
                requireNotNull(rows.first { it.event?.message != null }.event).id, earlier)
        }
        fun awaitPrepend(previous: ReadingWindow): ReadingWindow {
            compose.waitUntil(15000) {
                (controller.state.value.history?.turns?.size ?: 0) > previous.turns.size
            }
            val next = window()
            assertEquals("One source page should be prepended", 10, next.turns.size - previous.turns.size)
            assertNotEquals(previous.earlier, next.earlier)
            assertEquals(previous.turns, next.turns.takeLast(previous.turns.size))
            assertEquals(previous.keys, next.keys.takeLast(previous.keys.size))
            return next
        }
        try {
            compose.runOnIdle { controller.select("chat-02") }
            compose.waitUntil(15000) {
                val state = controller.state.value
                state.history?.threadId == "chat-02" && state.timelines["chat-02-turn-35"]?.current == true
            }
            val list = compose.onNodeWithTag("history-list")
            val initial = window()
            list.performScrollToIndex(initial.keys.size)
            assertEquals(initial, window())
            val anchor = compose.onNodeWithTag("timeline-event-${initial.firstMessage}")
            val before = anchor.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val boundary = compose.onNodeWithTag("history-earlier-boundary").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Only the top of readable content may contain loading controls", boundary.bottom <= before.top)
            compose.onNodeWithText("Show conversation events").assertDoesNotExist()
            compose.onNodeWithText("Load earlier events").assertDoesNotExist()
            compose.onNodeWithTag("load-older").performTouchInput { click(center) }
            val afterButton = awaitPrepend(initial)
            val after = anchor.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Prepending must retain the source message position: $before -> $after", kotlin.math.abs(before.top - after.top) <= 2f)
            list.performScrollToIndex(afterButton.keys.size)
            compose.onNodeWithTag("load-older").assertIsDisplayed()
            assertEquals("Moving the viewport alone must not load another page", afterButton, window())
            list.performTouchInput { swipe(Offset(width * .7f, height * .25f), Offset(width * .7f, height * .8f), 500) }
            val afterGesture = awaitPrepend(afterButton)
            list.performScrollToIndex(afterGesture.keys.size)
            compose.onNodeWithTag("load-older").assertIsDisplayed()
            val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
            clearKnownLauncherDialog(compose.activity, device, "top-history-paging")
            assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "history-top-paging.png")))
        } finally {
            compose.runOnIdle { controller.select(original) }
            compose.waitUntil(15000) { controller.state.value.selectedId == original && controller.state.value.history != null }
        }
    }
}
