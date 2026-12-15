package dev.codex.mobile

import android.os.Build
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.text.TextLayoutResult
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import kotlinx.coroutines.runBlocking
import java.io.File
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

class QueueScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun queue() = runBlocking { kotlinx.coroutines.delay(400); val state = saved(); HttpApi(state.serverUrl).queue(state.session!!.accessToken, "chat-01").body!! }
    private fun history() = runBlocking { val state = saved(); HttpApi(state.serverUrl).history(state.session!!.accessToken, "chat-01").body!! }
    private fun activity() = runBlocking { val state = saved(); HttpApi(state.serverUrl).activity(state.session!!.accessToken, "chat-01").body!! }
    private fun waitTag(tag: String) = compose.waitUntil(15000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }
    private fun clickReady(tag: String) { compose.waitUntil(15000) { runCatching { compose.onNodeWithTag(tag).assertIsEnabled() }.isSuccess }; compose.onNodeWithTag(tag).performClick() }
    private fun actions(id: String) {
        compose.onNodeWithTag("queue-list").performScrollToNode(hasTestTag("queue-more-$id"))
        clickReady("queue-more-$id")
    }
    @Test fun activeFollowupsRemainEditableOrderedAndSurviveRecreation() {
        waitTag("draft-input")
        for (text in listOf("Queue A", "Queue B")) {
            compose.onNodeWithTag("draft-input").performTextReplacement(text)
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.waitUntil(15000) { saved().drafts["chat-01"].isNullOrEmpty() && saved().pendingCommands.isEmpty() }
        }
        compose.waitUntil(15000) { queue().items.size == 2 }
        val initial = queue()
        val rows = initial.items
        assertEquals("codex", initial.source)
        assertEquals(listOf("Queue A", "Queue B"), rows.map { it.message.text })
        assertTrue(rows.all { it.state == "queued" })
        assertFalse(saved().snapshots["chat-01"]?.page?.turns.orEmpty().flatMap { it.messages }.any { it.text == "Queue A" || it.text == "Queue B" })
        assertFalse(history().turns.flatMap { it.messages }.any { it.role == "user" && it.text in listOf("Queue A", "Queue B") })
        waitTag("queue-list")
        compose.onNodeWithTag("queue-header").assertDoesNotExist()
        actions(rows[1].id)
        compose.onNodeWithTag("queue-pause").assertDoesNotExist()
        compose.onNodeWithTag("queue-resume").assertDoesNotExist()
        clickReady("queue-up-${rows[1].id}")
        compose.waitUntil(15000) { queue().items.first().id == rows[1].id }
        val independentDraft = "Independent queue scenario draft"
        compose.onNodeWithTag("draft-input").performTextReplacement(independentDraft)
        compose.waitUntil(5000) { saved().drafts["chat-01"] == independentDraft }
        actions(rows[1].id)
        clickReady("queue-edit-${rows[1].id}")
        compose.onNodeWithTag("draft-input").assertIsDisplayed().assertTextEquals("Queue B")
        assertEquals(independentDraft, saved().drafts["chat-01"])
        if (InstrumentationRegistry.getArguments().getString("recordedDictation") == "true") {
            val beforeDictation = queue().items
            compose.onNodeWithTag("voice-input").assertIsEnabled().performClick()
            compose.waitUntil(10000) {
                runCatching { compose.onNodeWithTag("voice-duration").fetchSemanticsNode().config[SemanticsProperties.StateDescription].substringBefore(' ').toLong() >= 300 }.getOrDefault(false)
            }
            compose.onNodeWithTag("voice-finish").assertIsEnabled().performClick()
            compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals("Queue B Synthetic dictated text.") }.isSuccess }
            assertEquals("Dictation changes only the local queued editor until Save", beforeDictation, queue().items)
            assertEquals("Dictation must not touch the independent draft", independentDraft, saved().drafts["chat-01"])
            assertTrue(saved().pendingCommands.isEmpty())
            assertFalse(history().turns.flatMap { it.messages }.any { it.role == "user" && it.text == "Queue B Synthetic dictated text." })
        }
        compose.onNodeWithTag("draft-input").performTextReplacement("Queue B edited")
        compose.onNodeWithTag("send-message").assertContentDescriptionEquals("Save queued message").assertIsEnabled().performClick()
        compose.waitUntil(15000) { queue().items.first().message.text == "Queue B edited" }
        compose.onNodeWithTag("draft-input").assertTextEquals(independentDraft)
        assertEquals(independentDraft, saved().drafts["chat-01"])
        compose.onNodeWithTag("draft-input").performTextReplacement("")
        compose.waitUntil(5000) { saved().drafts["chat-01"].isNullOrEmpty() }
        compose.activityRule.scenario.recreate()
        waitTag("queue-list")
        val recreated = queue()
        assertEquals(listOf("Queue B edited", "Queue A"), recreated.items.map { it.message.text })
        assertEquals("codex", recreated.source)
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        clearKnownLauncherDialog(compose.activity, device, "mobile-queue")
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "mobile-queue.png")))
        compose.onNodeWithTag("draft-input").performClick().performTextReplacement("Queue keyboard draft\nSecond line")
        compose.waitUntil(5000) {
            if (Build.VERSION.SDK_INT >= 30) compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true else true
        }
        compose.waitForIdle()
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "mobile-queue-keyboard.png")))
        compose.onNodeWithTag("queue-list").assertIsDisplayed()
        compose.onNodeWithTag("draft-input").assertIsDisplayed().assertIsEnabled().assertTextEquals("Queue keyboard draft\nSecond line")
        compose.onNodeWithTag("send-message").assertIsDisplayed().assertIsEnabled()
        val density = compose.activity.resources.displayMetrics.density
        val send = compose.onNodeWithTag("send-message").fetchSemanticsNode().boundsInWindow
        val editor = compose.onNodeWithTag("draft-input").fetchSemanticsNode().boundsInWindow
        val shell = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInWindow
        val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInWindow
        val queueToggle = compose.onNodeWithTag("queue-list").fetchSemanticsNode().boundsInWindow
        assertTrue("Send must retain its complete 48dp target, actual=$send", send.width >= 48f * density - 1f && send.height >= 48f * density - 1f)
        assertTrue("Send must fit wholly inside the visible composer, send=$send shell=$shell", send.left >= shell.left - 1f && send.right <= shell.right + 1f && send.top >= shell.top - 1f && send.bottom <= shell.bottom + 1f)
        val textLayouts = mutableListOf<TextLayoutResult>()
        compose.onNodeWithTag("draft-input").performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(textLayouts) }
        val textLayout = textLayouts.single()
        assertEquals("The draft must lay out both lines", 2, textLayout.lineCount)
        assertTrue("Both draft lines must remain fully visible above the controls, editor=$editor textHeight=${textLayout.size.height} send=$send", editor.height + 1f >= textLayout.size.height && editor.bottom <= send.top + 1f)
        assertTrue("Queue controls must remain below the floating header, queue=$queueToggle header=$header", queueToggle.top >= header.bottom - 1f && queueToggle.height >= 48f * density - 1f)
        if (Build.VERSION.SDK_INT >= 30) {
            val imeTop = compose.activity.windowManager.currentWindowMetrics.bounds.height() - compose.activity.window.decorView.rootWindowInsets.getInsets(android.view.WindowInsets.Type.ime()).bottom
            assertTrue("Composer and its Send target must remain above the IME, shell=$shell send=$send imeTop=$imeTop", shell.bottom <= imeTop + 1f && send.bottom <= imeTop + 1f)
        }
        device.waitForIdle()
        device.pressBack()
        device.waitForIdle()
        compose.waitUntil(5000) {
            if (Build.VERSION.SDK_INT >= 30) compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == false else true
        }
        compose.onNodeWithTag("draft-input").performTextReplacement("")
        compose.waitUntil(5000) { saved().drafts["chat-01"].isNullOrEmpty() }
        assertEquals("Native Send now must steer without requiring Stop", "running", activity().phase)
        assertTrue("The source must advertise Send now for the selected queued item", queue().items.single { it.id == rows[1].id }.canSendNow)
        val sendTag = "queue-send-now-${rows[1].id}"
        actions(rows[1].id)
        compose.onNodeWithTag(sendTag).assertIsDisplayed()
        val target = compose.onNodeWithTag(sendTag).fetchSemanticsNode().boundsInRoot
        assertTrue("Queued Send now keeps its whole 48dp target", target.height >= 48 * density - 1 && target.width >= 48 * density - 1)
        clickReady(sendTag)
        compose.waitUntil(15000) { queue().items.map { it.id } == listOf(rows[0].id) }
        compose.waitUntil(15000) { history().turns.flatMap { it.messages }.count { it.role == "user" && it.text == "Queue B edited" } == 1 }
        assertEquals("Sending now must not interrupt the active session", "running", activity().phase)
        assertEquals("Queue A", queue().items.single().message.text)
        assertEquals(1, history().turns.flatMap { it.messages }.count { it.role == "user" && it.text == "Queue B edited" })
        for (row in queue().items) {
            actions(row.id)
            clickReady("queue-remove-${row.id}")
            compose.waitUntil(15000) { queue().items.none { it.id == row.id } }
        }
        compose.onNodeWithTag("draft-input").performTextReplacement("Remember this private draft")
        compose.waitUntil(10000) { saved().drafts["chat-01"] == "Remember this private draft" }
    }
}
