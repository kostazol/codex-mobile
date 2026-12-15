package dev.codex.mobile

import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** New advertised protocol, production Compose/controller/HTTP, synthetic PC only. */
class LazyHistoryScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private lateinit var controller: MobileController
    private fun row(tag: String) {
        val list = compose.onNodeWithTag("history-list")
        list.performScrollToNode(hasTestTag(tag))
        repeat(2) {
            val bounds = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot
            val top = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot.bottom + 12f
            val bottom = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot.top - 12f
            val shift = bounds.center.y - (top + (bottom - top) * .3f)
            val reverse = list.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].reverseScrolling
            list.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, if (reverse) -shift else shift) }
            compose.waitForIdle()
        }
        compose.onNodeWithTag(tag).assertIsDisplayed()
    }
    private fun tap(tag: String) = compose.onNodeWithTag(tag).performTouchInput { click(center.copy(x = width * .25f)) }
    private fun capture(name: String, visibleText: String? = null, rowTag: String? = null) {
        compose.waitForIdle(); val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()); device.waitForIdle()
        if (visibleText != null) {
            val text = if (rowTag == null) compose.onNodeWithText(visibleText) else
                compose.onNode(hasText(visibleText) and hasAnyAncestor(hasTestTag(rowTag)), useUnmergedTree = true)
            val bounds = text.assertIsDisplayed().fetchSemanticsNode().boundsInWindow
            var screen: android.graphics.Bitmap? = null
            try {
                // Semantics can settle before Android presents the text layer.
                compose.waitUntil(3000) {
                    screen?.recycle()
                    val frame = InstrumentationRegistry.getInstrumentation().uiAutomation.takeScreenshot().also { screen = it }
                    var glyphs = 0
                    for (y in bounds.top.toInt().coerceAtLeast(0) until bounds.bottom.toInt().coerceAtMost(frame.height))
                        for (x in bounds.left.toInt().coerceAtLeast(0) until bounds.right.toInt().coerceAtMost(frame.width)) {
                            val pixel = frame.getPixel(x, y)
                            if (android.graphics.Color.red(pixel) > 140 && android.graphics.Color.green(pixel) > 140 && android.graphics.Color.blue(pixel) > 140) glyphs++
                        }
                    glyphs > 40
                }
                File(compose.activity.getExternalFilesDir(null), name).outputStream().use { assertTrue(screen!!.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it)) }
            } finally { screen?.recycle() }
            return
        }
        android.os.SystemClock.sleep(400)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
    private fun diagnostics(): JSONObject {
        val state = controller.state.value
        return OkHttpClient().newCall(Request.Builder().url(state.serverUrl + "/v1/diagnostics").header("Authorization", "Bearer " + state.session!!.accessToken).build()).execute().use {
            check(it.isSuccessful); JSONObject(it.body!!.string()).getJSONObject("groupedHistory")
        }
    }
    private fun ready(id: String) = compose.waitUntil(15000) { controller.state.value.selectedId == id && controller.state.value.timelines["$id-turn-35"]?.let { it.current && it.page?.grouped == true } == true }
    private fun body(group: HistoryGroup) = compose.waitUntil(15000) { controller.state.value.historyGroups[group.id]?.let { it.page != null && !it.busy } == true }

    @Test fun activeCommentaryAndLazyActionRunsStayCompactAcrossPollingAndReopen() {
        compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.session != null && controller.state.value.history != null }
        val original = controller.state.value.selectedId!!
        try {
            compose.runOnIdle { controller.select("chat-07") }; ready("chat-07")
            val page = controller.state.value.timelines.getValue("chat-07-turn-35").page!!
            val groups = page.events.mapNotNull { it.group }
            assertEquals(3, groups.size); assertEquals(40, groups[0].count)
            assertEquals(listOf("tools", "commands"), groups[1].categories); assertEquals(3, groups[1].count)
            assertEquals(1, groups[2].count)
            assertTrue(controller.state.value.historyGroups.isEmpty())
            assertTrue(page.events.none { it.activity?.kind == "reasoning" })
            // The later Desktop-fidelity request keeps this same failed command
            // inside its tool run. It must remain actionable after expansion.
            assertTrue(page.events.none { it.activity?.kind == "tool" })
            compose.onNodeWithTag("activity-item-live-error").assertDoesNotExist()
            compose.onNodeWithTag("activity-item-live-single").assertDoesNotExist()
            val beforeState = diagnostics()
            val before = beforeState.getInt("groupReads")
            row(groups[0].key); capture("active-history-closed.png", "Ran commands", groups[0].key)
            // Identical outlines correctly return 304, retaining their original
            // observedAt. Verify a real polling cycle via the PC index counter.
            android.os.SystemClock.sleep(6500)
            compose.waitForIdle()
            assertTrue(diagnostics().getInt("builds") > beforeState.getInt("builds"))
            assertEquals(before, diagnostics().getInt("groupReads"))
            assertTrue(controller.state.value.activity!!.items.isEmpty())
            row(groups[0].key)
            val top = compose.onNodeWithTag(groups[0].key).fetchSemanticsNode().boundsInRoot.top
            tap(groups[0].key); body(groups[0])
            assertEquals(top, compose.onNodeWithTag(groups[0].key).assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top, 3f)
            assertEquals(40, controller.state.value.historyGroups.getValue(groups[0].id).page!!.events.size)
            assertEquals(before + 1, diagnostics().getInt("groupReads"))
            row("activity-item-live-command-0"); capture("active-history-expanded.png")
            row(groups[0].key); tap(groups[0].key); row(groups[0].key); tap(groups[0].key)
            compose.waitForIdle(); assertEquals(before + 1, diagnostics().getInt("groupReads"))
            row(groups[0].key); tap(groups[0].key)
            row(groups[1].key); tap(groups[1].key); body(groups[1])
            row("activity-item-live-call-2"); capture("active-history-tools.png")
            assertEquals(before + 2, diagnostics().getInt("groupReads"))
            row("activity-item-live-error")
            compose.onNodeWithTag("activity-item-live-error").assertTextEquals("synthetic-failed-check")
            tap("activity-item-live-error")
            compose.waitUntil(15000) { controller.state.value.activityDetail?.itemId == "live-error" && controller.state.value.activityDetailCurrent }
            assertEquals("failed", controller.state.value.activityDetail!!.status)
            assertEquals(1, controller.state.value.activityDetail!!.exitCode)
            row("activity-detail-live-error")
            compose.onNodeWithText("Failed").assertIsDisplayed()
            row("activity-detail-output")
            compose.onNodeWithTag("activity-detail-output").assertTextContains("Exact active synthetic failure output.", substring = true)
            compose.onNodeWithText("Exit code: 1").assertExists()
            capture("active-history-error-detail.png")
            row("activity-detail-close"); tap("activity-detail-close")
            row(groups[1].key); tap(groups[1].key)
            row(groups[2].key); tap(groups[2].key); body(groups[2])
            assertEquals(1, controller.state.value.historyGroups.getValue(groups[2].id).page!!.events.size)
            row("activity-item-live-single")
            compose.onNodeWithTag("activity-item-live-single").assertTextEquals("synthetic-single-check")
            capture("active-history-single.png")
            assertEquals(before + 3, diagnostics().getInt("groupReads"))
            File(compose.activity.getExternalFilesDir(null), "active-history-requests.json").writeText(JSONObject()
                .put("closedBodyRequests", 0).put("distinctOpenedGroups", 3).put("finalGroupReads", diagnostics().getInt("groupReads") - before).toString())
        } finally { compose.runOnIdle { controller.select(original) }; compose.waitUntil(15000) { controller.state.value.selectedId == original && controller.state.value.history != null } }
    }

    @Test fun closedCountsLazyNestedBodiesAndCachedReopenKeepTheirActualWindowAnchor() {
        compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.session != null && controller.state.value.history != null }
        assertTrue(controller.state.value.session!!.capabilities.timeline)
        val original = controller.state.value.selectedId!!
        try {
            compose.runOnIdle { controller.select("chat-06") }; ready("chat-06")
            assertEquals(10, controller.state.value.timelines.values.count { it.page?.grouped == true })
            assertTrue(controller.state.value.historyGroups.isEmpty())
            assertTrue(controller.state.value.timelines.values.flatMap { it.page?.events.orEmpty() }.none { it.activity?.title == "Terminal" })
            val outer = controller.state.value.timelines.getValue("chat-06-turn-35").page!!.events.single { it.group != null }.group!!
            assertEquals(19, outer.count)
            compose.onNodeWithText("Inspecting the synthetic candidate.").assertDoesNotExist()
            row(outer.key); capture("lazy-history-closed.png", "19 previous messages")
            val before = diagnostics()
            val top = compose.onNodeWithTag(outer.key).fetchSemanticsNode().boundsInRoot.top
            tap(outer.key); body(outer)
            assertEquals("Asynchronously loaded work must keep its disclosure", top, compose.onNodeWithTag(outer.key).assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top, 3f)
            compose.onAllNodesWithText("Also check the synthetic output.").assertCountEquals(1)
            val inner = controller.state.value.historyGroups.getValue(outer.id).page!!.events.firstNotNullOf { it.group }
            assertEquals(14, inner.count)
            compose.onNodeWithTag("activity-item-desktop-command-1").assertDoesNotExist()
            assertEquals(before.getInt("groupReads") + 1, diagnostics().getInt("groupReads"))
            row(inner.key)
            compose.onNodeWithTag(inner.key).assertTextContains("Edited files, ran commands, searched the web")
            val groupTop = compose.onNodeWithTag(inner.key).fetchSemanticsNode().boundsInRoot.top
            tap(inner.key); body(inner)
            assertEquals("Asynchronous command rows must grow below their group", groupTop, compose.onNodeWithTag(inner.key).assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top, 3f)
            row("activity-item-desktop-command-1"); tap("activity-item-desktop-command-1")
            compose.waitUntil(15000) { controller.state.value.activityDetail?.itemId == "desktop-command-1" && controller.state.value.activityDetailCurrent }
            row("activity-detail-output"); capture("lazy-history-command.png")
            row("activity-detail-close"); tap("activity-detail-close")
            row(inner.key); tap(inner.key); row(inner.key); tap(inner.key)
            row(outer.key); tap(outer.key); row(outer.key); tap(outer.key)
            compose.waitForIdle()
            val after = diagnostics()
            assertEquals(before.getInt("groupReads") + 2, after.getInt("groupReads"))
            assertEquals(before.getInt("sourcePages"), after.getInt("sourcePages"))
            File(compose.activity.getExternalFilesDir(null), "lazy-history-requests.json").writeText(JSONObject().put("before", before).put("after", after).put("closedBodyRequests", 0).put("distinctOpenedGroups", 2).toString())
            row(outer.key); capture("lazy-history-reopened.png", "19 previous messages")

            // A viewed image inside an unloaded outer group retains its scoped
            // attachment identity and native preview after lazy expansion.
            compose.runOnIdle { controller.select("chat-05") }; ready("chat-05")
            val imageWork = controller.state.value.timelines.getValue("chat-05-turn-35").page!!.events.single { it.group != null }.group!!
            row(imageWork.key); tap(imageWork.key); body(imageWork)
            val image = turnEvents(controller.state.value, "chat-05-turn-35").single { it.id == "chat-05-viewed-image" }.activity!!.image!!
            row("viewed-image-chat-05-viewed-image"); tap("viewed-image-chat-05-viewed-image")
            compose.waitUntil(10000) { compose.onAllNodesWithTag("message-image-${image.id}", useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty() }
            row("message-attachment-${image.id}"); tap("message-attachment-${image.id}")
            compose.waitUntil(10000) { compose.onAllNodesWithTag("message-media-image").fetchSemanticsNodes().isNotEmpty() }
            capture("lazy-history-image.png")
            compose.onNodeWithTag("message-media-close").performClick()
        } catch (failure: Throwable) {
            runCatching { capture("lazy-history-failure.png") }; throw failure
        } finally {
            compose.runOnIdle { controller.select(original) }
            compose.waitUntil(15000) { controller.state.value.selectedId == original && controller.state.value.history != null }
        }
    }
}
