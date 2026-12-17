package dev.codex.mobile

import androidx.compose.runtime.mutableStateOf
import androidx.compose.foundation.layout.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicReference
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** These shipped children mount without a controller, API, store or full ScreenState. */
class ChildUiPortsScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private fun capture(name: String, calls: List<String>, failed: Boolean = false) {
        val directory = compose.activity.getExternalFilesDir(null)!!
        val suffix = if (failed) "$name-failure" else name
        File(directory, "child-ui-$suffix.txt").writeText("syntheticActionCount=${calls.size}\n")
        UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).takeScreenshot(File(directory, "child-ui-$suffix.png"))
    }

    @Test fun narrowVoiceControlsKeepActionsAndConsultTheLiveOwnerBeforeDisposal() {
        val target = DictationTarget("synthetic-chat")
        val initial = DictationUiState(UiConnection("https://old.example.invalid", "server", "account"), target.threadId, null, target, true)
        val current = AtomicReference(initial)
        val calls = CopyOnWriteArrayList<String>()
        val ui = mutableStateOf(initial); val visible = mutableStateOf(true)
        val recording = mutableStateOf(RecordedDictationState(target, "recorded", durationMs = 500))
        val actions = object : DictationUiActions {
            override fun currentDictationUi() = current.get()
            override fun startMainDictation() { calls += "main" }
            override fun startQuestionDictation(questionId: String, turnId: String) { calls += "question" }
            override fun cancelRecordedDictation() { calls += "cancel"; current.set(current.get().copy(recordedTarget = null)) }
            override fun finishRecordedDictation() { calls += "finish" }
            override fun sendRecordedDictation() { calls += "send" }
            override fun retryRecordedDictation() { calls += "retry" }
            override fun recordedDictationError(message: String, questionId: String?, turnId: String?, queueItemId: String?, queueEditContextId: String?) { calls += "error" }
        }
        try {
            compose.setFixtureContent { ChatTheme("dark") { Column(Modifier.fillMaxSize().safeDrawingPadding()) { if (visible.value) {
                rememberRecordedDictationActions(ui.value, actions, enabled = false)
                RecordedDictationControls(recording.value, actions)
            } } } }
            compose.onNodeWithTag("voice-stop").assertIsEnabled().performClick()
            compose.onNodeWithTag("voice-finish").assertIsEnabled().performClick()
            assertEquals(listOf("finish", "send"), calls.toList())
            compose.runOnIdle { recording.value = recording.value.copy(phase = "error", error = "Synthetic retry", canRetry = true) }
            compose.onNodeWithText("Synthetic retry").assertIsDisplayed()
            compose.onNodeWithTag("voice-retry").assertIsEnabled().performClick()
            assertEquals(listOf("finish", "send", "retry"), calls.toList())
            capture("voice-actions", calls)
            compose.runOnIdle {
                // The mounted owner is still old; the command owner has already changed.
                current.set(initial.copy(connection = initial.connection.copy(origin = "https://new.example.invalid")))
                visible.value = false
            }
            compose.waitForIdle(); assertFalse(calls.contains("cancel"))
            compose.runOnIdle { ui.value = current.get(); visible.value = true }
            compose.waitForIdle()
            compose.runOnIdle { visible.value = false }
            compose.waitForIdle(); assertEquals(1, calls.count { it == "cancel" })
        } catch (failure: Throwable) { runCatching { capture("voice", calls, true) }; throw failure }
    }

    @Test fun narrowMediaPreviewKeepsTheExactFileTextRetryAndCloseActions() {
        val target = MessageMediaTarget("synthetic-chat", "turn", "message", "file")
        val owner = MessageMediaUiOwner(UiConnection("https://owner.example.invalid", "server", "account"), target.threadId, target, true)
        val attachment = MessageAttachment("file", "native-item", "synthetic.txt", "file", "text/plain", true)
        val body = MessageMediaBody("Exact synthetic preview text".toByteArray(), "text/plain")
        val ui = mutableStateOf(MessageMediaUiState(owner, mapOf(target to MessageMediaState(body = body)), "dark", attachment))
        val calls = CopyOnWriteArrayList<String>()
        val actions = object : MessageMediaUiActions {
            override fun currentMessageMediaOwner() = ui.value.owner
            override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) { calls += "request:$turnId:$messageId:$attachmentId" }
            override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) { calls += "release:$turnId:$messageId:$attachmentId" }
            override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) { calls += "retry:$turnId:$messageId:$attachmentId" }
            override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) { calls += "preview:$turnId:$messageId:$attachmentId" }
            override fun closeMessagePreview() { calls += "close" }
        }
        try {
            compose.setFixtureContent { ChatTheme("dark") { MessageAttachmentPreview(ui.value, actions) } }
            compose.waitUntil(5000) { compose.onAllNodesWithTag("message-file-text").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("message-file-text").assertTextEquals("Exact synthetic preview text")
            assertTrue(calls.isEmpty()); capture("media-preview", calls)
            compose.runOnIdle { ui.value = ui.value.copy(messageMedia = mapOf(target to MessageMediaState(error = "Synthetic read failure"))) }
            compose.onNodeWithTag("message-media-retry").assertIsEnabled().performClick()
            compose.onNodeWithTag("message-media-close").assertIsEnabled().performClick()
            assertEquals(listOf("retry:turn:message:file", "close"), calls.toList())
        } catch (failure: Throwable) { runCatching { capture("media", calls, true) }; throw failure }
    }

    @Test fun narrowPushSettingsRetainEnableRecoveryTestAndSystemActions() {
        val ui = mutableStateOf(PushSettingsUiState(available = true, enabled = false, permitted = true, error = false, active = false))
        val calls = CopyOnWriteArrayList<String>()
        val actions = object : PushSettingsUiActions {
            override fun setEnabled(enabled: Boolean) { calls += "enable:$enabled"; ui.value = ui.value.copy(enabled = enabled) }
            override fun retry() { calls += "retry" }
            override fun sendTest() { calls += "test" }
            override fun openSystemSettings() { calls += "settings" }
            override fun openChannelSettings(channel: PushChannel) { calls += "channel:${channel.id}" }
        }
        try {
            compose.setFixtureContent { ChatTheme("dark") { Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp)) { PushSettings(ui.value, actions) } } }
            compose.onNodeWithTag("push-enabled").assertIsOff().assertIsEnabled().performClick()
            compose.onNodeWithTag("push-enabled").assertIsOn()
            compose.onNodeWithTag("push-send-test").assertIsNotEnabled()
            compose.onNodeWithTag("push-retry").assertDoesNotExist()
            compose.runOnIdle { ui.value = ui.value.copy(error = true) }
            compose.onNodeWithTag("push-retry").assertIsEnabled().performClick()
            compose.runOnIdle { ui.value = ui.value.copy(active = true) }
            compose.onNodeWithTag("push-retry").assertDoesNotExist()
            compose.onNodeWithTag("push-send-test").assertIsEnabled().performClick()
            compose.runOnIdle { ui.value = ui.value.copy(channels = PushChannelState(completed = false)) }
            compose.onNodeWithTag("push-retry").assertDoesNotExist()
            compose.onNodeWithTag("push-send-test").assertIsNotEnabled()
            compose.onNodeWithTag("push-channel-warning").assertExists()
            compose.onNodeWithTag("push-channel-work-completed").assertIsEnabled().performClick()
            compose.onNodeWithTag("push-channel-input-required").assertDoesNotExist()
            compose.runOnIdle { ui.value = ui.value.copy(channels = PushChannelState(input = false)) }
            compose.onNodeWithTag("push-send-test").assertIsEnabled()
            compose.onNodeWithTag("push-channel-input-required").assertIsEnabled().performClick()
            compose.onNodeWithTag("push-channel-work-completed").assertDoesNotExist()
            compose.runOnIdle { ui.value = ui.value.copy(channels = PushChannelState()) }
            compose.runOnIdle { ui.value = ui.value.copy(deliveryProblem = true) }
            compose.onNodeWithTag("push-delivery-warning").assertExists()
            compose.onNodeWithTag("push-retry").assertDoesNotExist()
            compose.onNodeWithTag("push-send-test").assertIsEnabled()
            compose.runOnIdle { ui.value = ui.value.copy(deliveryProblem = false) }
            compose.onNodeWithTag("push-delivery-warning").assertDoesNotExist()
            capture("push-actions", calls)
            compose.runOnIdle { ui.value = ui.value.copy(active = false, error = false, registrationRequired = true) }
            compose.onNodeWithTag("push-retry").assertIsEnabled()
            compose.runOnIdle { ui.value = ui.value.copy(permitted = false) }
            compose.onNodeWithTag("push-retry").assertDoesNotExist()
            compose.onNodeWithTag("push-send-test").assertIsNotEnabled()
            compose.onNodeWithTag("push-system-settings").assertIsEnabled().performClick()
            compose.onNodeWithTag("push-enabled").assertIsEnabled().performClick()
            assertEquals(listOf("enable:true", "retry", "test", "channel:work-completed", "channel:input-required", "settings", "enable:false"), calls.toList())
            compose.runOnIdle { ui.value = ui.value.copy(available = false) }
            compose.onNodeWithTag("push-enabled").assertIsNotEnabled()
        } catch (failure: Throwable) { runCatching { capture("push", calls, true) }; throw failure }
    }
}
