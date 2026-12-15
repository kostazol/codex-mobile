package dev.codex.mobile

import android.content.Intent
import android.graphics.Bitmap
import android.os.Bundle
import android.os.SystemClock
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.BySelector
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.UiObject2
import androidx.test.uiautomator.Until
import java.io.ByteArrayOutputStream
import java.io.File
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test

class MessageAttachmentsScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()
    private lateinit var controller: MobileController
    private var attachmentTapEvidence = "No attachment tap yet"
    private var readerChoiceEvidence = "No external reader choice yet"
    private val device get() = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
    private fun visibleAction(selector: BySelector): UiObject2? {
        var node = device.findObject(selector) ?: return null
        val screen = android.graphics.Rect(0, 0, device.displayWidth, device.displayHeight)
        val labelBounds = node.visibleBounds
        readerChoiceEvidence = "label=$labelBounds; screen=$screen"
        if (labelBounds.isEmpty || !screen.contains(labelBounds)) return null
        while (!node.isClickable) node = node.parent ?: return null
        val actionBounds = node.visibleBounds
        readerChoiceEvidence += "; action=$actionBounds; enabled=${node.isEnabled}"
        return node.takeIf { it.isEnabled && !actionBounds.isEmpty && screen.contains(actionBounds) }
    }
    private fun chooseExternalReader() {
        var action: UiObject2? = null
        // Chooser accessibility nodes can exist below the display while its
        // sheet is entering. Existence/enabled on the non-clickable label is
        // insufficient: wait for the actual target in the touch viewport.
        compose.waitUntil(5000) {
            action = runCatching { visibleAction(By.text("Attachment test reader")) }.getOrNull()
            action != null
        }
        action!!.click()
    }
    private fun readerShows(selector: BySelector): Boolean {
        try {
            compose.waitUntil(5000) {
                // Some platform resolvers require a second explicit confirmation.
                // Wait for its enabled, visible action rather than a one-shot lookup.
                runCatching { visibleAction(By.text("Just once"))?.click() }
                device.hasObject(selector)
            }
        } catch (_: ComposeTimeoutException) { return false }
        return device.hasObject(selector)
    }
    private fun screenshot(name: String, settle: Boolean = true) {
        val file = File(compose.activity.getExternalFilesDir(null), name)
        if (!settle) { assertTrue(device.takeScreenshot(file)); return }
        compose.waitForIdle(); device.waitForIdle()
        var previous: Bitmap? = null
        var unchangedSince = SystemClock.elapsedRealtime()
        try {
            compose.waitUntil(5000) {
                assertTrue(device.takeScreenshot(file))
                val current = requireNotNull(android.graphics.BitmapFactory.decodeFile(file.path))
                val identical = previous?.sameAs(current) == true
                if (!identical) unchangedSince = SystemClock.elapsedRealtime()
                previous?.recycle(); previous = current
                identical && SystemClock.elapsedRealtime() - unchangedSince >= 200
            }
        } finally { previous?.recycle() }
    }
    private fun expose(tag: String, unmerged: Boolean = false) {
        val density = compose.activity.resources.displayMetrics.density
        repeat(6) {
            // Semantics bounds are clipped by the viewport. Use the actual layout
            // extent when positioning larger images, without fling overshoot.
            val box = compose.onNodeWithTag(tag, useUnmergedTree = unmerged).getUnclippedBoundsInRoot()
            val image = Rect(box.left.value * density, box.top.value * density, box.right.value * density, box.bottom.value * density)
            val history = compose.onNodeWithTag("history-list").fetchSemanticsNode().boundsInRoot
            val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
            val composer = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot
            val safeTop = maxOf(history.top, header.bottom) + 8f
            val safeBottom = minOf(history.bottom, composer.top) - 8f
            assertTrue("Attachment must fit the unobscured viewport: $image", image.height <= safeBottom - safeTop)
            if (image.top >= safeTop && image.bottom <= safeBottom) return
            val shift = image.center.y - (safeTop + safeBottom) / 2f
            val reverse = compose.onNodeWithTag("history-list").fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].reverseScrolling
            attachmentTapEvidence += "\nexpose=$tag; bounds=$image; safe=$safeTop..$safeBottom; shift=$shift; reverse=$reverse"
            compose.onNodeWithTag("history-list").performSemanticsAction(SemanticsActions.ScrollBy) {
                it(0f, if (reverse) -shift else shift)
            }
            compose.waitForIdle(); device.waitForIdle()
        }
    }
    private fun visibleThumbnail(attachment: MessageAttachment) {
        val imageTag = "message-image-${attachment.id}"
        expose(imageTag, unmerged = true)
        val image = compose.onNodeWithTag(imageTag, useUnmergedTree = true).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
        val composer = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot
        assertTrue("The entire thumbnail must be between the header and composer: $image", image.top >= header.bottom + 8 && image.bottom <= composer.top - 8)
    }
    private fun failureEvidence() {
        if (!::controller.isInitialized) return
        val state = controller.state.value
        val evidence = buildString {
            appendLine("selected=${state.selectedId}; active=${state.mediaActive}; capability=${state.session?.capabilities?.historicalAttachments}; preview=${state.mediaPreview}")
            appendLine(attachmentTapEvidence)
            appendLine(readerChoiceEvidence)
            state.messageMedia.forEach { (target, media) ->
                val decode = media.body?.let { body -> runCatching {
                    val bitmap = decodeMessageImage(body.bytes)
                    "${bitmap.width}x${bitmap.height}".also { bitmap.recycle() }
                }.fold({ it }, { it.javaClass.simpleName }) }
                val tag = "message-image-${target.attachmentId}"
                val merged = compose.onAllNodesWithTag(tag).fetchSemanticsNodes()
                val unmerged = compose.onAllNodesWithTag(tag, useUnmergedTree = true).fetchSemanticsNodes()
                val safeError = media.error?.take(300)?.takeUnless { it.contains(":\\") || it.contains("://") } ?: if (media.error == null) null else "Redacted path or URL"
                appendLine("target=$target; busy=${media.busy}; bytes=${media.body?.bytes?.size}; mime=${media.body?.mimeType}; error=$safeError; decode=$decode; merged=${merged.size}; unmerged=${unmerged.size}; bounds=${unmerged.map { it.boundsInWindow }}")
            }
        }
        File(compose.activity.getExternalFilesDir(null), "message-attachments-diagnostic.txt").writeText(evidence)
        device.dumpWindowHierarchy(File(compose.activity.getExternalFilesDir(null), "message-attachments-hierarchy.xml"))
        InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putString("attachmentDiagnostic", evidence) })
        screenshot("message-attachments-failure.png", settle = false)
    }
    private fun card(attachment: MessageAttachment): SemanticsNodeInteraction {
        val tag = "message-attachment-${attachment.id}"
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag(tag))
        return compose.onNodeWithTag(tag).assertIsDisplayed()
    }
    private fun open(attachment: MessageAttachment) {
        val tag = "message-attachment-${attachment.id}"
        card(attachment)
        expose(tag)
        val target = compose.onNodeWithTag(tag).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val history = compose.onNodeWithTag("history-list").fetchSemanticsNode().boundsInRoot
        val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
        val composer = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot
        val latest = compose.onAllNodesWithTag("scroll-to-latest").fetchSemanticsNodes().singleOrNull()?.boundsInRoot
        val point = Offset(target.left + target.width * .25f, target.center.y)
        attachmentTapEvidence = "attachment=${attachment.id}; card=$target; point=$point; history=$history; header=$header; composer=$composer; latest=$latest"
        assertTrue("The complete attachment card must be exposed below the header and above the composer: $attachmentTapEvidence", target.top >= maxOf(history.top, header.bottom) + 8f && target.bottom <= minOf(history.bottom, composer.top) - 8f)
        assertTrue("The actual attachment tap must avoid floating controls: $attachmentTapEvidence", !header.contains(point) && latest?.contains(point) != true)
        compose.onNodeWithTag(tag).performTouchInput { click(Offset(width * .25f, centerY)) }
        compose.waitUntil(10000) { compose.onAllNodesWithTag("message-media-preview").fetchSemanticsNodes().isNotEmpty() }
    }
    @Test fun historicalImagesAndFilesUseNativePreviewAndTemporaryReadOnlyExport() {
        try {
        compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(15000) { controller.state.value.history != null }
        val originalId = controller.state.value.selectedId
        val originalDraft = controller.state.value.draft
        val bitmap = Bitmap.createBitmap(2048, 1024, Bitmap.Config.ARGB_8888)
        val encoded = ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
        bitmap.recycle()
        val sampled = decodeMessageImage(encoded)
        assertEquals(1024, sampled.width); assertEquals(512, sampled.height); sampled.recycle()
        assertTrue(runCatching { decodeMessageImage(byteArrayOf(1, 2, 3)) }.isFailure)

        compose.onNodeWithContentDescription("Back to chats").performClick()
        compose.openOverviewHistory()
        compose.onNodeWithTag("chat-list").performScrollToNode(hasTestTag("chat-chat-04"))
        compose.onNodeWithTag("chat-chat-04").performClick()
        compose.waitUntil(15000) { controller.state.value.timelines["chat-04-turn-35"]?.current == true }
        val message = controller.state.value.timelines["chat-04-turn-35"]!!.page!!.events.mapNotNull { it.message }.single { it.attachments.size == 4 }
        assertEquals("Please inspect these attachments.", message.text)
        assertFalse(message.text.contains("Attached file:")); assertFalse(message.text.contains("Synthetic\\"))
        val image = message.attachments.first { it.kind == "image" && it.canOpen }
        card(image)
        compose.waitUntil(15000) { compose.onAllNodesWithTag("message-image-${image.id}", useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty() }
        visibleThumbnail(image)
        compose.onNodeWithTag("message-image-${image.id}", useUnmergedTree = true).assertIsDisplayed()
        screenshot("message-attachments.png")
        open(image)
        compose.waitUntil(10000) { compose.onAllNodesWithTag("message-media-image").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("message-media-image").assertIsDisplayed()
        screenshot("message-image-preview.png")
        if (controller.state.value.theme == "dark") {
            val box = compose.onNodeWithTag("message-media-image").fetchSemanticsNode().boundsInWindow
            val source = decodeMessageImage(controller.state.value.messageMedia[MessageMediaTarget("chat-04", "chat-04-turn-35", message.id, image.id)]!!.body!!.bytes)
            val drawnHeight = source.height * minOf(box.width / source.width, box.height / source.height)
            source.recycle()
            val blank = (box.height - drawnHeight) / 2f
            if (blank > 8) {
                val pixels = requireNotNull(android.graphics.BitmapFactory.decodeFile(File(compose.activity.getExternalFilesDir(null), "message-image-preview.png").path))
                try { assertEquals("Settled preview canvas must be opaque black", android.graphics.Color.BLACK, pixels.getPixel(box.center.x.toInt(), (box.top + blank / 2).toInt())) }
                finally { pixels.recycle() }
            }
        }
        compose.onNodeWithTag("message-media-close").performClick()

        val missing = message.attachments.single { it.name == "missing-history.png" }
        open(missing)
        val missingTarget = MessageMediaTarget("chat-04", "chat-04-turn-35", message.id, missing.id)
        compose.waitUntil(15000) { controller.state.value.messageMedia[missingTarget]?.error != null }
        compose.onNode(hasText("The original synthetic attachment is missing.") and hasAnyAncestor(hasTestTag("message-media-preview"))).assertIsDisplayed()
        compose.onNodeWithTag("message-media-open").assertIsNotEnabled()
        compose.onNodeWithTag("message-media-retry").assertIsEnabled().performClick()
        compose.waitUntil(15000) { controller.state.value.messageMedia[missingTarget]?.let { !it.busy && it.error != null } == true }
        screenshot("message-attachment-missing.png")
        compose.onNodeWithTag("message-media-close").performClick()
        val unavailable = message.attachments.single { !it.canOpen }
        open(unavailable)
        compose.onNodeWithTag("message-media-retry").assertIsNotEnabled()
        compose.onNodeWithTag("message-media-open").assertIsNotEnabled()
        compose.onNodeWithTag("message-media-close").performClick()

        val file = message.attachments.single { it.kind == "file" }
        open(file)
        compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("message-media-open").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("message-media-open").performClick()
        chooseExternalReader()
        assertTrue("The external UID must receive actual file bytes with a read-only grant", readerShows(By.textContains("Read-only attachment opened\nSynthetic historical file contents.")))
        screenshot("message-file-reader.png")
        device.findObject(By.text("Return to conversation")).click()
        compose.waitUntil(10000) { controller.state.value.mediaActive && File(compose.activity.cacheDir, "message-exports").listFiles().isNullOrEmpty() }
        compose.activity.startActivity(Intent().setClassName(InstrumentationRegistry.getInstrumentation().context.packageName, MessageAttachmentReaderActivity::class.java.name).putExtra("mode", "verify-closed"))
        assertTrue("The external URI grant must be revoked on return", device.wait(Until.hasObject(By.text("Read permission revoked")), 5000))
        device.findObject(By.text("Return to conversation")).click()
        compose.waitUntil(15000) { controller.state.value.mediaActive && controller.state.value.history != null }
        open(file)
        compose.waitUntil(15000) { runCatching { compose.onNodeWithTag("message-media-open").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("message-media-open").performClick()
        chooseExternalReader()
        assertTrue("Opening the same filename again must issue a different read-only URI", readerShows(By.textContains("Unique export URI")))
        assertTrue(device.hasObject(By.textContains("Read-only attachment opened\nSynthetic historical file contents.")))
        device.findObject(By.text("Return to conversation")).click()
        compose.waitUntil(10000) { controller.state.value.mediaActive && File(compose.activity.cacheDir, "message-exports").listFiles().isNullOrEmpty() }

        val only = controller.state.value.history!!.turns.single { it.id == "chat-04-turn-34" }.messages.single { it.role == "user" }
        if (controller.state.value.timelines["chat-04-turn-34"]?.page == null) {
            compose.loadEarlierPageFromTop()
            compose.waitUntil(15000) { controller.state.value.timelines["chat-04-turn-34"]?.page != null }
        }
        assertEquals("", only.text); assertEquals(1, only.attachments.size)
        val onlyImage = only.attachments.single()
        card(onlyImage)
        compose.waitUntil(15000) { compose.onAllNodesWithTag("message-image-${onlyImage.id}", useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty() }
        visibleThumbnail(onlyImage)
        compose.onNodeWithTag("message-image-${onlyImage.id}", useUnmergedTree = true).assertIsDisplayed()
        screenshot("message-attachment-only.png")
        compose.onNodeWithContentDescription("Back to chats").performClick()
        compose.openOverviewHistory()
        compose.onNodeWithTag("chat-list").performScrollToNode(hasTestTag("chat-$originalId"))
        compose.onNodeWithTag("chat-$originalId").performClick()
        compose.waitUntil(15000) { controller.state.value.selectedId == originalId }
        compose.onNodeWithTag("draft-input").assertTextContains(originalDraft)
        } catch (failure: Throwable) {
            runCatching { failureEvidence() }
            throw failure
        }
    }
}
