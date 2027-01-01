package dev.codex.mobile

import android.content.ContextWrapper
import android.text.format.DateFormat
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertIsNotSelected
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextReplacement
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.nio.file.Files
import java.time.LocalTime
import java.time.format.DateTimeFormatter
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class PushNotificationOverviewScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun showsSavedProfileStatusesAndRoutesDeviceSettingsSeparately() {
        val host = compose.activity
        val directory = Files.createTempDirectory(host.cacheDir.toPath(), "notification-overview-").toFile()
        val fixture = object : ContextWrapper(host) { override fun getNoBackupFilesDir() = directory }
        val active = PushUiBinding("https://main.example.invalid", "main", "current", available = true)
        val off = PushUiBinding("https://office.example.invalid", "office", "current", available = true)
        val unknown = PushUiBinding("https://laptop.example.invalid", "laptop", "current", available = true)
        val oldPairing = active.copy(deviceId = "retired")
        val names = linkedMapOf(active to "Main workstation", off to "Office PC", unknown to "Travel laptop")
        val opened = mutableListOf<String>()
        val androidActions = mutableListOf<String>()
        val permitted = mutableStateOf(true)
        val vibration = mutableStateOf(PushVibration.System)
        val channels = PushChannelState(completed = false)
        try {
            fun save(binding: PushUiBinding, enabled: Boolean, statusUnavailable: Boolean = false) {
                PushStore.update(fixture, binding.profileId) {
                    PushRecord(enabled = enabled, serverUrl = binding.serverUrl, serverId = binding.serverId,
                        deviceId = binding.deviceId, hostId = "host-" + binding.serverId, bindingId = binding.profileId,
                        active = enabled, statusUnavailable = statusUnavailable,
                        firebase = PushFirebaseConfig("1:123:android:c0de", "synthetic-client-api-key", "synthetic-project", "123"),
                        firebaseConfigurationChecked = true)
                }
            }
            save(active, enabled = true)
            save(off, enabled = false)
            save(unknown, enabled = true, statusUnavailable = true)
            save(oldPairing, enabled = true)
            val stored = PushStore.readRecords(fixture).records
            assertEquals(4, stored.size)

            compose.setFixtureContent {
                val allow = permitted.value
                val profiles = names.map { (binding, name) ->
                    val state = pushSettingsUiState(binding, stored[binding.profileId], PushProfileReadState.Readable,
                        permitted = allow, channels = channels, now = 1_800_000_000_000L)
                    PushProfileOverviewUiState(binding.profileId, name, binding == active, state.deliveryStatus)
                }
                ChatTheme("dark") {
                    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState())) {
                        PushNotificationOverview(profiles, allow, channels,
                            vibration = vibration.value,
                            setVibration = { vibration.value = it },
                            openProfile = { opened += it },
                            showComputers = { error("Unexpected navigation to connection settings") },
                            openSystemSettings = { androidActions += "app" },
                            openChannelSettings = { androidActions += it.id },
                            quietHours = PushQuietHours(),
                            setQuietHours = { error("Unexpected quiet hours change") })
                    }
                }
            }

            fun profile(binding: PushUiBinding) = compose.onNodeWithTag("settings-notification-profile-${binding.profileId}")
            fun status(binding: PushUiBinding) = compose.onNodeWithTag("settings-notification-status-${binding.profileId}", useUnmergedTree = true)
            fun activeMarker(binding: PushUiBinding) = compose.onNodeWithTag("settings-notification-active-${binding.profileId}", useUnmergedTree = true)
            names.forEach { (binding, name) ->
                profile(binding).performScrollTo().assertIsDisplayed().assertTextContains(name, substring = false)
            }
            profile(oldPairing).assertDoesNotExist()
            profile(active).performScrollTo()
            activeMarker(active).assertIsDisplayed().assertTextEquals(host.getString(R.string.push_active_chat_pc))
            activeMarker(off).assertDoesNotExist()
            activeMarker(unknown).assertDoesNotExist()
            status(active).assertTextEquals(host.getString(R.string.push_ready))
            status(off).assertTextEquals(host.getString(R.string.push_disabled))
            status(unknown).assertTextEquals(host.getString(R.string.push_profile_status_unavailable))
            compose.onNodeWithTag("push-enabled").assertDoesNotExist()
            compose.onNodeWithTag("push-send-test").assertDoesNotExist()

            profile(off).performScrollTo().assertIsEnabled().performClick()
            val vibrationPicker = compose.onNodeWithTag("push-vibration").performScrollTo()
                .assertIsDisplayed().assertIsEnabled()
                .assertTextContains(host.getString(R.string.push_vibration), substring = false)
                .assertTextContains(host.getString(PushVibration.System.label), substring = false)
            val vibrationSheet = compose.onNodeWithTag("push-vibration-sheet")
            fun presetOption(preset: PushVibration) = compose.onNodeWithTag("push-vibration-${preset.key}")
            fun dismissVibrationSheet() {
                UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
                compose.waitUntil(5000) {
                    compose.onAllNodesWithTag("push-vibration-sheet").fetchSemanticsNodes().isEmpty()
                }
                vibrationSheet.assertDoesNotExist()
            }
            vibrationSheet.assertDoesNotExist()
            for (preset in PushVibration.entries) presetOption(preset).assertDoesNotExist()

            vibrationPicker.performClick()
            vibrationSheet.assertIsDisplayed()
            for (preset in PushVibration.entries) {
                val option = presetOption(preset).assertIsEnabled()
                    .assertTextContains(host.getString(preset.label), substring = false)
                if (preset == PushVibration.System) option.assertIsSelected()
                else option.assertIsNotSelected()
            }
            dismissVibrationSheet()
            vibrationPicker.assertTextContains(host.getString(PushVibration.System.label), substring = false)
            compose.runOnIdle { assertEquals(PushVibration.System, vibration.value) }

            vibrationPicker.assertIsDisplayed().assertIsEnabled().performClick()
            presetOption(PushVibration.Double).assertIsDisplayed().assertIsEnabled().performClick()
            vibrationSheet.assertDoesNotExist()
            presetOption(PushVibration.Double).assertDoesNotExist()
            vibrationPicker.assertTextContains(host.getString(PushVibration.Double.label), substring = false)
            vibrationPicker.assertIsDisplayed().assertIsEnabled().performClick()
            presetOption(PushVibration.Double).assertIsSelected()
            dismissVibrationSheet()

            val blockedChannel = compose.onNodeWithTag("push-channel-${PushChannel.Completed.id}")
            compose.onNodeWithTag("push-channel-warning").performScrollTo().assertIsDisplayed()
            blockedChannel.performScrollTo().assertIsDisplayed().assertIsEnabled()
                .assertTextContains(host.getString(PushChannel.Completed.label), substring = false)
                .assertTextContains(host.getString(R.string.push_android_category_blocked), substring = false)
                .performClick()
            compose.onNodeWithTag("push-system-settings").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            compose.runOnIdle {
                assertEquals(listOf(off.profileId), opened)
                assertEquals(listOf(PushChannel.Completed.id, "app"), androidActions)
                permitted.value = false
            }
            val phoneBlock = host.getString(R.string.push_permission_disabled)
            compose.onAllNodesWithText(phoneBlock).assertCountEquals(1)
            compose.onNodeWithText(phoneBlock).performScrollTo().assertIsDisplayed()
            blockedChannel.assertDoesNotExist()
            status(active).assertTextEquals(host.getString(R.string.push_ready))
            status(off).assertTextEquals(host.getString(R.string.push_disabled))
            status(unknown).assertTextEquals(host.getString(R.string.push_profile_status_unavailable))
            assertEquals(stored, PushStore.readRecords(fixture).records)
        } finally {
            directory.deleteRecursively()
        }
    }

    @Test fun quietHoursEditorSavesAndDiscardsDeviceWideSchedule() {
        val host = compose.activity
        val initial = PushQuietHours()
        val hours = mutableStateOf(initial)
        val saves = mutableListOf<PushQuietHours>()
        compose.setFixtureContent {
            ChatTheme("dark") {
                Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState())) {
                    PushNotificationOverview(emptyList(), true, PushChannelState(),
                        vibration = PushVibration.System,
                        setVibration = { error("Unexpected vibration change") },
                        openProfile = { error("Unexpected navigation to PC details") },
                        showComputers = { error("Unexpected navigation to connection settings") },
                        openSystemSettings = { error("Unexpected navigation to Android settings") },
                        openChannelSettings = { error("Unexpected navigation to Android channel settings") },
                        quietHours = hours.value,
                        setQuietHours = { value -> saves += value; hours.value = value })
                }
            }
        }

        val row = compose.onNodeWithTag("push-quiet-hours")
        val sheet = compose.onNodeWithTag("push-quiet-hours-sheet")
        val enabled = compose.onNodeWithTag("push-quiet-hours-enabled")
        val start = compose.onNodeWithTag("push-quiet-hours-start")
        val end = compose.onNodeWithTag("push-quiet-hours-end")
        val cancel = compose.onNodeWithTag("push-quiet-hours-cancel")
        val save = compose.onNodeWithTag("push-quiet-hours-save")
        val locale = host.resources.configuration.locales[0]
        val skeleton = if (DateFormat.is24HourFormat(host)) "Hm" else "hm"
        val formatter = DateTimeFormatter.ofPattern(DateFormat.getBestDateTimePattern(locale, skeleton), locale)
        val timeInput = compose.onNodeWithTag("push-quiet-hours-time-input", useUnmergedTree = true)
        val minuteInput = compose.onNodeWithTag("push-quiet-hours-minute-input")
        val timeCancel = compose.onNodeWithTag("push-quiet-hours-time-cancel")
        val timeConfirm = compose.onNodeWithTag("push-quiet-hours-time-confirm")
        fun editMinute(timeTag: String, minute: String) {
            compose.onNodeWithTag(timeTag).performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            timeInput.assertIsDisplayed()
            minuteInput.performScrollTo().assertIsDisplayed().assertIsEnabled().performTextReplacement(minute)
        }
        fun closeTimeInput(button: SemanticsNodeInteraction) {
            // Text replacement can still be moving the keyboard inset. Invoke
            // the visible button's accessibility action without a moving tap target.
            button.performScrollTo().assertIsDisplayed().assertIsEnabled()
                .performSemanticsAction(SemanticsActions.OnClick) { click -> assertTrue(click()) }
            compose.waitUntil(5000) {
                compose.onAllNodesWithTag("push-quiet-hours-time-input", useUnmergedTree = true)
                    .fetchSemanticsNodes().isEmpty()
            }
            timeInput.assertDoesNotExist()
        }

        sheet.assertDoesNotExist()
        row.performScrollTo().assertIsDisplayed().assertIsEnabled()
            .assertTextContains(host.getString(R.string.push_quiet_hours_off), substring = false).performClick()
        sheet.assertIsDisplayed()
        enabled.assertIsOff().assertIsEnabled().performClick()
        enabled.assertIsOn()
        start.performScrollTo().assertTextContains(initial.start.format(formatter), substring = false)
        end.performScrollTo().assertTextContains(initial.end.format(formatter), substring = false)
        editMinute("push-quiet-hours-start", "10")
        closeTimeInput(timeCancel)
        start.performScrollTo().assertTextContains(initial.start.format(formatter), substring = false)
        cancel.performScrollTo().assertIsEnabled().performClick()
        sheet.assertDoesNotExist()
        compose.runOnIdle { assertTrue(saves.isEmpty()) }

        row.performScrollTo().assertIsEnabled().performClick()
        enabled.assertIsOff().assertIsEnabled().performClick()
        editMinute("push-quiet-hours-start", "30")
        closeTimeInput(timeConfirm)
        editMinute("push-quiet-hours-end", "15")
        closeTimeInput(timeConfirm)
        val expected = PushQuietHours(enabled = true, start = LocalTime.of(22, 30), end = LocalTime.of(7, 15))
        save.performScrollTo().assertIsEnabled().performClick()
        sheet.assertDoesNotExist()
        compose.runOnIdle { assertEquals(listOf(expected), saves) }
        val summary = host.getString(R.string.push_quiet_hours_range, expected.start.format(formatter), expected.end.format(formatter))
        row.performScrollTo().assertTextContains(summary, substring = false).assertIsEnabled().performClick()
        enabled.assertIsOn()
        start.performScrollTo().assertTextContains(expected.start.format(formatter), substring = false)
        end.performScrollTo().assertTextContains(expected.end.format(formatter), substring = false)
        cancel.performScrollTo().assertIsEnabled().performClick()
        compose.runOnIdle { assertEquals(listOf(expected), saves) }
    }
}
