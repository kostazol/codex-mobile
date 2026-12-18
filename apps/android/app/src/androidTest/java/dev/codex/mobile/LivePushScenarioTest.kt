package dev.codex.mobile

import android.app.NotificationManager
import androidx.concurrent.futures.await
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.runner.lifecycle.ActivityLifecycleMonitorRegistry
import androidx.test.runner.lifecycle.Stage
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import androidx.work.WorkInfo
import androidx.work.WorkManager
import java.io.File
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test

/** Opt-in only: real FCM delivery, synthetic source. No injected Firebase messages. */
class LivePushScenarioTest {
    @Test fun cloudEnrollmentAndBackgroundDeliveryOpenThePairedSession() = runBlocking {
        assumeTrue(InstrumentationRegistry.getArguments().getString("livePush") == "true")
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val app = instrumentation.targetContext
        app.startActivity(requireNotNull(app.packageManager.getLaunchIntentForPackage(app.packageName)))
        var activity: MainActivity? = null
        awaitCondition(15000) {
            instrumentation.runOnMainSync { activity = ActivityLifecycleMonitorRegistry.getInstance().getActivitiesInStage(Stage.RESUMED).filterIsInstance<MainActivity>().firstOrNull() }
            activity != null
        }
        val context = requireNotNull(activity)
        val device = UiDevice.getInstance(instrumentation)
        lateinit var controller: MobileController
        instrumentation.runOnMainSync { controller = ViewModelProvider(context)[MobileViewModel::class.java].controller }
        awaitCondition(15000) { controller.state.value.ready && controller.state.value.session != null }
        val saved = EncryptedStore(context).load()
        val session = requireNotNull(saved.session)
        val binding = requireNotNull(saved.pushUiBinding())
        val api = HttpApi(saved.serverUrl)
        suspend fun currentPairing(): Session {
            val current = EncryptedStore(context).load()
            val active = requireNotNull(current.session)
            assertEquals(saved.serverUrl, current.serverUrl)
            assertEquals(session.serverId, active.serverId)
            assertEquals(session.accountEpoch, active.accountEpoch)
            assertEquals(session.deviceId, active.deviceId)
            assertEquals("Permanent PC pairing must survive Push", session.refreshToken, active.refreshToken)
            return active
        }
        val clockConnection = java.net.URL(saved.serverUrl + "/healthz").openConnection() as java.net.HttpURLConnection
        clockConnection.connectTimeout = 5000; clockConnection.readTimeout = 5000
        val serverClockDeltaMs = try { clockConnection.date - System.currentTimeMillis() } finally { clockConnection.disconnect() }
        val manager = context.getSystemService(NotificationManager::class.java)
        val firebase = requireNotNull(api.pushClientConfiguration(currentPairing().accessToken))
        awaitCondition(15000) { PushStore.read(context, binding.profileId).firebase == firebase }
        assertTrue("Explicit live test BFF required", session.capabilities.push)
        assertTrue("Notification permission required", PushRuntime.permitted(context))
        manager.cancelAll()
        try {
            PushRuntime.enable(context, controller.state.value)
            val deadline = System.currentTimeMillis() + 85000
            while (!PushStore.read(context, binding.profileId).active && System.currentTimeMillis() < deadline) delay(500)
            assertTrue("FCM delivered enrollment challenge must be confirmed; registration error=" + PushStore.read(context, binding.profileId).error, PushStore.read(context, binding.profileId).active)
            assertTrue("Relay must confirm token possession", api.pushStatus(currentPairing().accessToken).active)
            assertEquals("Runtime configuration must belong to this exact saved pairing",
                api.pushClientConfiguration(currentPairing().accessToken), PushStore.read(context, binding.profileId).firebase)
            val seenBefore = PushStore.read(context, binding.profileId).seen.toSet()
            instrumentation.runOnMainSync { controller.select("chat-01") }
            awaitCondition(15000) { controller.state.value.selectedId == "chat-01" }
            assertTrue(device.pressHome())
            // The private fixture sends fixed completion/input events after this
            // production test operation. All three traverse Worker and Google.
            PushRuntime.sendTest(context, binding, PushStore.read(context, binding.profileId).intentId).join()
            val expected = setOf(context.getString(R.string.push_test) to context.getString(R.string.push_open_chat),
                "Synthetic push session" to context.getString(R.string.push_completed), "Synthetic push session" to context.getString(R.string.push_input))
            fun displayed() = manager.activeNotifications.map { it.notification.extras.getString("android.title") to it.notification.extras.getString("android.text") }.toSet()
            val receivedDeadline = System.currentTimeMillis() + 45000
            while (!displayed().containsAll(expected) && System.currentTimeMillis() < receivedDeadline) delay(500)
            val notices = displayed()
            val record = PushStore.read(context, binding.profileId)
            assertTrue("All three named native notifications must arrive from FCM while backgrounded; shown=${notices.size}, decoded=${record.seen.size}, enabled=${record.enabled}, permitted=${PushRuntime.permitted(context)}, serverClockDeltaMs=$serverClockDeltaMs", notices.containsAll(expected))
            println("Live FCM: nativeNotifications=${notices.size}, decoded=${record.seen.size}, serverClockDeltaMs=$serverClockDeltaMs")
            awaitCondition(15000) { PushStore.read(context, binding.profileId).seen.count { it !in seenBefore } == 3 }
            val postedEvents = PushStore.read(context, binding.profileId).seen.filterNot(seenBefore::contains)
            val workManager = WorkManager.getInstance(context)
            awaitCondition(30000) {
                postedEvents.all { eventId ->
                    val tag = pushReceiptEventTag(record.intentId, record.bindingId, eventId)
                    val work = workManager.getWorkInfosByTag(tag).await()
                    PushReceiptStage.entries.all { stage ->
                        work.any { it.state == WorkInfo.State.SUCCEEDED && stage.workTag in it.tags }
                    }
                }
            }
            instrumentation.runOnMainSync {
                assertFalse("Receipts must reach the server before opening the app",
                    ActivityLifecycleMonitorRegistry.getInstance().getActivitiesInStage(Stage.RESUMED).contains(context))
            }
            assertEquals("Receipts must reach the server before opening the target chat", "chat-01", controller.state.value.selectedId)
            println("Live FCM: received and posted receipt HTTP 204 verified for ${postedEvents.size} events")
            currentPairing()
            assertTrue(device.openNotification())
            val inputTitle = context.getString(R.string.push_input)
            assertTrue(device.wait(Until.hasObject(By.text(inputTitle)), 8000))
            assertTrue(device.takeScreenshot(File(context.getExternalFilesDir(null), "live-push-notification.png")))
            device.findObject(By.text(inputTitle)).click()
            awaitCondition(15000) { controller.state.value.selectedId == "chat-02" }
            currentPairing()
            assertEquals(saved.drafts, EncryptedStore(context).load().drafts)
            val original = PushStore.read(context, binding.profileId)
            PushRuntime.disable(context, binding).join()
            PushRuntime.enable(context, binding).join()
            awaitCondition(85000) { PushStore.read(context, binding.profileId).active }
            assertTrue("Re-enrollment must rotate the local notification key", original.key != PushStore.read(context, binding.profileId).key)
            assertTrue(api.pushStatus(currentPairing().accessToken).active)
            PushRuntime.disable(context, binding).join()
            awaitCondition(85000) { !PushStore.read(context, binding.profileId).disablePending }
            assertFalse("Worker revocation must be observed", api.pushStatus(currentPairing().accessToken).active)
        } finally {
            runCatching { api.pushAction(currentPairing().accessToken, "disable") }
            PushRuntime.disable(context, binding).join()
            manager.cancelAll()
            instrumentation.runOnMainSync { context.finish() }
        }
    }

    private suspend fun awaitCondition(timeoutMs: Long, condition: suspend () -> Boolean) {
        val deadline = System.currentTimeMillis() + timeoutMs
        while (!condition() && System.currentTimeMillis() < deadline) delay(100)
        assertTrue("Native app state must arrive within ${timeoutMs}ms", condition())
    }
}
