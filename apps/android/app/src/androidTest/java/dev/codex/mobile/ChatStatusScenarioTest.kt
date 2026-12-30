package dev.codex.mobile

import androidx.compose.foundation.layout.Column
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ChatStatusScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun agentTimingAndSingleReadRecoverySeparateLostContactFromCompletion() {
        val now = System.currentTimeMillis()
        val page = ActivityPage(1, "chat", "turn", "running", emptyList(), revision = "live", observedAt = now,
            progress = ActivityProgress("step", "Reading project"))
        val sync = ActivityObservation().confirmActivity(page, false, now, System.nanoTime())
        val turn = Turn("turn", "inProgress", startedAt = now - 90_000, messages = emptyList())
        var state by mutableStateOf(ScreenState(selectedId = "chat", activity = page, activityCurrent = true, activitySync = sync,
            history = HistoryPage(1, "chat", listOf(turn), revision = "h", observedAt = now)))
        var retries = 0
        compose.setFixtureContent {
            ChatTheme("dark") {
                CompositionLocalProvider(LocalConversationRecovery provides true) {
                    Column {
                        ChatActivityProgress(state.activityProgressUi()) { error("Unexpected separate activity retry") }
                        ConversationProblems(state.conversationProblemsUi()) { retries++ }
                    }
                }
            }
        }
        val time = android.text.format.DateFormat.getTimeFormat(compose.activity).format(java.util.Date(now))
        compose.onNodeWithTag("activity-timing").assertIsDisplayed().assertTextContains(time, substring = true)
        compose.onNodeWithTag("conversation-problems").assertDoesNotExist()
        compose.runOnIdle { state = state.copy(activityCurrent = false, activityError = FAILURE_OFFLINE, historyError = FAILURE_OFFLINE) }
        compose.onNodeWithTag("activity-timing").assertDoesNotExist()
        compose.onNodeWithTag("activity-headline").assertTextContains("Reading project", substring = true)
        compose.onNodeWithTag("activity-retry").assertDoesNotExist()
        compose.onNodeWithTag("activity-confirmed", useUnmergedTree = true).assertIsDisplayed().assertTextContains(time, substring = true)
        compose.onNodeWithText(compose.activity.getString(R.string.sync_offline), useUnmergedTree = true).assertIsDisplayed()
        compose.onNodeWithTag("conversation-retry").assertIsEnabled().performClick()
        compose.runOnIdle {
            assertEquals(1, retries)
            state = state.copy(activityCurrent = true, activityError = null, historyError = null)
        }
        compose.onNodeWithTag("conversation-problems").assertDoesNotExist()
        compose.onNodeWithTag("activity-timing").assertIsDisplayed()
        compose.runOnIdle { state = state.copy(activity = page.copy(phase = "idle")) }
        compose.onNodeWithTag("activity-progress").assertDoesNotExist()
    }

    @Test fun longTitlesKeepTheirLiveStatusVisibleInRecentAndPriorityWithLargeText() {
        val title = "Почему-то не открываются картинки и документы в сообщениях, разберись с причиной и исправь отображение ".repeat(3)
        val selected = Chat("selected-long", title, 1000, "idle", project = "Synthetic project")
        val other = Chat("other-long", title, 1000, "running")
        var screen by mutableStateOf(ScreenState(selectedId = selected.id, catalogCurrent = true,
            catalog = ChatPage(1, listOf(other), listOf(selected), revision = "catalog", observedAt = 1000, activityCoverage = "observed"),
            activityCurrent = true, activity = ActivityPage(1, selected.id, "turn", "running", emptyList(), revision = "live", observedAt = 2000)))
        var opened: String? = null
        compose.setFixtureContent {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, 1.6f)) {
                ChatTheme("dark") { ChatList(screen, { opened = it }, {}, {}) }
            }
        }
        fun visibleStatus(id: String) {
            val row = compose.onNodeWithTag("chat-$id").performScrollTo().assertIsDisplayed().fetchSemanticsNode()
            val status = compose.onNodeWithTag("chat-status-$id", useUnmergedTree = true).assertIsDisplayed().fetchSemanticsNode()
            assertTrue(row.boundsInRoot.contains(status.boundsInRoot.topLeft))
            assertTrue(row.boundsInRoot.contains(status.boundsInRoot.bottomRight - androidx.compose.ui.geometry.Offset(1f, 1f)))
            assertTrue(status.boundsInRoot.width > 0 && status.boundsInRoot.height > 0)
        }
        visibleStatus(selected.id); visibleStatus(other.id)
        compose.runOnIdle { screen = screen.copy(activity = screen.activity!!.copy(phase = "waiting")) }
        visibleStatus(selected.id)
        compose.runOnIdle { screen = screen.copy(activity = screen.activity!!.copy(phase = "idle")) }
        compose.onNodeWithTag("chat-status-${selected.id}", useUnmergedTree = true).assertDoesNotExist()
        visibleStatus(other.id)
        compose.runOnIdle { screen = screen.copy(activity = screen.activity!!.copy(phase = "running"), activityCurrent = false) }
        compose.onNodeWithTag("chat-status-${selected.id}", useUnmergedTree = true).assertDoesNotExist()
        compose.runOnIdle { screen = screen.copy(activityCurrent = true, activity = screen.activity!!.copy(threadId = "retired")) }
        compose.onNodeWithTag("chat-status-${selected.id}", useUnmergedTree = true).assertDoesNotExist()
        compose.runOnIdle { screen = screen.copy(activity = screen.activity!!.copy(threadId = selected.id), catalog = screen.catalog!!.copy(priority = listOf(selected), recent = listOf(other))) }
        visibleStatus(selected.id)
        compose.onNodeWithTag("chat-${selected.id}").performClick()
        compose.runOnIdle { assertEquals(selected.id, opened) }
    }
}
