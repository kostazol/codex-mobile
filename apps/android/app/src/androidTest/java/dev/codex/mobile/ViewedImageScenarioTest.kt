package dev.codex.mobile

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Actual HistoryScreen and authenticated BFF media; synthetic source images. */
class ViewedImageScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private fun capture(name: String) {
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        val file = File(compose.activity.getExternalFilesDir(null), name)
        compose.waitForIdle(); device.waitForIdle()
        var previous: android.graphics.Bitmap? = null
        var unchangedSince = android.os.SystemClock.elapsedRealtime()
        try {
            compose.waitUntil(5000) {
                assertTrue(device.takeScreenshot(file))
                val current = requireNotNull(android.graphics.BitmapFactory.decodeFile(file.path))
                val same = previous?.sameAs(current) == true
                if (!same) unchangedSince = android.os.SystemClock.elapsedRealtime()
                previous?.recycle(); previous = current
                same && android.os.SystemClock.elapsedRealtime() - unchangedSince >= 200
            }
        } finally { previous?.recycle() }
    }
    @Test fun sourceImageActivityExpandsPreviewsAndRetainsMissingImages() = runBlocking {
        val controller = compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.ready && controller.state.value.session != null }
        val drafts = EncryptedStore(compose.activity).load().drafts
        val turn = "chat-05-turn-35"
        fun tap(tag: String) {
            val list = compose.onNodeWithTag("history-list")
            repeat(5) {
                val bounds = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot
                val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
                val composer = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot
                if (bounds.top >= header.bottom + 8 && bounds.bottom <= composer.top - 8) return@repeat
                val shift = bounds.center.y - (header.bottom + composer.top) / 2f
                val reverse = list.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].reverseScrolling
                list.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, if (reverse) -shift else shift) }
                compose.waitForIdle()
            }
            val bounds = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot
            val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
            val composer = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot
            assertTrue("Real tap target must be fully exposed: $tag $bounds", bounds.top >= header.bottom + 8 && bounds.bottom <= composer.top - 8)
            compose.onNodeWithTag(tag).assertIsDisplayed().performTouchInput { click(Offset(width * .25f, centerY)) }
        }
        fun scrollEvent(id: String) { compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("timeline-event-$id")) }
        try {
            compose.runOnIdle { controller.select("chat-05") }
            compose.waitUntil(15000) { controller.state.value.history?.threadId == "chat-05" }
            compose.runOnIdle { controller.refreshTimeline(turn) }
            compose.waitUntil(15000) { controller.state.value.timelines[turn]?.current == true }
            val root = controller.state.value.timelines.getValue(turn).page!!
            assertTrue(root.grouped)
            assertTrue("Closed work must omit its image events", root.events.none { it.activity?.image != null })
            val group = root.events.firstNotNullOf { it.group?.takeIf { descriptor -> descriptor.kind == "work" } }
            assertNull(controller.state.value.historyGroups[group.id]?.page)
            compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag(group.key))
            tap(group.key)
            compose.waitUntil(15000) { controller.state.value.historyGroups[group.id]?.current == true }
            val events = controller.state.value.historyGroups.getValue(group.id).page!!.events
            val viewed = events.single { it.id == "chat-05-viewed-image" }.activity!!.image!!
            val missing = events.single { it.id == "chat-05-missing-image" }.activity!!.image!!
            assertEquals(listOf("chat-05-viewed-image", "chat-05-missing-image"), events.filter { it.activity?.image != null }.map { it.id })
            assertTrue(events.none { it.message?.id == "chat-05-viewed-image" })
            scrollEvent("chat-05-viewed-image")
            compose.onNodeWithTag("viewed-image-chat-05-viewed-image").assertIsDisplayed()
            compose.onNodeWithTag("message-attachment-${viewed.id}").assertDoesNotExist()
            assertTrue("Collapsed viewed images must not load bytes", controller.state.value.messageMedia.keys.none { it.messageId == "chat-05-viewed-image" })
            tap("viewed-image-chat-05-viewed-image")
            compose.onNodeWithTag("viewed-image-chat-05-viewed-image").assert(SemanticsMatcher.expectValue(SemanticsProperties.StateDescription, "expanded"))
            scrollEvent("chat-05-viewed-image")
            compose.waitUntil(10000) { compose.onAllNodesWithTag("message-image-${viewed.id}", useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty() }
            val label = compose.onNodeWithTag("viewed-image-chat-05-viewed-image").fetchSemanticsNode().boundsInRoot
            val tile = compose.onNodeWithTag("message-attachment-${viewed.id}").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("The thumbnail must expand below its source row", tile.top >= label.bottom - 1)
            assertTrue("Viewed image thumbnails stay compact", tile.width < 450f)
            capture("viewed-image-expanded.png")
            tap("message-attachment-${viewed.id}")
            compose.waitUntil(10000) { compose.onAllNodesWithTag("message-media-image").fetchSemanticsNodes().isNotEmpty() }
            assertEquals("chat-05-viewed-image", controller.state.value.mediaPreview?.messageId)
            capture("viewed-image-preview.png")
            compose.onNodeWithTag("message-media-close").performClick()
            tap("viewed-image-chat-05-viewed-image")
            compose.onNodeWithTag("message-attachment-${viewed.id}").assertDoesNotExist()
            scrollEvent("chat-05-missing-image")
            tap("viewed-image-chat-05-missing-image")
            compose.waitUntil(10000) { controller.state.value.messageMedia.entries.any { it.key.messageId == "chat-05-missing-image" && it.value.error != null } }
            compose.onNodeWithTag("viewed-image-chat-05-missing-image").assertIsDisplayed()
            tap("message-attachment-${missing.id}")
            compose.onNodeWithTag("message-media-retry").assertIsDisplayed().performClick()
            compose.waitUntil(10000) { controller.state.value.messageMedia.entries.any { it.key.messageId == "chat-05-missing-image" && it.value.error != null && !it.value.busy } }
            compose.onNodeWithTag("message-media-image").assertDoesNotExist()
            capture("viewed-image-unavailable.png")
            compose.onNodeWithTag("message-media-close").performClick()
            compose.onAllNodesWithText("C:/Synthetic", substring = true).assertCountEquals(0)
            assertEquals(drafts, EncryptedStore(compose.activity).load().drafts)
        } finally {
            compose.runOnIdle { controller.closeMessagePreview(); controller.select("chat-01") }
            compose.waitUntil(15000) { controller.state.value.selectedId == "chat-01" }
        }
    }
}
