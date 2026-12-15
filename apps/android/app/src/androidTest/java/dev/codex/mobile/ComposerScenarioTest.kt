package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.text.TextLayoutResult
import androidx.core.view.WindowCompat
import android.os.Build
import android.os.Bundle
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.BySelector
import androidx.test.uiautomator.StaleObjectException
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import java.io.File
import java.util.regex.Pattern
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Actual Compose, AudioRecord-to-mock transcription, SAF and authenticated BFF. */
class ComposerScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val device get() = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
    private var launcherAnrRecoveries = 0
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun clickPickerItem(selector: BySelector) {
        // DocumentsUI replaces accessibility nodes as the roots drawer animates.
        // Re-query only on that explicit stale-node condition; retain the real tap.
        var clicked = false
        val deadline = android.os.SystemClock.uptimeMillis() + 10000
        while (!clicked && android.os.SystemClock.uptimeMillis() < deadline) {
            device.waitForIdle()
            val item = device.wait(Until.findObject(selector), 1000) ?: continue
            try { item.click(); clicked = true } catch (_: StaleObjectException) { }
        }
        if (!clicked) {
            device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "file-picker-failure.png"))
            device.dumpWindowHierarchy(File(compose.activity.getExternalFilesDir(null), "file-picker-failure.xml"))
        }
        assertTrue("Expected document picker item must be tapped: $selector", clicked)
        device.waitForIdle()
    }
    private fun dismissKnownLauncherAnr(checkpoint: String) {
        // The AOSP emulator launcher can block pointer input with its own ANR dialog.
        // Match that exact system dialog; never dismiss a Codex or another app's ANR.
        val launcherDialog = By.pkg("android").text("Quickstep isn't responding")
        if (!device.hasObject(launcherDialog)) return
        val evidence = "launcher-anr-${++launcherAnrRecoveries}-$checkpoint.png"
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), evidence)))
        InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply {
            putInt("launcherAnrRecoveries", launcherAnrRecoveries)
            putString("launcherAnrEvidence", evidence)
        })
        val closeLauncher = device.findObject(By.pkg("android").res("android:id/aerr_close").text("Close app"))
        assertNotNull("Known Quickstep ANR must expose its system Close app action", closeLauncher)
        closeLauncher!!.click()
        assertTrue("Quickstep ANR must close before continuing UI verification", device.wait(Until.gone(launcherDialog), 5000))
        device.waitForIdle()
        compose.waitForIdle()
    }
    private fun screenshot(name: String) {
        dismissKnownLauncherAnr(name.removeSuffix(".png"))
        compose.waitForIdle(); device.waitForIdle()
        val appearance = StringBuilder("screenshot=$name theme=${saved().theme}")
        compose.runOnIdle {
            val window = compose.activity.window
            val controller = WindowCompat.getInsetsController(window, window.decorView)
            appearance.append(" lightStatus=${controller.isAppearanceLightStatusBars} lightNavigation=${controller.isAppearanceLightNavigationBars}")
            appearance.append(" legacyFlags=${window.decorView.systemUiVisibility} windowFlags=${window.attributes.flags}")
            if (Build.VERSION.SDK_INT >= 30) appearance.append(" nativeAppearance=${window.insetsController?.systemBarsAppearance}")
            if (Build.VERSION.SDK_INT >= 29) appearance.append(" navigationContrast=${window.isNavigationBarContrastEnforced}")
        }
        val focusedWindow = device.executeShellCommand("dumpsys window displays").lineSequence()
            .filter { it.contains("mCurrentFocus=") || it.contains("mFocusedApp=") || it.contains("mSystemBarColorApps=") || it.contains("mAppearance=") || it.contains("mNavBarColorWindow=") }.take(12).joinToString(" | ") { it.trim() }
        appearance.append(" windows=$focusedWindow")
        InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putString("systemBarAppearance", appearance.toString()) })
        val screenshotFile = File(compose.activity.getExternalFilesDir(null), name)
        assertTrue(device.takeScreenshot(screenshotFile))
        if (name == "chat-markdown-light.png" || name == "chat-markdown-dark.png") {
            val pixels = requireNotNull(android.graphics.BitmapFactory.decodeFile(screenshotFile.path))
            try {
                val expected = if (name.contains("light")) android.graphics.Color.WHITE else android.graphics.Color.BLACK
                assertEquals("Status-bar underlay must follow the chat theme", expected, pixels.getPixel(pixels.width / 2, 1))
                assertEquals("Navigation-bar underlay must follow the chat theme", expected, pixels.getPixel(pixels.width / 20, pixels.height - 2))
            } finally { pixels.recycle() }
        }
        if (name == "chat-light.png" || name == "chat-dark.png") {
            // Preserve the window-policy owner and the tint actually selected by SystemUI.
            // WindowInsetsController alone only reports the application's requested flags.
            val evidence = buildString {
                appendLine(appearance)
                appendLine("WINDOW POLICY")
                appendLine(device.executeShellCommand("dumpsys window displays").take(131072))
                appendLine("SYSTEM UI TINT")
                appendLine(device.executeShellCommand("dumpsys activity service com.android.systemui/.SystemUIService LightBarController NavigationBarController").take(65536))
            }
            File(compose.activity.getExternalFilesDir(null), name.removeSuffix(".png") + "-system-bars.txt").writeText(evidence)
        }
    }
    private fun assertSettingsBackContrast() {
        val pixels = compose.onNodeWithContentDescription("Back to chats").assertIsDisplayed()
            .captureToImage().toPixelMap()
        val background = pixels[0, 0].luminance()
        var contrastingPixels = 0
        for (x in 0 until pixels.width) for (y in 0 until pixels.height) {
            val ink = pixels[x, y].luminance()
            if ((maxOf(ink, background) + .05f) / (minOf(ink, background) + .05f) >= 3f) contrastingPixels++
        }
        assertTrue("The settings Back arrow must contrast with the current theme", contrastingPixels >= pixels.width / 2)
    }

    private fun theme(value: String) {
        dismissKnownLauncherAnr("theme-$value")
        compose.onNodeWithContentDescription("Back to chats").performClick()
        compose.onNodeWithTag("drawer-settings").performClick()
        assertSettingsBackContrast()
        @Suppress("DEPRECATION")
        val installed = compose.activity.packageManager.getPackageInfo(compose.activity.packageName, 0)
        compose.onNodeWithTag("settings-app-version").assertIsDisplayed().assertTextEquals(
            compose.activity.getString(R.string.settings_app_version, installed.versionName, installed.longVersionCode))
        if (value == "light") {
            screenshot("settings-version.png")
            compose.onNodeWithTag("settings-section-dictation").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            compose.onNodeWithTag("settings-dictation").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            compose.onNodeWithTag("dictation-providers-title").assertIsDisplayed()
            compose.onNodeWithTag("settings-back").assertIsEnabled().performClick()
        }
        compose.onNodeWithTag("settings-section-appearance").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("settings-quick-theme-$value").performScrollTo().assertIsDisplayed().assertIsEnabled()
        compose.onNodeWithTag("settings-appearance").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("theme-$value").performScrollTo().assertIsEnabled().performClick()
        compose.waitUntil(5000) { saved().theme == value }
        compose.onNodeWithTag("settings-back").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("settings-quick-theme-$value").performScrollTo().assertIsDisplayed().assertIsSelected()
        compose.onNodeWithTag("settings-app-version").assertIsDisplayed()
        compose.leaveSettingsForChat()
    }
    @Test fun familiarChatAppearanceAndRealComposerControls() {
        dismissKnownLauncherAnr("start")
        compose.openRetainedChat()
        compose.waitUntil(20000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")
        assertEquals("dark", saved().theme)
        theme("light"); screenshot("chat-light.png")
        compose.activityRule.scenario.recreate()
        compose.waitUntil(15000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        assertEquals("light", saved().theme)
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")
        theme("system"); assertEquals("system", saved().theme)
        theme("dark"); screenshot("chat-dark.png")
        compose.onNodeWithTag("composer-add").performClick()
        compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("stop-message").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("stop-message").performClick()
        compose.waitUntil(15000) { (saved().catalog?.priority.orEmpty() + saved().catalog?.recent.orEmpty()).any { it.id == "chat-01" && it.phase == "idle" } }
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")

        compose.onNodeWithContentDescription("Back to chats").performClick()
        screenshot("chat-drawer.png")
        compose.openOverviewHistory()
        compose.onNodeWithTag("chat-chat-03").performClick()
        compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("composer-add").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("draft-input").performClick()
        compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("model-picker").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("model-picker").performClick()
        compose.onNodeWithTag("model-menu").performClick()
        compose.onNodeWithTag("model-example-reasoning").performClick()
        compose.onNodeWithTag("model-picker").performClick()
        compose.onNodeWithTag("effort-xhigh").assertIsDisplayed().performClick()
        compose.onNodeWithTag("mode-picker").assertDoesNotExist()
        compose.onNodeWithTag("composer-add").performClick()
        compose.onNodeWithTag("plugin-picker").performClick()
        compose.onNodeWithTag("plugin-search").performTextReplacement("Example tools")
        compose.onNodeWithTag("plugin-example-tools@synthetic").performClick()
        compose.onNodeWithTag("plugins-done").performScrollTo().performClick()
        compose.waitUntil(5000) { saved().composerSelections["chat-03"]?.pluginIds == listOf("example-tools@synthetic") }
        assertEquals("example-reasoning", saved().composerSelections["chat-03"]?.model)
        assertEquals("xhigh", saved().composerSelections["chat-03"]?.effort)
        compose.onNodeWithTag("plugin-selected-example-tools@synthetic").assertIsDisplayed()
        compose.onNodeWithTag("remove-plugin-example-tools@synthetic").performClick()
        compose.waitUntil(5000) { saved().composerSelections["chat-03"]?.pluginIds.isNullOrEmpty() }
        compose.onNodeWithTag("plugin-selected-example-tools@synthetic").assertDoesNotExist()
        compose.onNodeWithTag("composer-add").performClick()
        compose.onNodeWithTag("plugin-picker").performClick()
        compose.onNodeWithTag("plugin-search").performTextReplacement("missing synthetic plugin")
        compose.onNodeWithText("No matching plugins").assertIsDisplayed()
        compose.onNodeWithTag("plugin-search").performTextReplacement("Example tools")
        compose.onNodeWithTag("plugin-example-tools@synthetic").performClick()
        compose.onNodeWithTag("plugins-done").performScrollTo().performClick()
        compose.waitUntil(5000) { saved().composerSelections["chat-03"]?.pluginIds == listOf("example-tools@synthetic") }

        compose.onNodeWithTag("draft-input").performClick().performTextReplacement("First draft line\nSecond draft line")
        compose.waitUntil(5000) {
            if (Build.VERSION.SDK_INT >= 30) compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true else true
        }
        compose.onNodeWithTag("draft-input").assertTextEquals("First draft line\nSecond draft line")
        compose.waitForIdle()
        val editorState = compose.onNodeWithTag("draft-input").fetchSemanticsNode().config.getOrElse(SemanticsProperties.StateDescription) { "No editor state" }
        assertEquals("Editor must expand with the actual keyboard: $editorState", "expanded", compose.onNodeWithTag("composer-controls").fetchSemanticsNode().config[SemanticsProperties.StateDescription])
        val editorBounds = compose.onNodeWithTag("draft-input").fetchSemanticsNode().boundsInWindow
        val sendBounds = compose.onNodeWithTag("send-message").fetchSemanticsNode().boundsInWindow
        val textLayouts = mutableListOf<TextLayoutResult>()
        compose.onNodeWithTag("draft-input").performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(textLayouts) }
        val textLayout = textLayouts.single()
        assertEquals("The draft must lay out both lines: $editorState", 2, textLayout.lineCount)
        assertTrue("Both draft lines must remain fully visible above the controls: editor=$editorBounds textHeight=${textLayout.size.height} send=$sendBounds", editorBounds.height + 1f >= textLayout.size.height && editorBounds.bottom <= sendBounds.top + 1f)
        compose.onNodeWithTag("composer-add").assertIsDisplayed()
        compose.onNodeWithTag("voice-input").assertIsDisplayed()
        compose.onNodeWithTag("send-message").assertIsDisplayed()
        screenshot("chat-expanded-keyboard.png")
        compose.onNodeWithTag("draft-input").performTextReplacement("Composer scenario")
        compose.onNodeWithTag("draft-input").assertTextEquals("Composer scenario")
        compose.waitUntil(5000) { saved().drafts["chat-03"] == "Composer scenario" }
        device.waitForIdle()
        device.pressBack()
        device.waitForIdle()
        compose.waitUntil(5000) { runCatching { compose.onNodeWithTag("composer-controls").fetchSemanticsNode().config[SemanticsProperties.StateDescription] == "compact" }.getOrDefault(false) }
        compose.onNodeWithTag("draft-input").assertTextEquals("Composer scenario")
        screenshot("chat-before-dictation.png")
        if (InstrumentationRegistry.getArguments().getString("recordedDictation") == "true") {
            compose.onNodeWithTag("voice-input").performClick()
            compose.waitUntil(10000) { compose.onAllNodesWithTag("voice-recording").fetchSemanticsNodes().isNotEmpty() }
            assertEquals("Composer scenario", saved().drafts["chat-03"])
            compose.onNodeWithTag("voice-cancel").performClick()
            compose.onNodeWithTag("draft-input").assertTextEquals("Composer scenario")
            compose.onNodeWithTag("voice-input").performClick()
            compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("voice-duration").fetchSemanticsNode().config[SemanticsProperties.StateDescription].substringBefore(' ').toLong() >= 300 }.getOrDefault(false) }
            screenshot("chat-dictation.png")
            dismissKnownLauncherAnr("voice-stop")
            compose.onNodeWithTag("voice-stop").performTouchInput { doubleClick() }
            try {
                compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("draft-input").assertIsEnabled().assertTextEquals("Composer scenario Synthetic dictated text.") }.isSuccess }
                compose.waitUntil(5000) { saved().drafts["chat-03"] == "Composer scenario Synthetic dictated text." }
            } catch (failure: Throwable) {
                runCatching { screenshot("chat-after-dictation-failure.png") }
                throw failure
            }
            screenshot("chat-after-dictation.png")
            assertTrue(saved().pendingCommands.isEmpty())
        }

        compose.onNodeWithTag("composer-add").performClick()
        compose.onNodeWithTag("attach-file").performClick()
        device.waitForIdle()
        // DocumentsUI remembers its last location across app reinstall. A toolbar
        // titled Downloads is not the Downloads row in the roots drawer.
        val fixture = By.text("mobile-composer-probe.txt")
        if (!device.wait(Until.hasObject(fixture), 2000)) {
            clickPickerItem(By.desc("Show roots"))
            clickPickerItem(By.res("android:id/title").text("Downloads"))
        }
        val firstDocument = device.wait(Until.findObject(By.text("mobile-composer-probe.txt")), 5000)
        assertNotNull("First synthetic document must be available", firstDocument)
        firstDocument!!.longClick()
        clickPickerItem(By.text("mobile-composer-second.txt"))
        // The system picker has distinct package names on AOSP and Google Play images.
        clickPickerItem(By.res(Pattern.compile("com\\.(?:android|google\\.android)\\.documentsui:id/action_menu_select")).enabled(true))
        // Persisted Attachment entries exist only after a successful upload.
        compose.waitUntil(15000) { saved().attachments["chat-03"]?.count { it.name in setOf("mobile-composer-probe.txt", "mobile-composer-second.txt") } == 2 }
        assertTrue("The real picker must upload the complete file above the old two MiB cap", saved().attachments["chat-03"]!!.single { it.name == "mobile-composer-probe.txt" }.size > 2 * 1024 * 1024)
        compose.onNodeWithText("mobile-composer-probe.txt").assertIsDisplayed()
        screenshot("chat-ready-to-send.png")
        val beforeSend = saved()
        val existingTurnIds = beforeSend.snapshots["chat-03"]!!.page.turns.map { it.id }.toSet()
        val sentText = beforeSend.drafts["chat-03"]!!
        val expectedAttachmentNames = beforeSend.attachments["chat-03"].orEmpty().map { it.name }
        compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
        compose.waitUntil(20000) { saved().drafts["chat-03"].isNullOrEmpty() && saved().pendingCommands.isEmpty() }
        var ownTurn: Turn? = null
        try {
            compose.waitUntil(15000) {
                ownTurn = saved().snapshots["chat-03"]?.page?.turns?.find { turn -> turn.id !in existingTurnIds && turn.messages.any { it.role == "user" && it.text == sentText && it.attachments.map { attachment -> attachment.name } == expectedAttachmentNames } && turn.messages.any { it.role == "assistant" && it.text.contains("You can continue this conversation on your PC.") } }
                ownTurn != null
            }
        } catch (failure: Throwable) {
            // Preserve the actual rendered error and synthetic history before ActivityScenario closes.
            screenshot("chat-send-failure.png")
            File(compose.activity.getExternalFilesDir(null), "chat-send-diagnostic.txt").writeText(buildString {
                appendLine("Expected text: $sentText")
                appendLine("Expected files: $expectedAttachmentNames")
                appendLine("Selected: ${saved().selectedId}")
                appendLine("Latest turns: ${saved().snapshots["chat-03"]?.page?.turns?.takeLast(3)}")
                appendLine(compose.onRoot(useUnmergedTree = true).printToString().take(32768))
            })
            throw failure
        }
        val turn = ownTurn!!
        val assistantId = turn.messages.last { it.role == "assistant" && it.text.contains("You can continue this conversation on your PC.") }.id
        val ownerTag = "timeline-event-$assistantId"
        val ownReplyTail = hasText("You can continue this conversation on your PC.") and hasAnyAncestor(hasTestTag(ownerTag))
        compose.waitUntil(15000) { runCatching { compose.onNode(ownReplyTail).assertIsDisplayed() }.isSuccess }
        compose.onNode(ownReplyTail).assertIsDisplayed()
        assertTrue(saved().attachments["chat-03"].isNullOrEmpty())
        screenshot("chat-markdown-dark.png")
        theme("light"); screenshot("chat-markdown-light.png"); theme("dark")
        compose.activityRule.scenario.recreate()
        compose.waitUntil(15000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        assertEquals("chat-03", saved().selectedId)
        assertEquals("example-reasoning", saved().composerSelections["chat-03"]?.model)
    }
}
