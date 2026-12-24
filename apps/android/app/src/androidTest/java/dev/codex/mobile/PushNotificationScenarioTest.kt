package dev.codex.mobile

import android.app.Notification
import android.app.NotificationManager
import android.app.NotificationChannel
import android.content.ContextWrapper
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.click
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.performTouchInput
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.By
import androidx.test.uiautomator.Until
import androidx.work.WorkManager
import java.io.File
import java.time.LocalDate
import java.time.LocalTime
import java.time.ZoneId
import java.util.Base64
import java.util.UUID
import javax.crypto.Cipher
import javax.crypto.spec.SecretKeySpec
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Native receiving/rendering/tap test; it does not pretend to verify FCM transport. */
class PushNotificationScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private fun tapIndividualNotification(device: UiDevice, title: String) {
        val childTitle = By.res("android:id/title").text(title)
        assertTrue("Notification title must be visible", device.wait(Until.hasObject(By.text(title)), 8000))
        if (!device.wait(Until.hasObject(childTitle), 1000)) {
            // Android can group retained notifications asynchronously. Its
            // summary uses its own title view and opens the app launcher.
            // Expand that group before touching the actual notification row.
            val summary = requireNotNull(device.findObject(By.res("com.android.systemui:id/notification_title").text(title)))
            val expand = generateSequence(summary) { it.parent }.mapNotNull { ancestor ->
                ancestor.findObject(By.res("android:id/expand_button"))
                    ?: ancestor.findObject(By.res("com.android.systemui:id/expand_button"))
            }.firstOrNull { it.isEnabled && !it.visibleBounds.isEmpty }
            assertNotNull("Grouped notification must expose its expansion control", expand)
            requireNotNull(expand).click()
        }
        assertTrue("Individual notification must be visible after expansion", device.wait(Until.hasObject(childTitle), 8000))
        val label = requireNotNull(device.findObject(childTitle))
        val action = generateSequence(label) { it.parent }.firstOrNull { it.isClickable && it.isEnabled && !it.visibleBounds.isEmpty }
        assertNotNull("Individual notification must expose an enabled row action", action)
        requireNotNull(action).click()
    }

    @Test fun resolvedChatNotificationsCancelExactlyAndStayRetiredWhenDeliveryIsLate() = runBlocking {
        val context = compose.activity
        val controller = compose.runOnIdle { ViewModelProvider(context)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.ready && controller.state.value.session != null }
        val saved = EncryptedStore(context).load()
        val session = requireNotNull(saved.session)
        val profile = requireNotNull(saved.pushUiBinding())
        val prior = PushStore.read(context, profile.profileId)
        val manager = context.getSystemService(NotificationManager::class.java)
        val binding = "d".repeat(64)
        val key = ByteArray(32) { 19 }
        val now = System.currentTimeMillis()
        val original = PushPayload(1, "input", "push-lifecycle-chat", UUID.randomUUID().toString(), session.serverId,
            now + 180_000, "Lifecycle fixture", now, "turn-first", "question-first", accountEpoch = session.accountEpoch)
        val second = original.copy(eventId = UUID.randomUUID().toString(), questionId = "question-second")
        val late = original.copy(eventId = UUID.randomUUID().toString(), questionId = "question-late", occurredAt = now + 2)
        val racing = original.copy(eventId = UUID.randomUUID().toString(), questionId = "question-racing", occurredAt = now + 2)
        val other = original.copy(threadId = "push-lifecycle-other", eventId = UUID.randomUUID().toString())
        val completed = original.copy(kind = "completed", questionId = null, turnId = "turn-completed",
            eventId = completionPushEventId(requireNotNull(original.threadId), "turn-completed"))
        val newerCompletion = completed.copy(turnId = "turn-later", eventId = completionPushEventId(requireNotNull(original.threadId), "turn-later"))
        val test = original.copy(kind = "test", threadId = null, questionId = null, turnId = null, eventId = UUID.randomUUID().toString())
        fun dismiss(value: PushPayload) = value.copy(kind = "dismiss", questionId = null, turnId = null,
            eventId = pushDismissEventId(value.eventId), targetEventId = value.eventId)
        fun envelope(value: PushPayload): Map<String, String> {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding").apply {
                init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"))
                updateAAD("codex-mobile-push-v1:$binding:${value.eventId}".encodeToByteArray())
            }
            val sealed = Base64.getUrlEncoder().withoutPadding().encodeToString(cipher.iv + cipher.doFinal(WireJson.encodeToString(value).encodeToByteArray()))
            return mapOf("kind" to "event", "bindingId" to binding, "eventId" to value.eventId, "sealed" to sealed)
        }
        suspend fun deliver(value: PushPayload, allowed: Boolean = true): List<PushReceiptWork> {
            val receipts = mutableListOf<PushReceiptWork>()
            PushRuntime.received(context, envelope(value), canPost = { allowed && PushRuntime.permitted(it) },
                defer = { fail("Lifecycle event was unexpectedly deferred") }, handoff = { receipts += it; true })
            return receipts
        }
        fun visible(value: PushPayload) = manager.activeNotifications.any { it.tag == profile.profileId && it.id == value.eventId.hashCode() }
        try {
            assertTrue(PushRuntime.permitted(context))
            PushStore.update(context, profile.profileId) { PushRecord(true, saved.serverUrl, session.serverId, session.deviceId,
                Base64.getUrlEncoder().withoutPadding().encodeToString(key), "host", binding, active = true, intentId = "lifecycle-test") }
            listOf(original, second, other, completed, newerCompletion, test).forEach { deliver(it) }
            compose.waitUntil(5000) { listOf(original, second, other, completed, newerCompletion, test).all(::visible) }
            val initial = manager.activeNotifications.single { it.tag == profile.profileId && it.id == original.eventId.hashCode() }
            assertEquals(0, initial.notification.flags and Notification.FLAG_AUTO_CANCEL)
            val pending = QuestionPage(1, requireNotNull(original.threadId), listOf(
                Question("question-first", "turn-first", "First?", listOf("Yes")),
                Question("question-second", "turn-first", "Second?", listOf("Yes"))),
                revision = "pending", observedAt = now + 1, canAnswer = true)
            PushRuntime.questionsObserved(context, profile, session.accountEpoch, pending).join()
            assertTrue(visible(original)); assertTrue(visible(second))
            PushRuntime.questionAnswered(context, profile, session.accountEpoch, requireNotNull(original.threadId), "question-first", "turn-first").join()
            compose.waitUntil(5000) { !visible(original) }
            assertTrue(visible(second)); assertTrue(visible(other))
            PushRuntime.messageAccepted(context, profile, session.accountEpoch, requireNotNull(completed.threadId), listOf("turn-completed")).join()
            compose.waitUntil(5000) { !visible(completed) }
            assertTrue(visible(newerCompletion)); assertTrue(visible(test))

            assertEquals(listOf(PushReceiptStage.Received), deliver(dismiss(late), allowed = false).map { it.stage })
            assertEquals(listOf(PushReceiptStage.Received), deliver(late).map { it.stage })
            assertFalse(visible(late))
            assertFalse(late.eventId in PushStore.read(context, profile.profileId).seen)

            // A foreign-account control cannot retire the still pending input.
            assertTrue(deliver(dismiss(second).copy(accountEpoch = "foreign-account"), allowed = false).isEmpty())
            assertTrue(visible(second))
            assertEquals(listOf(PushReceiptStage.Received), deliver(dismiss(second), allowed = false).map { it.stage })
            compose.waitUntil(5000) { !visible(second) }
            assertTrue(visible(other)); assertTrue(visible(test))
            assertFalse(visible(dismiss(second)))
            assertEquals(listOf(PushReceiptStage.Received), deliver(second).map { it.stage })
            assertFalse(visible(second))

            // Deliberately do not wait for Android to expose the accepted post
            // before receiving the control. The bounded recheck must remove it.
            // It is newer than the previous observation and still pending.
            PushRuntime.questionsObserved(context, profile, session.accountEpoch, pending.copy(
                questions = pending.questions + Question("question-racing", "turn-first", "Racing?", listOf("Yes")),
                revision = "racing", observedAt = now + 2)).join()
            assertEquals(listOf(PushReceiptStage.Received, PushReceiptStage.Posted), deliver(racing).map { it.stage })
            assertEquals(listOf(PushReceiptStage.Received), deliver(dismiss(racing), allowed = false).map { it.stage })
            delay(2500)
            assertFalse(visible(racing))
        } finally {
            listOf(original, second, other, late, racing, completed, newerCompletion, test).forEach { manager.cancel(profile.profileId, it.eventId.hashCode()) }
            PushStore.update(context, profile.profileId) { prior }
        }
    }

    @Test fun aTemporaryInitialStateReadFailureStagesOnlyTheBoundedEncryptedEnvelope() = runBlocking {
        val context = compose.activity
        val controller = compose.runOnIdle { ViewModelProvider(context)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.ready && controller.state.value.session != null }
        val saved = EncryptedStore(context).load(); val session = requireNotNull(saved.session)
        val profileId = requireNotNull(saved.pushUiBinding()).profileId
        val prior = PushStore.read(context, profileId)
        val binding = "c".repeat(64); val key = ByteArray(32) { 11 }
        val payload = PushPayload(1, "completed", "chat-02", "synthetic-state-retry-${System.currentTimeMillis()}", session.serverId,
            System.currentTimeMillis() + 180_000, "Synthetic state read retry")
        fun encrypted(value: PushPayload): String {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding").apply {
                init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES")); updateAAD("codex-mobile-push-v1:$binding:${value.eventId}".toByteArray())
            }
            return Base64.getUrlEncoder().withoutPadding().encodeToString(cipher.iv + cipher.doFinal(WireJson.encodeToString(value).toByteArray()))
        }
        val data = mapOf("kind" to "event", "bindingId" to binding, "eventId" to payload.eventId, "sealed" to encrypted(payload))
        val manager = context.getSystemService(NotificationManager::class.java)
        var deferred: PushPostRetry? = null
        try {
            assertTrue(PushRuntime.permitted(context))
            PushStore.update(context, profileId) { PushRecord(true, saved.serverUrl, session.serverId, session.deviceId,
                Base64.getUrlEncoder().withoutPadding().encodeToString(key), "host", binding, active = true, intentId = "initial-read") }
            PushRuntime.received(context, data, post = { _, _ -> fail("State read failure reached posting") }, read = { throw java.io.IOException("Synthetic initial read refusal") }, defer = { retry ->
                assertNull("A failed first read cannot invent an intent fence", retry.intentId)
                assertEquals(data, retry.deliveryData()); deferred = retry
                PushRuntime.scheduleLocalPost(context, retry)
            })
            val retry = requireNotNull(deferred)
            assertFalse(androidx.work.WorkManager.getInstance(context).getWorkInfosForUniqueWork(retry.workName()).get(5, java.util.concurrent.TimeUnit.SECONDS).isEmpty())
            compose.waitUntil(30_000) { manager.activeNotifications.any { it.id == payload.eventId.hashCode() } && payload.eventId in PushStore.read(context, profileId).seen }
            assertEquals(1, manager.activeNotifications.count { it.id == payload.eventId.hashCode() })
            assertEquals(1, PushStore.read(context, profileId).seen.count { it == payload.eventId })
            var reads = 0; var captured: PushPostRetry? = null
            PushRuntime.received(context, data, read = { if (++reads == 2) throw java.io.IOException("Synthetic later read refusal") else PushStore.read(it, profileId) }, defer = { captured = it })
            assertEquals("initial-read", requireNotNull(captured).intentId)
            val current = PushStore.read(context, profileId)
            assertTrue(PushRuntime.retryNotification(context, retry, read = { current.copy(serverId = "foreign-server") }, post = { _, _ -> fail("Unknown-intent retry crossed pairing") }))
            val tampered = retry.copy(sealed = (if (retry.sealed.first() == 'A') "B" else "A") + retry.sealed.drop(1))
            assertTrue(runCatching { PushRuntime.retryNotification(context, tampered) }.exceptionOrNull() is InvalidPushEvent)
            assertTrue(runCatching { PushRuntime.retryNotification(context, retry.copy(sealed = encrypted(payload.copy(expiresAt = System.currentTimeMillis() - 1)))) }.exceptionOrNull() is InvalidPushEvent)
            assertTrue(runCatching { PushRuntime.received(context, data + ("sealed" to "a".repeat(3001)), read = { throw java.io.IOException("Synthetic read refusal") }, defer = { fail("Oversized envelope queued") }) }.exceptionOrNull() is InvalidPushEvent)
            assertTrue(runCatching { PushRuntime.received(context, data + ("kind" to "enrollment"), read = { throw java.io.IOException("Synthetic read refusal") }, defer = { fail("Unverified enrollment queued") }) }.exceptionOrNull() is PushStateReadFailure)
            assertEquals(saved.drafts, EncryptedStore(context).load().drafts)
        } finally {
            deferred?.let { androidx.work.WorkManager.getInstance(context).cancelUniqueWork(it.workName()) }
            manager.cancel(profileId, payload.eventId.hashCode()); PushStore.update(context, profileId) { prior }
        }
    }

    @Test fun aFailedLocalPostRetainsTheEncryptedEventForBoundedRetry() = runBlocking {
        val context = compose.activity
        val controller = compose.runOnIdle { ViewModelProvider(context)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.ready && controller.state.value.session != null }
        val saved = EncryptedStore(context).load(); val session = requireNotNull(saved.session)
        val profileId = requireNotNull(saved.pushUiBinding()).profileId
        val prior = PushStore.read(context, profileId)
        val binding = "b".repeat(64); val key = ByteArray(32) { 9 }
        val payload = PushPayload(1, "completed", "chat-02", UUID.randomUUID().toString(), session.serverId,
            System.currentTimeMillis() + 180_000, "Synthetic local retry")
        fun encrypted(value: PushPayload): String {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding").apply {
                init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"))
                updateAAD("codex-mobile-push-v1:$binding:${value.eventId}".toByteArray())
            }
            return Base64.getUrlEncoder().withoutPadding().encodeToString(cipher.iv + cipher.doFinal(WireJson.encodeToString(value).toByteArray()))
        }
        val data = mapOf("kind" to "event", "bindingId" to binding, "eventId" to payload.eventId, "sealed" to encrypted(payload))
        val manager = context.getSystemService(NotificationManager::class.java)
        val workManager = WorkManager.getInstance(context)
        val received = PushReceiptWork("local-retry", binding, payload.eventId,
            pushSealedDigest(data.getValue("sealed")), payload.expiresAt, PushReceiptStage.Received)
        val posted = received.copy(stage = PushReceiptStage.Posted)
        var deferred: PushPostRetry? = null; var postCalls = 0
        try {
            assertTrue(PushRuntime.permitted(context))
            PushStore.update(context, profileId) { PushRecord(true, saved.serverUrl, session.serverId, session.deviceId,
                Base64.getUrlEncoder().withoutPadding().encodeToString(key), "host", binding, active = true, intentId = "local-retry") }
            var eventClock = payload.expiresAt - 1
            var checks = 0
            val admission = CompletableDeferred<Unit>()
            val release = CompletableDeferred<Unit>()
            val expiring = async {
                PushRuntime.received(context, data, post = { _, _ -> fail("An event expiring at the posting gate was posted") },
                    defer = { fail("An expired event was staged for another local post") }, now = { eventClock },
                    canPost = {
                        if (++checks == 2) {
                            assertTrue("Received handoff must already be durable at the posting gate",
                                received in PushStore.read(context, profileId).receiptHandoffs)
                            eventClock = payload.expiresAt
                        }
                        true
                    }, handoff = { stages ->
                        assertEquals(listOf(received), stages)
                        admission.complete(Unit)
                        release.await()
                        true
                    })
            }
            try {
                withTimeout(5_000) { admission.await() }
                assertFalse("The callback returned before receipt admission", expiring.isCompleted)
                withTimeout(5_000) { PushRuntime.received(context, emptyMap()) }
                assertFalse(payload.eventId in PushStore.read(context, profileId).seen)
            } finally {
                release.complete(Unit)
                expiring.await()
            }
            PushRuntime.received(context, data, post = { _, _ -> fail("Permission denied still posted") }, canPost = { false })
            assertTrue("Receiver must return after durable receipt admission",
                workManager.getWorkInfosForUniqueWork(received.workName()).get(2, java.util.concurrent.TimeUnit.SECONDS).isNotEmpty())
            assertTrue(workManager.getWorkInfosForUniqueWork(posted.workName()).get(2, java.util.concurrent.TimeUnit.SECONDS).isEmpty())
            assertFalse(payload.eventId in PushStore.read(context, profileId).seen)
            PushRuntime.received(context, data, post = { _, _ -> postCalls++; throw IllegalStateException("Synthetic local post refusal") }, defer = { retry ->
                assertFalse("A failed system post must not become a durable seen receipt", payload.eventId in PushStore.read(context, profileId).seen)
                assertFalse(posted in PushStore.read(context, profileId).receiptHandoffs)
                assertEquals(data, retry.deliveryData())
                assertEquals("local-retry", retry.intentId)
                deferred = retry
                PushRuntime.scheduleLocalPost(context, retry)
            })
            val retry = requireNotNull(deferred)
            compose.waitUntil(30_000) {
                manager.activeNotifications.any { it.id == payload.eventId.hashCode() } && payload.eventId in PushStore.read(context, profileId).seen
            }
            compose.waitUntil(15_000) {
                workManager.getWorkInfosForUniqueWork(posted.workName()).get(2, java.util.concurrent.TimeUnit.SECONDS).isNotEmpty()
            }
            val notices = manager.activeNotifications.filter { it.id == payload.eventId.hashCode() }
            assertEquals("WorkManager must post the retained event exactly once", 1, notices.size)
            assertTrue(notices.single().notification.flags and android.app.Notification.FLAG_ONLY_ALERT_ONCE != 0)
            PushRuntime.received(context, data, post = { _, _ -> postCalls++ }, defer = { fail("A delivered duplicate was deferred") })
            assertEquals("The duplicate must not call NotificationManager again", 1, postCalls)
            assertEquals(1, PushStore.read(context, profileId).seen.count { it == payload.eventId })
            assertTrue(PushRuntime.retryNotification(context, retry.copy(intentId = "stale"), post = { _, _ -> fail("Stale intent posted") }))
            val tampered = retry.copy(sealed = (if (retry.sealed.first() == 'A') "B" else "A") + retry.sealed.drop(1))
            assertTrue("Authentication failures cannot reach the post-retry boundary", runCatching {
                PushRuntime.retryNotification(context, tampered, post = { _, _ -> fail("Tampered ciphertext posted") })
            }.exceptionOrNull() is InvalidPushEvent)
            assertTrue("Expired ciphertext cannot reach the post-retry boundary", runCatching {
                PushRuntime.retryNotification(context, retry.copy(sealed = encrypted(payload.copy(expiresAt = System.currentTimeMillis() - 1))), post = { _, _ -> fail("Expired ciphertext posted") })
            }.exceptionOrNull() is InvalidPushEvent)
        } finally {
            deferred?.let { androidx.work.WorkManager.getInstance(context).cancelUniqueWork(it.workName()) }
            workManager.cancelUniqueWork(received.workName())
            workManager.cancelUniqueWork(posted.workName())
            manager.cancel(profileId, payload.eventId.hashCode())
            PushStore.update(context, profileId) { prior }
        }
    }

    @Test fun individualChannelBlocksAreReadWithoutChangingSystemChoices() {
        val manager = compose.activity.getSystemService(NotificationManager::class.java)
        val blockedId = "synthetic-blocked-${System.currentTimeMillis()}"
        val enabledId = "synthetic-enabled-${System.currentTimeMillis()}"
        try {
            manager.createNotificationChannel(NotificationChannel(blockedId, "Synthetic blocked", NotificationManager.IMPORTANCE_NONE))
            manager.createNotificationChannel(NotificationChannel(enabledId, "Synthetic enabled", NotificationManager.IMPORTANCE_DEFAULT))
            assertTrue("Global permission can remain granted while one channel is blocked", PushRuntime.permitted(compose.activity))
            assertEquals(PushChannelState(completed = false, input = true), readPushChannels(manager, blockedId, enabledId))
            assertEquals(PushChannelState(completed = true, input = false), readPushChannels(manager, enabledId, blockedId))
            assertEquals(NotificationManager.IMPORTANCE_NONE, requireNotNull(manager.getNotificationChannel(blockedId)).importance)
            assertEquals(NotificationManager.IMPORTANCE_DEFAULT, requireNotNull(manager.getNotificationChannel(enabledId)).importance)
            assertEquals(PushChannelState(), readPushChannels(manager, "missing-completed", "missing-input"))
        } finally {
            manager.deleteNotificationChannel(blockedId)
            manager.deleteNotificationChannel(enabledId)
        }
    }

    @Test fun vibrationPresetsPersistAndConfigureSystemChannels() {
        val context = compose.activity.applicationContext
        val manager = context.getSystemService(NotificationManager::class.java)
        val previous = PushRuntime.vibration(context)
        val waveforms = mapOf(
            PushVibration.System to null,
            PushVibration.Short to longArrayOf(0, 150),
            PushVibration.Double to longArrayOf(0, 120, 100, 120),
            PushVibration.Long to longArrayOf(0, 700),
            PushVibration.Silent to null,
        )
        try {
            for ((preset, waveform) in waveforms) {
                PushRuntime.setVibration(context, preset)
                PushRuntime.channels(context)
                for (category in PushChannel.entries) {
                    val channel = requireNotNull(manager.getNotificationChannel(category.channelId(preset)))
                    assertEquals("Vibration for ${channel.id}", preset != PushVibration.Silent, channel.shouldVibrate())
                    assertArrayEquals("Waveform for ${channel.id}", waveform, channel.vibrationPattern)
                    if (preset == PushVibration.Silent) assertNull(channel.sound)
                }
            }
            PushRuntime.setVibration(context, PushVibration.Long)
            compose.activityRule.scenario.recreate()
            assertEquals(PushVibration.Long, PushRuntime.vibration(compose.activity))
        } finally {
            PushRuntime.setVibration(context, previous)
        }
    }

    @Test fun quietHoursSilenceAlertsWithoutHidingNoticesOrChangingChannels() = runBlocking {
        val activity = compose.activity
        val context = activity.applicationContext
        val controller = compose.runOnIdle { ViewModelProvider(activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.ready && controller.state.value.session != null }
        val paired = requireNotNull(EncryptedStore(context).load().pushUiBinding())
        val previousRecord = PushStore.read(context, paired.profileId)
        val previousVibration = PushRuntime.vibration(context)
        val previousHours = PushRuntime.quietHours(context)
        val manager = context.getSystemService(NotificationManager::class.java)
        val binding = "e".repeat(64)
        val key = ByteArray(32) { 13 }
        val zone = ZoneId.systemDefault()
        val day = LocalDate.of(2026, 1, 15)
        val start = LocalTime.of(21, 15)
        val end = LocalTime.of(6, 30)
        val hours = PushQuietHours(enabled = true, start = start, end = end)
        val quietAt = day.atTime(start).atZone(zone).toInstant().toEpochMilli()
        val alertAt = day.plusDays(1).atTime(end).atZone(zone).toInstant().toEpochMilli()
        val quietEvent = UUID.randomUUID().toString()
        val alertEvent = UUID.randomUUID().toString()

        suspend fun receive(eventId: String, deliveredAt: Long) {
            val payload = PushPayload(1, "input", "chat-02", eventId, paired.serverId,
                deliveredAt + 60_000, "Synthetic quiet hours", deliveredAt - 15 * 60_000)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding").apply {
                init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"))
                updateAAD("codex-mobile-push-v1:$binding:$eventId".toByteArray())
            }
            val sealed = Base64.getUrlEncoder().withoutPadding().encodeToString(
                cipher.iv + cipher.doFinal(WireJson.encodeToString(payload).toByteArray()))
            PushRuntime.received(context, mapOf("kind" to "event", "bindingId" to binding, "eventId" to eventId, "sealed" to sealed),
                now = { deliveredAt }, handoff = { true }, defer = { fail("Synthetic notice was deferred") })
        }

        try {
            assertTrue(PushRuntime.permitted(context))
            val keyText = Base64.getUrlEncoder().withoutPadding().encodeToString(key)
            PushStore.update(context, paired.profileId) {
                PushRecord(true, paired.serverUrl, paired.serverId, paired.deviceId, keyText, "host", binding,
                    active = true, intentId = "quiet-hours-test")
            }
            PushRuntime.setVibration(context, PushVibration.Short)
            PushRuntime.setQuietHours(context, hours)
            compose.activityRule.scenario.recreate()
            assertEquals(hours, PushRuntime.quietHours(compose.activity))

            receive(quietEvent, quietAt)
            receive(alertEvent, alertAt)
            fun postedEvents() = manager.activeNotifications.filter { it.tag == paired.profileId }.associateBy { it.id }
            compose.waitUntil(8000) {
                val notices = postedEvents()
                quietEvent.hashCode() in notices && alertEvent.hashCode() in notices
            }
            val posted = postedEvents()
            val quiet = posted.getValue(quietEvent.hashCode()).notification
            val alert = posted.getValue(alertEvent.hashCode()).notification
            assertEquals(Notification.GROUP_ALERT_SUMMARY, quiet.groupAlertBehavior)
            assertNotNull(quiet.group)
            assertEquals(0, quiet.flags and Notification.FLAG_GROUP_SUMMARY)
            assertEquals(Notification.GROUP_ALERT_ALL, alert.groupAlertBehavior)
            val expectedChannel = PushChannel.Input.channelId(PushVibration.Short)
            assertEquals(expectedChannel, quiet.channelId)
            assertEquals(expectedChannel, alert.channelId)
            val channel = requireNotNull(manager.getNotificationChannel(expectedChannel))
            assertTrue(channel.shouldVibrate())
            assertArrayEquals(longArrayOf(0, 150), channel.vibrationPattern)
            assertTrue(PushStore.read(context, paired.profileId).seen.containsAll(listOf(quietEvent, alertEvent)))
        } finally {
            manager.cancel(paired.profileId, quietEvent.hashCode())
            manager.cancel(paired.profileId, alertEvent.hashCode())
            PushRuntime.setQuietHours(context, previousHours)
            PushRuntime.setVibration(context, previousVibration)
            PushStore.update(context, paired.profileId) { previousRecord }
        }
    }

    @Test fun encryptedEventShowsNativeNoticeOnceAndTapOpensItsPairedChat() = runBlocking {
        val context = compose.activity
        val previousVibration = PushRuntime.vibration(context)
        val scenarioLaunchIntent = android.content.Intent(context.intent)
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        val controller = compose.runOnIdle { ViewModelProvider(context)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.ready && controller.state.value.session != null }
        val saved = EncryptedStore(context).load()
        val session = requireNotNull(saved.session)
        val profileId = requireNotNull(saved.pushUiBinding()).profileId
        val prior = PushStore.read(context, profileId)
        val manager = context.getSystemService(NotificationManager::class.java)
        val eventId = "synthetic-notice-" + System.currentTimeMillis()
        val binding = "a".repeat(64)
        val inactiveBinding = "d".repeat(64)
        val key = ByteArray(32) { 7 }
        val keyText = Base64.getUrlEncoder().withoutPadding().encodeToString(key)
        val observedAt = System.currentTimeMillis() - 10000
        val payload = PushPayload(v = 1, kind = "input", threadId = "chat-02", eventId = eventId, serverId = session.serverId, expiresAt = System.currentTimeMillis() + 60000, threadTitle = "Synthetic urgent project", occurredAt = observedAt)
        var completed = payload.copy(kind = "completed", threadId = "chat-03", eventId = "$eventId-old", threadTitle = "Synthetic background project", occurredAt = observedAt - 180000)
        val predictionsEnabled = session.capabilities.composerPredictions
        fun encrypted(value: PushPayload, targetBinding: String = binding): Map<String, String> {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"))
            cipher.updateAAD("codex-mobile-push-v1:$targetBinding:${value.eventId}".toByteArray())
            val sealed = Base64.getUrlEncoder().withoutPadding().encodeToString(cipher.iv + cipher.doFinal(WireJson.encodeToString(value).toByteArray()))
            return mapOf("kind" to "event", "bindingId" to targetBinding, "eventId" to value.eventId, "sealed" to sealed)
        }
        val data = encrypted(payload)
        val secondary = SavedState(serverUrl = "https://secondary.invalid", serverName = "Second PC",
            session = session.copy(serverId = "secondary-server", deviceId = "secondary-device"),
            drafts = mapOf("chat-02" to "Second PC draft"))
        val secondaryPairing = requireNotNull(secondary.pushUiBinding())
        val inactive = PushRecord(true, secondaryPairing.serverUrl, secondaryPairing.serverId, secondaryPairing.deviceId,
            keyText, "secondary-host", inactiveBinding, active = true, intentId = "secondary-intent")
        val priorInactive = PushStore.read(context, inactive.profileId)
        val fixtureDirectory = File(context.cacheDir, "push-saved-profiles-$eventId").apply { check(mkdir()) }
        val fixture = object : ContextWrapper(context) { override fun getNoBackupFilesDir() = fixtureDirectory }
        val store = EncryptedStore(fixture)
        val primary = saved.copy(serverUrl = "https://primary.invalid", inactiveServers = listOf(secondary))
        val primaryBinding = requireNotNull(primary.pushUiBinding())
        val primaryRecord = PushRecord(true, primaryBinding.serverUrl, primaryBinding.serverId, primaryBinding.deviceId,
            keyText, "primary-host", binding, active = true)
        val sharedEvent = payload.copy(eventId = UUID.randomUUID().toString())
        val testEvent = payload.copy(kind = "test", threadId = null, eventId = "$eventId-test",
            serverId = secondaryPairing.serverId, threadTitle = null)
        try {
            assertTrue("Runner must grant notification permission", PushRuntime.permitted(context))
            // Check cold/restored routing before the external notification Intent
            // replaces the launch Intent tracked by ActivityScenario's monitor.
            compose.runOnIdle { compose.activity.intent.putExtra("pushServer", session.serverId).putExtra("pushDevice", session.deviceId).putExtra("pushThread", "chat-02") }
            compose.activityRule.scenario.recreate()
            compose.waitUntil(15000) { controller.state.value.selectedId == "chat-02" }
            compose.waitForIdle()
            compose.runOnIdle { controller.select("chat-01") }
            compose.waitUntil(15000) { EncryptedStore(compose.activity).let { runBlocking { it.load().selectedId } } == "chat-01" }
            compose.activityRule.scenario.recreate()
            compose.waitForIdle()
            assertEquals("A consumed notification must not reopen on recreation", "chat-01", controller.state.value.selectedId)
            if (predictionsEnabled) {
                val completedChat = requireNotNull(completed.threadId)
                compose.runOnIdle { controller.select(completedChat) }
                compose.waitUntil(15000) {
                    val current = controller.state.value
                    val latest = current.history?.takeIf { it.threadId == completedChat }?.turns?.lastOrNull()
                    latest != null && latest.status == "completed" &&
                        current.currentComposerPredictionActivity()?.turnId == latest.id
                }
                val turnId = requireNotNull(controller.state.value.history).turns.last().id
                completed = completed.copy(eventId = sha256("completed:$completedChat:$turnId".encodeToByteArray()))
                compose.runOnIdle { controller.select("chat-01") }
            }
            PushStore.update(context, profileId) { PushRecord(true, saved.serverUrl, session.serverId, session.deviceId, keyText, "host", binding, active = true) }
            PushRuntime.setVibration(context, PushVibration.Short)
            PushRuntime.received(context, encrypted(completed))
            PushRuntime.setVibration(context, PushVibration.Double)
            PushRuntime.received(context, data)
            // NotificationManager.notify enqueues in system_server. Its return
            // does not mean activeNotifications already exposes either record.
            compose.waitUntil(8000) {
                val notices = manager.activeNotifications
                notices.any { it.id == eventId.hashCode() } && notices.any { it.id == completed.eventId.hashCode() }
            }
            val notice = manager.activeNotifications.single { it.id == eventId.hashCode() }
            assertEquals(PushChannel.Input.channelId(PushVibration.Double), notice.notification.channelId)
            val inputChannel = requireNotNull(manager.getNotificationChannel(notice.notification.channelId))
            assertTrue(inputChannel.shouldVibrate())
            assertArrayEquals(longArrayOf(0, 120, 100, 120), inputChannel.vibrationPattern)
            assertEquals(payload.threadTitle, notice.notification.extras.getString("android.title"))
            assertEquals(context.getString(R.string.push_input), notice.notification.extras.getString("android.text"))
            assertEquals(observedAt, notice.notification.`when`)
            assertTrue(notice.notification.extras.getBoolean("android.showWhen"))
            val oldNotice = manager.activeNotifications.single { it.id == completed.eventId.hashCode() }.notification
            assertEquals(PushChannel.Completed.channelId(PushVibration.Short), oldNotice.channelId)
            val completedChannel = requireNotNull(manager.getNotificationChannel(oldNotice.channelId))
            assertTrue(completedChannel.shouldVibrate())
            assertArrayEquals(longArrayOf(0, 150), completedChannel.vibrationPattern)
            assertEquals(completed.threadTitle, oldNotice.extras.getString("android.title"))
            assertEquals(context.getString(R.string.push_completed), oldNotice.extras.getString("android.text"))
            assertEquals(requireNotNull(completed.occurredAt), oldNotice.`when`)
            PushRuntime.received(context, data)
            assertEquals(1, PushStore.read(context, profileId).seen.count { it == eventId })
            assertEquals(1, manager.activeNotifications.count { it.id == eventId.hashCode() })
            if (compose.onAllNodesWithTag("feed-new-chat").fetchSemanticsNodes().isEmpty()) {
                compose.onNodeWithContentDescription("Back to chats").assertIsEnabled().performClick()
            }
            compose.onNodeWithTag("feed-new-chat").assertIsEnabled().performClick()
            compose.onNodeWithTag("draft-input").performTextReplacement("Keep this local draft from the notification journey")
            val localDraftId = requireNotNull(controller.newChatDrafts.value.activeId)
            assertTrue(device.openNotification())
            assertTrue("Named input notification must be visible in the system shade", device.wait(Until.hasObject(By.text(requireNotNull(payload.threadTitle))), 8000))
            assertTrue("Accumulated notifications must identify different chats", device.hasObject(By.text(requireNotNull(completed.threadTitle))))
            assertTrue(device.takeScreenshot(File(context.getExternalFilesDir(null), "native-push-notification.png")))
            tapIndividualNotification(device, requireNotNull(payload.threadTitle))
            compose.waitUntil(15000) {
                controller.state.value.selectedId == "chat-02" && controller.newChatDrafts.value.activeId == null
            }
            compose.onNodeWithTag("draft-input").assertIsDisplayed()
            compose.onNodeWithTag("composer-prediction").assertDoesNotExist()
            assertEquals("Keep this local draft from the notification journey",
                controller.newChatDrafts.value.drafts.getValue(localDraftId).text)
            compose.runOnIdle {
                controller.resumeNewChatDraft(localDraftId)
                controller.newChatCoordinator.discard()
            }
            compose.waitUntil(5000) { localDraftId !in controller.newChatDrafts.value.drafts }
            if (predictionsEnabled) {
                compose.onNodeWithTag("draft-input").performTouchInput { click(center) }.assertIsFocused()
                assertTrue(device.openNotification())
                val completionTitle = requireNotNull(completed.threadTitle)
                assertTrue(device.wait(Until.hasObject(By.text(completionTitle)), 8000))
                tapIndividualNotification(device, completionTitle)
                try {
                    compose.waitUntil(15000) {
                        controller.state.value.selectedId == completed.threadId &&
                            controller.state.value.composerUi().prediction?.text == "Review the completed result."
                    }
                } catch (timeout: androidx.compose.ui.test.ComposeTimeoutException) {
                    val current = controller.state.value
                    val latest = current.history?.turns?.lastOrNull()
                    val activity = current.activity
                    val routed = compose.runOnIdle {
                        compose.activity.intent.data?.pathSegments?.lastOrNull() == completed.eventId
                    }
                    val seen = runCatching { completed.eventId in PushStore.read(context, profileId).seen }.getOrNull()
                    val exactCompletion = latest != null &&
                        isCompletionPushEvent(completed.eventId, requireNotNull(completed.threadId), latest.id)
                    throw AssertionError(
                        "Completion tap did not show a suggestion " +
                            "intentMatches=$routed seen=$seen selectedMatches=${current.selectedId == completed.threadId} " +
                            "historyMatches=${current.history?.threadId == completed.threadId} " +
                            "activeMatches=${activity?.threadId == completed.threadId} activityCurrent=${current.activityCurrent} " +
                            "activityPhase=${activity?.phase} activityIsLatest=${activity?.turnId == latest?.id} " +
                            "latestComplete=${latest?.status == "completed"} exactCompletion=$exactCompletion " +
                            "ready=${current.ready} retained=${current.retainedHistory} " +
                            "activityBusy=${current.activityBusy} historyBusy=${current.historyBusy} " +
                            "rateLimited=${listOf(current.activityError, current.historyError, current.listError)
                                .any { it?.contains("Wait one minute before retrying.") == true }} " +
                            "predictionPending=${current.pendingPushPrediction != null} " +
                            "eligible=${current.composerUi().predictionTarget != null} " +
                            "card=${current.composerUi().prediction != null} draftEmpty=${current.draft.isEmpty()} " +
                            "newDraftOpen=${controller.newChatDrafts.value.activeId != null}",
                        timeout,
                    )
                }
                compose.onNodeWithTag("composer-prediction").assertIsDisplayed()
                assertEquals("", controller.state.value.draft)
            }
            // Changing the paired identity prevents delivery even with valid ciphertext.
            manager.cancel(profileId, eventId.hashCode())
            manager.cancel(profileId, completed.eventId.hashCode())
            val foreign = PushStore.read(context, profileId).copy(serverId = "another-server", seen = emptyList())
            PushRuntime.received(context, data, read = { foreign })
            assertFalse(manager.activeNotifications.any { it.id == eventId.hashCode() })
            PushStore.update(context, inactive.profileId) { inactive }
            PushRuntime.received(context, encrypted(payload.copy(eventId = "$eventId-inactive"), inactiveBinding),
                post = { _, _ -> fail("An unsaved server posted a notification") })
            assertEquals(inactive, PushStore.read(context, inactive.profileId))
            assertEquals(1, PushStore.read(context, profileId).seen.count { it == eventId })

            // Use a separate encrypted store so the activity's own state writer cannot overwrite the fixture.
            store.save(primary)
            PushStore.update(fixture, primaryBinding.profileId) { primaryRecord }
            PushStore.update(fixture, inactive.profileId) { inactive }
            PushRuntime.setVibration(context, PushVibration.Silent)
            val firstData = encrypted(sharedEvent)
            val secondData = encrypted(sharedEvent.copy(serverId = secondaryPairing.serverId,
                threadTitle = "Background PC conversation"), inactiveBinding)
            val stages = mutableListOf<List<PushReceiptWork>>()
            PushRuntime.received(fixture, firstData, handoff = { stages += it; true })
            PushRuntime.received(fixture, secondData, handoff = { stages += it; true })
            PushRuntime.received(fixture, secondData, post = { _, _ -> fail("Duplicate on saved PC posted twice") },
                handoff = { true })
            compose.waitUntil(8000) {
                manager.activeNotifications.filter { it.id == sharedEvent.eventId.hashCode() }
                    .map { it.tag }.toSet() == setOf(primaryBinding.profileId, inactive.profileId)
            }
            val secondNotice = manager.activeNotifications.single {
                it.tag == inactive.profileId && it.id == sharedEvent.eventId.hashCode()
            }.notification
            assertEquals("Second PC", secondNotice.extras.getCharSequence(android.app.Notification.EXTRA_SUB_TEXT).toString())
            assertEquals(PushChannel.Input.channelId(PushVibration.Silent), secondNotice.channelId)
            assertEquals(listOf(binding, inactiveBinding), stages.map { it.first().bindingId })
            assertTrue(stages.all { it.map(PushReceiptWork::stage) == listOf(PushReceiptStage.Received, PushReceiptStage.Posted) })
            assertEquals(primary.serverUrl, store.load().serverUrl)
            assertEquals(saved.drafts, store.load().drafts)
            assertEquals(secondary.drafts, store.load().inactiveServers.single { it.serverUrl == secondary.serverUrl }.drafts)

            PushRuntime.received(fixture, encrypted(testEvent, inactiveBinding), handoff = { true })
            compose.waitUntil(8000) {
                manager.activeNotifications.any { it.tag == inactive.profileId && it.id == testEvent.eventId.hashCode() }
            }
            val testNotice = manager.activeNotifications.single {
                it.tag == inactive.profileId && it.id == testEvent.eventId.hashCode()
            }.notification
            assertEquals(PushChannel.Completed.channelId(PushVibration.Silent), testNotice.channelId)

            PushStore.update(fixture, inactive.profileId) { it.copy(enabled = false) }
            PushRuntime.received(fixture, encrypted(sharedEvent.copy(eventId = UUID.randomUUID().toString(),
                serverId = secondaryPairing.serverId), inactiveBinding),
                post = { _, _ -> fail("Disabled saved PC posted a notification") },
                handoff = { fail("Disabled saved PC reported a notification"); false })
        } finally {
            manager.cancel(profileId, eventId.hashCode())
            manager.cancel(profileId, completed.eventId.hashCode())
            manager.cancel(primaryBinding.profileId, sharedEvent.eventId.hashCode())
            manager.cancel(inactive.profileId, sharedEvent.eventId.hashCode())
            manager.cancel(inactive.profileId, testEvent.eventId.hashCode())
            PushRuntime.setVibration(context, previousVibration)
            fixtureDirectory.deleteRecursively()
            PushStore.update(context, profileId) { prior }
            PushStore.update(context, inactive.profileId) { priorInactive }
            compose.runOnIdle { controller.select("chat-01") }
            compose.waitUntil(15000) { controller.state.value.selectedId == "chat-01" }
            // ActivityScenario filters lifecycle callbacks by its original launch
            // Intent. The real notification replaces it in onNewIntent; restore
            // only after every behavior assertion so test teardown can observe close.
            compose.runOnIdle { compose.activity.intent = scenarioLaunchIntent }
        }
    }
}
