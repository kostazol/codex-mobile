package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import kotlinx.coroutines.CompletableDeferred
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

/** Production composer and Android resource selection; synthetic session data. */
class ComposerLocaleScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun russianSystemLocaleLocalizesTheWholeAddMenuWithAttachmentsFirst() =
        checkMenu("ru-RU", "Добавить в чат", "Прикрепить файлы", "Выберите файлы на устройстве", "Цель", "Плагины", "Выберите плагины для этого чата", "Поиск плагинов", "Готово")

    @Test fun englishSystemLocaleKeepsAttachmentsBeforeGoalAndPlugins() =
        checkMenu("en-US", "Add to this chat", "Attach files", "Choose files from your device", "Goal", "Plugins", "Choose plugins for this chat", "Search plugins", "Done")

    @Test fun unsupportedSystemLocaleFallsBackToConsistentEnglish() =
        checkMenu("de-DE", "Add to this chat", "Attach files", "Choose files from your device", "Goal", "Plugins", "Choose plugins for this chat", "Search plugins", "Done")

    @Test fun playContinuesTheExactStoppedResponseFromTheRussianComposer() {
        val fixture = ComposerReferenceFixture()
        val gate = CompletableDeferred<Unit>()
        try {
            fixture.api.stoppedTurnId = "reference-stopped"
            fixture.api.continuationGate = gate
            fixture.show(compose, locale = "ru-RU", fontScale = 1.3f)
            compose.runOnIdle { fixture.controller.foreground() }
            compose.waitUntil(5000) { fixture.controller.state.value.composerUi().continuation != null }
            compose.onNodeWithTag("continue-response").assertDoesNotExist()
            compose.onNodeWithTag("send-message").assertIsEnabled()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft").performTextClearance()
            val play = compose.onNode(hasTestTag("continue-response") and hasContentDescription("Продолжить ответ"))
            play.assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.continuingInterruptedTurn }
            compose.onNodeWithTag("continue-response").assertIsNotEnabled()
            compose.runOnIdle {
                assertEquals(listOf("reference-chat" to "reference-stopped"), fixture.api.continuations)
                assertTrue(fixture.api.sent.isEmpty())
                gate.complete(Unit)
            }
            compose.waitUntil(5000) { fixture.controller.state.value.activity?.phase == "running" }
            compose.onNodeWithTag("continue-response").assertDoesNotExist()
        } finally { fixture.close() }
    }

    @Test fun playContinuesTheExactQuotaFailureUsingTheSameEmptyComposer() {
        val fixture = ComposerReferenceFixture(usageLimitAutoSettings = true)
        val gate = CompletableDeferred<Unit>()
        try {
            fixture.api.phase = "unknown"
            fixture.api.quotaFailedTurnId = "reference-quota"
            fixture.api.continuationGate = gate
            fixture.show(compose, locale = "ru-RU", fontScale = 1.3f)
            compose.runOnIdle { fixture.controller.foreground() }
            compose.waitUntil(5000) { fixture.controller.state.value.activityCurrent }
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft").performTextClearance()
            compose.onNodeWithTag("continue-response").assertDoesNotExist()
            compose.runOnIdle {
                fixture.api.quotaRecovered = true
                fixture.controller.refreshActivity()
            }
            compose.waitUntil(5000) { fixture.controller.state.value.composerUi().continueAction?.afterUsageLimit == true }
            compose.onNode(hasTestTag("continue-response") and hasContentDescription("Продолжить ответ"))
                .assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.continuingInterruptedTurn }
            compose.onNodeWithTag("continue-response").assertIsNotEnabled()
            compose.runOnIdle {
                assertEquals(listOf("reference-chat" to "reference-quota"), fixture.api.quotaContinuations)
                assertTrue(fixture.api.continuations.isEmpty())
                assertTrue(fixture.api.sent.isEmpty())
                gate.complete(Unit)
            }
            compose.waitUntil(5000) { fixture.controller.state.value.activity?.phase == "running" }
            compose.onNodeWithTag("continue-response").assertDoesNotExist()
        } finally { fixture.close() }
    }

    @Test fun russianQueueOnlyComposerExplainsInheritedDesktopSettings() {
        val fixture = ComposerReferenceFixture()
        val hint = "Изменить настройки чата, отправить сообщение сразу или остановить ответ можно в Codex Desktop."
        try {
            fixture.api.queueOnly = true
            fixture.show(compose, locale = "ru-RU", fontScale = 1.3f)
            compose.onNodeWithTag("composer-queue-only").assertDoesNotExist()
            compose.onNodeWithText(hint).assertDoesNotExist()
            compose.onNodeWithTag("composer-queue-send-unavailable").assertDoesNotExist()
            compose.onNodeWithTag("send-message").assertIsEnabled()

            compose.onNodeWithTag("composer-add").assertIsEnabled().performClick()
            compose.onNodeWithTag("composer-queue-only").assertIsDisplayed()
                .assertTextEquals(hint)
            compose.onNodeWithContentDescription("Закрыть меню").performClick()
            compose.onNodeWithTag("composer-queue-only").assertDoesNotExist()

            compose.runOnIdle {
                fixture.api.canSend = false
                fixture.controller.refreshComposer()
            }
            compose.waitUntil(5000) { fixture.controller.state.value.composer?.canSend == false }
            compose.onNodeWithTag("send-message").assertIsNotEnabled()
            compose.onNodeWithText("Отправка с телефона сейчас недоступна. Можно отправить сообщение в Codex Desktop.").assertIsDisplayed()
            compose.runOnIdle { fixture.api.canSend = true }
            compose.onNodeWithText("Обновить").assertIsEnabled().performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.composer?.canSend == true }
            compose.onNodeWithTag("composer-queue-send-unavailable").assertDoesNotExist()
            compose.onNodeWithTag("send-message").assertIsEnabled()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            assertTrue(fixture.api.sent.isEmpty())
        } finally { fixture.close() }
    }

    @Test fun savedDesktopSettingsAreReadOnlyAndNeverOverrideAQueueSend() {
        val fixture = ComposerReferenceFixture()
        try {
            fixture.api.queueOnly = true
            fixture.api.lastSavedDesktopSettings = SavedDesktopComposerSettings("desktop-model", "high")
            fixture.show(compose, locale = "ru-RU", fontScale = 1.3f)
            compose.onNodeWithTag("desktop-saved-composer-settings").assertDoesNotExist()
            compose.onNodeWithTag("composer-add").assertIsEnabled().performClick()
            compose.onNodeWithText("Последние сохранённые настройки чата").assertIsDisplayed().assertHasNoClickAction()
            compose.onNodeWithText("desktop-model · Высокий").assertIsDisplayed().assertHasNoClickAction()
            compose.onNodeWithContentDescription("Закрыть меню").performClick()

            compose.runOnIdle {
                fixture.api.lastSavedDesktopSettings = null
                fixture.controller.refreshComposer()
            }
            compose.waitUntil(5000) { fixture.controller.state.value.composer?.lastSavedDesktopSettings == null }
            compose.onNodeWithTag("composer-add").assertIsEnabled().performClick()
            compose.onNodeWithTag("desktop-saved-composer-settings").assertDoesNotExist()
            compose.onNodeWithContentDescription("Закрыть меню").performClick()

            compose.runOnIdle {
                fixture.api.lastSavedDesktopSettings = SavedDesktopComposerSettings("desktop-model", "high")
                fixture.controller.refreshComposer()
            }
            compose.waitUntil(5000) { fixture.controller.state.value.composer?.lastSavedDesktopSettings?.model == "desktop-model" }
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.waitUntil(5000) { fixture.api.sent.size == 1 }
            val request = fixture.api.sent.single()
            assertEquals("queue", request.delivery)
            assertEquals("Keep this independent draft", request.text)
            assertEquals(null, request.model)
            assertEquals(null, request.effort)
        } finally { fixture.close() }
    }

    private fun checkMenu(locale: String, title: String, files: String, description: String, goal: String, plugins: String, pluginDescription: String, search: String, done: String) {
        val fixture = ComposerReferenceFixture()
        try {
            fixture.api.fileUpload = FileUploadPolicy("chunks-v1", 262144)
            fixture.show(compose, locale = locale, fontScale = if (locale.startsWith("ru")) 1.3f else null)
            compose.onNodeWithTag("composer-add").assertIsEnabled().performClick()
            compose.onNodeWithText(title).assertIsDisplayed()
            compose.onNodeWithText(files).assertIsDisplayed()
            compose.onNodeWithText(description).assertIsDisplayed()
            compose.onNodeWithText(goal).assertIsDisplayed()
            compose.onNodeWithText(plugins).assertIsDisplayed()
            compose.onNodeWithText(pluginDescription).assertIsDisplayed()
            val attachments = compose.onNodeWithTag("attach-file").fetchSemanticsNode().boundsInWindow
            val objective = compose.onNodeWithTag("composer-goal").fetchSemanticsNode().boundsInWindow
            val extensions = compose.onNodeWithTag("plugin-picker").fetchSemanticsNode().boundsInWindow
            assertTrue("File picking is first; Goal follows files and precedes Plugins", attachments.bottom <= objective.top && objective.bottom <= extensions.top)
            compose.waitForIdle()
            val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
            device.waitForIdle()
            android.os.SystemClock.sleep(600)
            assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "composer-add-${locale.substringBefore('-')}.png")))
            compose.onNodeWithTag("plugin-picker").assertIsEnabled().performClick()
            compose.onNodeWithText(search).assertIsDisplayed()
            compose.onNodeWithTag("plugins-done").assertIsDisplayed()
            compose.onNodeWithText(done).performClick()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            assertEquals("Keep this independent draft", fixture.controller.state.value.draft)
            assertTrue(fixture.api.sent.isEmpty())
        } finally { fixture.close() }
    }
}
