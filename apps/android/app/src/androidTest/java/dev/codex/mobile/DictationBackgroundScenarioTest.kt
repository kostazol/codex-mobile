package dev.codex.mobile

import android.app.Notification
import android.app.NotificationManager
import android.os.SystemClock
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

/** Virtual microphone capture through the production Activity and synthetic authenticated BFF. */
class DictationBackgroundScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun recordingContinuesThroughRecentsAndHomeAndNotificationStopTranscribes() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val device = UiDevice.getInstance(instrumentation)
        val activity = compose.activity
        val notifications = activity.getSystemService(NotificationManager::class.java)
        val controller = compose.runOnIdle { ViewModelProvider(activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        val before = controller.state.value
        val threadId = requireNotNull(before.selectedId)
        val originalDraft = before.draft
        val expected = listOf(originalDraft.trimEnd(), "Synthetic dictated text.").filter { it.isNotEmpty() }.joinToString(" ")
        var shadeOpen = false
        fun notice() = notifications.activeNotifications.singleOrNull { it.notification.channelId == "dictation-recording" }
        fun recordingDuration() = controller.state.value.recordedDictation?.takeIf { it.phase == "recording" }?.durationMs ?: 0
        fun lifecycleAtLeast(state: Lifecycle.State, focused: Boolean = false): Boolean {
            var current = false
            instrumentation.runOnMainSync {
                current = activity.lifecycle.currentState.isAtLeast(state) && (!focused || activity.hasWindowFocus())
            }
            return current
        }
        fun returnToActivity() {
            val component = activity.componentName.flattenToShortString()
            val result = device.executeShellCommand(
                "am start -W -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -f 0x30000000 -n $component"
            )
            assertFalse(result, result.contains("Error:"))
            await("The same Activity is resumed and focused") { lifecycleAtLeast(Lifecycle.State.RESUMED, focused = true) }
        }

        try {
            clearKnownLauncherDialog(activity, device, "dictation-background")
            compose.onNodeWithTag("voice-input").assertIsEnabled().performClick()
            await("Initial microphone samples") { recordingDuration() >= 300 }
            val beforeRecents = recordingDuration()
            assertTrue("Dispatch the system Recents action", device.pressRecentApps())
            // The overview can keep the underlying Activity resumed during its preview.
            await("Microphone samples continue after the Recents action") { recordingDuration() >= beforeRecents + 500 }
            // Settle Quickstep before pressing Home. It can otherwise keep the
            // preview transition active and consume Home without stopping us.
            returnToActivity()
            val beforeHome = recordingDuration()
            assertTrue("Returning from Recents preserves the recording", beforeHome >= beforeRecents + 500)
            assertTrue("Home must open", device.pressHome())
            await("Home stops the Activity") { !lifecycleAtLeast(Lifecycle.State.STARTED) }
            val atHome = recordingDuration()
            assertTrue("Home preserves the recording", atHome >= beforeHome)
            await("Microphone samples continue while the Activity is stopped") { recordingDuration() >= atHome + 500 }
            assertFalse(lifecycleAtLeast(Lifecycle.State.STARTED))

            await("The recording notification is posted") { notice() != null }
            val recordingNotice = requireNotNull(notice())
            val notification = recordingNotice.notification
            assertTrue("The recording notification is ongoing", recordingNotice.isOngoing)
            assertTrue("The notification belongs to a foreground service", notification.flags and Notification.FLAG_FOREGROUND_SERVICE != 0)
            val title = requireNotNull(notification.extras.getCharSequence(Notification.EXTRA_TITLE)).toString()
            shadeOpen = device.openNotification()
            assertTrue("Notification shade must open", shadeOpen)
            assertTrue("The recording notification is visible in the shade", device.wait(Until.hasObject(By.text(title)), 8000))
            requireNotNull(notification.actions).single().actionIntent.send()
            await("Notification Stop resolves the original draft in the background") {
                val state = controller.state.value
                state.selectedId == threadId && state.recordedDictation == null && state.draft == expected
            }
            assertFalse(lifecycleAtLeast(Lifecycle.State.STARTED))
            await("Stop removes the foreground recording notification") { notice() == null }
            val stored = EncryptedStore(activity)
            await("The editable original draft is saved") { runBlocking { stored.load().drafts[threadId] } == expected }
            val saved = runBlocking { stored.load() }
            assertTrue("Stopping does not create a pending message", saved.pendingCommands.isEmpty())
            val api = HttpApi(saved.serverUrl)
            val token = requireNotNull(saved.session).accessToken
            runBlocking {
                assertFalse(requireNotNull(api.queue(token, threadId).body).items.any { it.message.text == expected })
                assertFalse(requireNotNull(api.history(token, threadId).body).turns.flatMap { it.messages }.any { it.role == "user" && it.text == expected })
            }

            assertTrue("Notification shade must close", device.pressBack())
            shadeOpen = false
            returnToActivity()
            compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals(expected)
        } finally {
            if (shadeOpen) device.pressBack()
            instrumentation.runOnMainSync {
                controller.cancelRecordedDictation()
                controller.draft(originalDraft)
            }
            await("The original fixture draft is restored") { runBlocking { EncryptedStore(activity).load().drafts[threadId].orEmpty() } == originalDraft }
        }
    }

    private fun await(message: String, condition: () -> Boolean) {
        val deadline = SystemClock.uptimeMillis() + 15000
        while (!condition()) {
            assertTrue(message, SystemClock.uptimeMillis() < deadline)
            SystemClock.sleep(25)
        }
    }
}
