package dev.codex.mobile

import android.os.Build
import android.os.Bundle
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.Surface
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.test.assertHasClickAction
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.click
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTouchInput
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.BySelector
import androidx.test.uiautomator.Configurator
import androidx.test.uiautomator.StaleObjectException
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.UiObject2
import java.io.File
import java.security.MessageDigest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class VisualizationPreviewScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val device get() = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())

    @Test fun visualizationLinkOpensThreeInteractiveDesignsInTheApp() {
        val marker = "codex-visualization:" + "a".repeat(64)
        val name = "designs.html"
        val before = "Compare the device layouts."
        val after = "The devices stay paired."
        showAttachment(name, marker, carouselHtml, "$before\n[$name](<$marker>)\n$after")

        try {
            val button = visualizationOpenButton(name)
            val bounds = button.fetchSemanticsNode().boundsInRoot
            val preceding = compose.onNodeWithText(before).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val following = compose.onNodeWithText(after).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("The preview button belongs between its surrounding paragraphs",
                preceding.bottom <= bounds.top && bounds.bottom <= following.top)

            button.performClick()
            compose.onNodeWithTag("message-visualization").assertIsDisplayed()
            compose.onNodeWithTag("message-media-close").performClick()

            visualizationOpenButton(name).performTouchInput { click(center) }
            compose.onNodeWithTag("file-link-preview").assertDoesNotExist()
            compose.onNodeWithTag("message-visualization").assertIsDisplayed()
            compose.onNodeWithTag("message-file-text").assertDoesNotExist()

            awaitText("Devices on the home screen")
            tapControl("Next design")
            awaitText("Compact tray window")
            tapControl("Open device details")
            awaitText("Device details shown")
            tapControl("Next design")
            awaitText("Device list and inspector")
            tapControl("Previous design")
            awaitText("Device details shown")
            tapControl("Previous design")
            awaitText("Devices on the home screen")

            tapControl("Check preview isolation")
            awaitText("Parent access and popups blocked")
            awaitText("Outbound connections blocked")

            compose.onNodeWithTag("message-media-close").performClick()
            compose.onNodeWithTag("message-visualization").assertDoesNotExist()
            visualizationOpenButton(name)
        } catch (failure: Throwable) {
            captureSyntheticPreview("visualization-synthetic-failure")
            throw failure
        }

        checkReportedVisualizationIfProvided(marker)
    }

    @Test fun ordinaryHtmlKeepsTheFilePreviewWithoutRunningScripts() {
        val html = "<p>Ordinary document</p><script>document.body.textContent = 'Unexpected execution'</script>"
        showAttachment("ordinary.html", "C:/workspace/ordinary.html", html)

        compose.onNodeWithTag("message-visualization-open").assertDoesNotExist()
        compose.onNodeWithText("ordinary.html").performTouchInput { click(center) }
        compose.onNodeWithTag("file-link-preview").performClick()
        compose.onNodeWithTag("message-visualization").assertDoesNotExist()
        compose.waitUntil(5000) { compose.onAllNodesWithTag("message-file-text").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("message-file-text").assertTextEquals(html)
    }

    @Test fun workspaceHtmlRequiresExplicitPreviewAndBackRestoresTheFile() {
        val name = "switcher-preview.html"
        val mime = "application/octet-stream"
        try {
            showAttachment(name, "C:/workspace/$name", carouselHtml, mime = mime)
            openWorkspaceFile(name)
            openInteractiveHtml()
            awaitText("Devices on the home screen")
            tapControl("Next design")
            awaitText("Compact tray window")
            tapControl("Open device details")
            awaitText("Device details shown")

            device.pressBack()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("message-visualization").fetchSemanticsNodes().isEmpty() }
            compose.onNodeWithTag("message-media-preview").assertIsDisplayed()
            compose.onNodeWithTag("message-media-open").assertIsDisplayed().assertIsEnabled()
            compose.onNodeWithTag("message-html-open").assertIsDisplayed().assertIsEnabled()
            compose.onNodeWithTag("message-media-close").assertIsEnabled().performClick()
            openWorkspaceFile(name)
            compose.onNodeWithTag("message-html-open").assertIsDisplayed().assertIsEnabled()
            compose.onNodeWithTag("message-media-close").assertIsEnabled().performClick()

            showAttachment("notes.txt", "C:/workspace/notes.txt", carouselHtml, mime = mime)
            openWorkspaceFile("notes.txt")
            compose.onNodeWithTag("message-html-open").assertDoesNotExist()
            compose.onNodeWithTag("message-media-close").assertIsEnabled().performClick()
        } catch (failure: Throwable) {
            captureSyntheticPreview("workspace-html-synthetic-failure")
            throw failure
        }

        if (InstrumentationRegistry.getArguments().getString("switcherPreview") != "yes") return
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val command = instrumentation.uiAutomation.executeShellCommand("cat /data/local/tmp/switcher-preview.html")
        val bytes = ParcelFileDescriptor.AutoCloseInputStream(command).use { it.readBytes() }
        val html = bytes.toString(Charsets.UTF_8)
        assertTrue("The staged switcher preview should contain both controls", html.contains("Чат") && html.contains("Меню"))
        showAttachment(name, "C:/workspace/$name", html, mime = mime)
        openWorkspaceFile(name)
        openInteractiveHtml()
        awaitText("Чат")
        tapControl("Меню")
        awaitText("Меню чата")
        tapControl("Список")
        awaitText("Все ПК")
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "quick-webview.png")))
        val digest = MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
        instrumentation.sendStatus(2, Bundle().apply { putString("switcherPreviewSha256", digest) })
    }

    private fun openWorkspaceFile(name: String) {
        compose.onNodeWithTag("message-visualization-open").assertDoesNotExist()
        compose.onNodeWithText(name).assertIsDisplayed().performTouchInput { click(center) }
        compose.onNodeWithTag("file-link-preview").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("message-media-preview").assertIsDisplayed()
        compose.onNodeWithTag("message-visualization").assertDoesNotExist()
        compose.onNodeWithTag("message-media-open").assertIsDisplayed().assertIsEnabled()
    }

    private fun openInteractiveHtml() {
        compose.onNodeWithTag("message-html-open").assertIsDisplayed().assertIsEnabled().performClick()
        // The spinner and the WebView share a tag. Keep the Compose test clock
        // moving while the document is prepared off the UI thread, before
        // handing control to UiAutomator (which cannot advance Compose frames).
        val loading = androidx.compose.ui.test.SemanticsMatcher.keyIsDefined(
            androidx.compose.ui.semantics.SemanticsProperties.ProgressBarRangeInfo)
        compose.waitUntil(15000) {
            compose.onAllNodes(loading, useUnmergedTree = true).fetchSemanticsNodes().isEmpty()
        }
        compose.onNodeWithTag("message-visualization").assertIsDisplayed()
    }

    private fun visualizationOpenButton(name: String): SemanticsNodeInteraction {
        val label = if (compose.activity.resources.configuration.locales[0]?.language == "ru") {
            "Посмотреть макет"
        } else {
            "View interactive preview"
        }
        val button = compose.onNodeWithTag("message-visualization-open")
            .assertIsDisplayed().assertTextEquals(label).assertHasClickAction()
        compose.onNodeWithText(name, substring = true, useUnmergedTree = true).assertDoesNotExist()
        return button
    }

    private fun showAttachment(name: String, link: String, html: String, messageText: String = "[$name](<$link>)",
        mime: String = "text/html; charset=utf-8") {
        val target = MessageMediaTarget("fixture-chat", "fixture-turn", "fixture-answer", "fixture-attachment")
        val attachment = MessageAttachment(target.attachmentId, target.messageId, name, "file", canOpen = true, linkTarget = link)
        val message = Message(target.messageId, "assistant", messageText, attachments = listOf(attachment))
        val body = MessageMediaBody(html.toByteArray(Charsets.UTF_8), mime)
        var preview by mutableStateOf<MessageMediaTarget?>(null)
        val owner = MessageMediaUiOwner(UiConnection("https://visualization.invalid", "fixture-server", "fixture-account"),
            target.threadId, null, true, "fixture-device")
        val actions = object : MessageMediaUiActions {
            override fun currentMessageMediaOwner() = owner.copy(preview = preview)
            override fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) = Unit
            override fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) {
                val requested = MessageMediaTarget(target.threadId, turnId, messageId, attachmentId)
                assertEquals("The visual must open the same source-linked attachment", target, requested)
                preview = requested
            }
            override fun closeMessagePreview() { preview = null }
        }
        compose.setFixtureContent {
            ChatTheme("dark") {
                Surface(Modifier.fillMaxSize()) {
                    Box(Modifier.safeDrawingPadding()) { MessageMarkdown(message, target.turnId, actions) }
                    val opened = preview
                    MessageAttachmentPreview(MessageMediaUiState(actions.currentMessageMediaOwner(),
                        if (opened == null) emptyMap() else mapOf(target to MessageMediaState(body = body)),
                        "dark", attachment.takeIf { opened == target }), actions)
                }
            }
        }
    }

    private fun awaitText(label: String) {
        assertTrue("The rendered visualization should show $label", waitForVisibleNode(label, 15000) != null)
    }

    private fun tapControl(label: String) {
        val button = waitForVisibleNode(label, 15000, allowContentDescription = true)
            ?: error("The rendered visualization control is missing or disabled: $label")
        tapControl(button)
    }

    private fun tapControl(button: UiObject2) {
        assertTrue("The visualization control must be enabled before tapping", button.isEnabled)
        button.click()
        clearAccessibilityCache()
    }

    private fun waitForVisibleNode(label: String, timeout: Long, allowContentDescription: Boolean = false): UiObject2? {
        val deadline = SystemClock.uptimeMillis() + timeout
        do {
            val match = findVisibleNode(By.text(label))
                ?: if (allowContentDescription) findVisibleNode(By.desc(label)) else null
            if (match != null) return match
            SystemClock.sleep(125)
        } while (SystemClock.uptimeMillis() < deadline)
        return null
    }

    private fun findVisibleNode(selector: BySelector): UiObject2? {
        clearAccessibilityCache()
        return try {
            device.findObject(selector.enabled(true))?.takeIf { !it.visibleBounds.isEmpty }
        } catch (_: StaleObjectException) {
            null
        }
    }

    private fun clearAccessibilityCache() {
        // WebView can redraw a variant before UiAutomator's cached virtual node tree changes.
        // Reuse UiDevice's automation flags to keep its connection and event listeners intact.
        if (Build.VERSION.SDK_INT >= 34) {
            val flags = Configurator.getInstance().uiAutomationFlags
            InstrumentationRegistry.getInstrumentation().getUiAutomation(flags).clearCache()
        }
    }

    // Keep the rendered synthetic UI available before the Compose JUnit rule tears it down.
    private fun captureSyntheticPreview(name: String) {
        val directory = compose.activity.getExternalFilesDir(null) ?: return
        runCatching { device.takeScreenshot(File(directory, "$name.png"), 0.5f, 85) }
        clearAccessibilityCache()
        runCatching { device.dumpWindowHierarchy(File(directory, "$name.xml")) }
        println("Synthetic visualization diagnostics $name.png and $name.xml")
    }

    private fun checkReportedVisualizationIfProvided(marker: String) {
        val path = "/data/local/tmp/report-visualization.html"
        if (InstrumentationRegistry.getArguments().getString("optionalRealVisualization") != path) return
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val command = instrumentation.uiAutomation.executeShellCommand("cat $path")
        val bytes = ParcelFileDescriptor.AutoCloseInputStream(command).use { it.readBytes() }
        val html = bytes.toString(Charsets.UTF_8)
        assertTrue("The privately staged fragment must belong to the reported visualization", html.contains("id=\"bridge-designs\""))
        showAttachment("bridge-designs.html", marker, html)

        visualizationOpenButton("bridge-designs.html").performTouchInput { click(center) }
        compose.onNodeWithTag("message-visualization").assertIsDisplayed()
        awaitText("Codex Mobile Bridge")
        awaitVisibleInReportedVisualization("1 / 3", scrollDown = true)
        tapControl(awaitVisibleInReportedVisualization("Следующий вариант", scrollDown = true))
        awaitVisibleInReportedVisualization("2 / 3", scrollDown = true)
        tapControl(awaitVisibleInReportedVisualization("Телефоны · 2", scrollDown = false))
        awaitVisibleInReportedVisualization("Скрыть телефоны", scrollDown = false)
        tapControl(awaitVisibleInReportedVisualization("Следующий вариант", scrollDown = true))
        awaitVisibleInReportedVisualization("3 / 3", scrollDown = true)
        awaitVisibleInReportedVisualization("Подключение", scrollDown = false)
        tapControl(awaitVisibleInReportedVisualization("Предыдущий вариант", scrollDown = true))
        awaitVisibleInReportedVisualization("Скрыть телефоны", scrollDown = false)

        compose.onNodeWithTag("message-media-close").performClick()
        compose.onNodeWithTag("message-visualization").assertDoesNotExist()
        visualizationOpenButton("bridge-designs.html")
        val digest = MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
        instrumentation.sendStatus(2, Bundle().apply { putString("reportedVisualizationSha256", digest) })
    }

    private fun awaitVisibleInReportedVisualization(label: String, scrollDown: Boolean): UiObject2 {
        repeat(6) {
            waitForVisibleNode(label, 1100, allowContentDescription = true)?.let { return it }
            val middle = device.displayWidth / 2
            val upper = device.displayHeight / 4
            val lower = device.displayHeight * 3 / 4
            device.swipe(middle, if (scrollDown) lower else upper, middle, if (scrollDown) upper else lower, 20)
            clearAccessibilityCache()
        }
        error("The reported visualization did not expose $label")
    }

    private val carouselHtml = """
        <div class="viz-carousel" aria-label="Device manager designs"
             data-previous-label="Previous design" data-next-label="Next design">
            <section data-variant="Home" aria-label="Home">
                <h2>Devices on the home screen</h2>
                <button id="isolation">Check preview isolation</button>
                <p id="isolation-result" aria-live="polite"></p>
                <p id="network-result" aria-live="polite"></p>
            </section>
            <section data-variant="Tray" aria-label="Tray" hidden>
                <h2>Compact tray window</h2>
                <button id="details">Open device details</button>
                <p id="details-result" aria-live="polite"></p>
            </section>
            <section data-variant="Inspector" aria-label="Inspector" hidden>
                <h2>Device list and inspector</h2>
            </section>
        </div>
        <script>
            document.getElementById('details').addEventListener('click', () => {
                document.getElementById('details-result').textContent = 'Device details shown';
            });
            document.addEventListener('securitypolicyviolation', (event) => {
                if (event.effectiveDirective === 'connect-src' && event.blockedURI.startsWith('https://blocked-visualization.invalid')) {
                    document.getElementById('network-result').textContent = 'Outbound connections blocked';
                }
            });
            document.getElementById('isolation').addEventListener('click', () => {
                let parentBlocked = false;
                try { void window.top.document; } catch (error) { parentBlocked = error.name === 'SecurityError'; }
                const popupBlocked = window.open('about:blank', '_blank') === null;
                document.getElementById('isolation-result').textContent = parentBlocked && popupBlocked
                    ? 'Parent access and popups blocked' : 'Preview isolation failed';
                fetch('https://blocked-visualization.invalid/fixture').catch(() => {});
            });
        </script>
    """.trimIndent()
}
