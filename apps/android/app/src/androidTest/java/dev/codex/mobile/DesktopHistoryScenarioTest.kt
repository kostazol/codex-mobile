package dev.codex.mobile

import android.content.ClipboardManager
import android.content.Context
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.unit.dp
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Actual reverse history + authenticated BFF, with synthetic source events only. */
class DesktopHistoryScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private lateinit var controller: MobileController
    private val outer = "previous:chat-06-turn-35:chat-06-35-a"
    private val group = "work:chat-06-turn-35:desktop-search"
    private val second = "work:chat-06-turn-35:desktop-command-15"
    private fun waitForPage() {
        try { compose.waitUntil(15000) { controller.state.value.selectedId == "chat-06" && controller.state.value.timelines["chat-06-turn-35"]?.current == true } }
        catch (error: Throwable) {
            val state = controller.state.value
            val stored = kotlinx.coroutines.runBlocking { EncryptedStore(compose.activity).load() }
            InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                putString("desktopHistoryState", "ready=${state.ready} selected=${state.selectedId} stored=${stored.selectedId} session=${state.session != null} history=${state.history?.threadId} current=${state.timelines["chat-06-turn-35"]?.current} timelineError=${state.timelines["chat-06-turn-35"]?.error} freshness=${state.freshness} historyError=${state.historyError}")
            })
            throw error
        }
    }
    private fun row(tag: String) {
        val list = compose.onNodeWithTag("history-list")
        list.performScrollToNode(hasTestTag(tag))
        repeat(2) {
            val bounds = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot
            val top = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot.bottom + 10f
            val bottom = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot.top - 10f
            val shift = bounds.center.y - (top + (bottom - top) * .3f)
            val reverse = list.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].reverseScrolling
            list.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, if (reverse) -shift else shift) }
            compose.waitForIdle()
        }
        compose.onNodeWithTag(tag).assertIsDisplayed()
    }
    private fun tap(tag: String) = compose.onNodeWithTag(tag).performTouchInput { click(center.copy(x = width * .25f)) }
    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle()
        android.os.SystemClock.sleep(400)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
    private fun clipboard(): String = (compose.activity.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager).primaryClip!!.getItemAt(0).text.toString()

    @Test fun nestedGroupsKeepTheirAnchorsAndCommandCopyAcrossNavigationAndRecreation() {
        compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.history != null }
        val original = controller.state.value.selectedId!!
        try {
            compose.runOnIdle { controller.select("chat-06") }; waitForPage()
            compose.onNodeWithText("Inspecting the synthetic candidate.").assertDoesNotExist()
            compose.onNodeWithText("Also check the synthetic output.").assertIsDisplayed()
            compose.onNodeWithText("Result 35: the example change is ready for review.").assertIsDisplayed()
            val firstRequest = "timeline-event-chat-06-35-u"
            row(firstRequest)
            val requestTop = compose.onNodeWithTag(firstRequest).fetchSemanticsNode().boundsInRoot.top
            val maxGap = with(compose.density) { 12.dp.toPx() }
            val timestamps = compose.onAllNodesWithTag("history-timestamp").fetchSemanticsNodes()
            assertEquals("The latest request has one timestamp directly above it", 1, timestamps.count {
                val bounds = it.boundsInRoot
                bounds.height > 0f && requestTop - bounds.bottom in 0f..maxGap
            })
            capture("desktop-history-collapsed.png")
            row(outer); tap(outer)
            row(group)
            compose.onNodeWithText("Edited files, ran commands, searched the web").assertIsDisplayed()
            compose.onNodeWithTag("activity-item-desktop-command-1").assertDoesNotExist()
            val before = compose.onNodeWithTag(group).fetchSemanticsNode().boundsInRoot
            tap(group)
            val after = compose.onNodeWithTag(group).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertEquals("Opening a group must anchor its header", before.top, after.top, 3f)
            val first = compose.onNodeWithTag("activity-item-desktop-command-1").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Tools grow below their group", first.top >= after.bottom)
            capture("desktop-history-group-expanded.png")
            row("activity-item-desktop-command-1"); tap("activity-item-desktop-command-1")
            compose.waitUntil(15000) { controller.state.value.activityDetail?.itemId == "desktop-command-1" && controller.state.value.activityDetailCurrent }
            row("copy-activity-command"); tap("copy-activity-command")
            compose.runOnIdle { assertEquals("synthetic-desktop-check desktop-command-1", clipboard()) }
            row("activity-detail-output")
            val output = compose.onNodeWithTag("activity-detail-output").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Long output must stay bounded", output.height <= 750f)
            compose.onNodeWithTag("activity-detail-output").performTouchInput { swipeUp() }
            capture("desktop-history-command.png")
            row("copy-activity-output"); tap("copy-activity-output")
            compose.runOnIdle { assertEquals((1..120).joinToString("\n") { "Synthetic output line $it" }, clipboard()) }
            row("activity-detail-close"); tap("activity-detail-close")
            row(second)
            compose.onNodeWithTag("activity-item-desktop-command-13").assertDoesNotExist()
            tap(second)
            row("activity-item-desktop-command-13")
            row(group)
            val openAt = compose.onNodeWithTag(group).fetchSemanticsNode().boundsInRoot.top
            tap(group)
            assertEquals(openAt, compose.onNodeWithTag(group).assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top, 3f)
            compose.onNodeWithTag("activity-item-desktop-command-1").assertDoesNotExist()
            row(second); compose.onNodeWithTag(second).assert(SemanticsMatcher.expectValue(androidx.compose.ui.semantics.SemanticsProperties.StateDescription, "expanded"))
            // Save both levels under the controller's existing bounded private state.
            compose.runOnIdle { assertTrue(controller.state.value.historyPosition.expandedWork.containsAll(listOf(outer, second))) }
            compose.runOnIdle { controller.select("chat-07") }
            compose.waitUntil(15000) { controller.state.value.selectedId == "chat-07" && controller.state.value.history != null }
            compose.runOnIdle { controller.select("chat-06") }; waitForPage()
            row(second)
            compose.onNodeWithTag(second).assert(SemanticsMatcher.expectValue(androidx.compose.ui.semantics.SemanticsProperties.StateDescription, "expanded"))
            compose.activityRule.scenario.recreate()
            compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
            waitForPage(); row(second)
            compose.onNodeWithTag(second).assert(SemanticsMatcher.expectValue(androidx.compose.ui.semantics.SemanticsProperties.StateDescription, "expanded"))
            row(outer); tap(outer)
            compose.onNodeWithText("Inspecting the synthetic candidate.").assertDoesNotExist()
            compose.onNodeWithText("Checking the resulting candidate.").assertDoesNotExist()
            row("timeline-event-chat-06-35-a")
            capture("desktop-history-restored.png")
        } finally {
            compose.runOnIdle { controller.select(original) }
            compose.waitUntil(15000) { controller.state.value.selectedId == original && controller.state.value.history != null }
        }
    }
}
