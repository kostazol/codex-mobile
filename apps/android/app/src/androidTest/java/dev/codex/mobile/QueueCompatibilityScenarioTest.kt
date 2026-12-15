package dev.codex.mobile

import android.os.SystemClock
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import kotlinx.serialization.Serializable
import kotlinx.serialization.decodeFromString
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.Parameterized

@Serializable private data class QueueActionCases(val schema: Int, val cases: List<QueueActionCase>)
@Serializable private data class QueueActionCase(val id: String, val page: QueuePage, val expectedEdit: Boolean)

/** Real adapter projections cross the JSON boundary into production Compose. */
@RunWith(Parameterized::class)
class QueueCompatibilityScenarioTest(private val caseId: String, private val page: QueuePage) {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    companion object {
        @JvmStatic @Parameterized.Parameters(name = "{0}") fun cases(): List<Array<Any>> {
            val text = InstrumentationRegistry.getInstrumentation().context.assets.open("queue-compatibility.json").bufferedReader().use { it.readText() }
            val cases = WireJson.decodeFromString<QueueActionCases>(text)
            require(cases.schema == 1 && cases.cases.size == 18 && cases.cases.all { it.expectedEdit })
            return cases.cases.map { arrayOf<Any>(it.id, it.page) }
        }
    }
    @Test fun adapterProducedQueueRetainsEditAndSave() {
        val fixture = ComposerReferenceFixture()
        try {
            fixture.api.queueContract = page
            fixture.api.queueItems = page.items
            fixture.show(compose)
            val item = page.items.single()
            compose.onNodeWithTag("queue-more-${item.id}").assertIsDisplayed().performClick()
            compose.onNodeWithTag("queue-edit-${item.id}").assertIsDisplayed().assertIsEnabled().performClick()
            val edited = "Edited $caseId"
            val input = compose.onNodeWithTag("draft-input")
            input.assertTextEquals(item.message.text).performTextReplacement(edited)
            input.assertTextEquals(edited)
            val save = compose.onNodeWithTag("send-message").assertContentDescriptionEquals("Save queued message")
            // The text field can bring up the IME while the save button is moving.
            // Keep the real touch and wait for a fully visible, stationary target.
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).waitForIdle()
            var lastBounds: Rect? = null
            var stableSince = 0L
            compose.waitUntil(5000) {
                val target = save.assertIsEnabled().fetchSemanticsNode()
                val bounds = target.boundsInRoot
                val now = SystemClock.uptimeMillis()
                if (bounds != lastBounds || bounds.height + 1 < target.layoutInfo.height) {
                    lastBounds = bounds
                    stableSince = now
                }
                now - stableSince >= 250
            }
            save.assertIsDisplayed().performClick()
            try {
                compose.waitUntil(5000) { fixture.api.queueItems.single().message.text == edited && fixture.controller.state.value.queueEdit == null }
            } catch (error: ComposeTimeoutException) {
                throw AssertionError("Queue save failed for $caseId (mutations=${fixture.api.queueMutations.size}, editorOpen=${fixture.controller.state.value.queueEdit != null})", error)
            }
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            assertEquals(item.previewAttachments, fixture.api.queueItems.single().previewAttachments)
            assertEquals("edit", fixture.api.queueMutations.single().action)
            assertTrue(fixture.api.sent.isEmpty()); assertTrue(fixture.api.delivered.isEmpty())
        } finally { fixture.close() }
    }
}
