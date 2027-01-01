package dev.codex.mobile

import android.graphics.Bitmap
import android.os.Bundle
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.material3.Surface
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.graphics.Color
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import kotlinx.coroutines.runBlocking
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import java.io.ByteArrayOutputStream
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Shipped preview with synthetic bytes, including a generic workspace-file descriptor. */
class ImagePreviewScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private fun semanticsTree(): String {
        val roots = compose.onAllNodes(isRoot(), useUnmergedTree = true)
        return roots.fetchSemanticsNodes().indices.joinToString("\n") { roots[it].printToString() }.take(65536)
    }
    private fun capture(name: String) {
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        val file = File(compose.activity.getExternalFilesDir(null), name)
        compose.waitForIdle(); device.waitForIdle()
        var previous: Bitmap? = null
        var unchangedSince = android.os.SystemClock.elapsedRealtime()
        try {
            compose.waitUntil(5000) {
                assertTrue(device.takeScreenshot(file))
                val current = requireNotNull(android.graphics.BitmapFactory.decodeFile(file.path))
                val same = previous?.sameAs(current) == true
                if (!same) unchangedSince = android.os.SystemClock.elapsedRealtime()
                previous?.recycle(); previous = current
                same && android.os.SystemClock.elapsedRealtime() - unchangedSince >= 200
            }
        } finally { previous?.recycle() }
    }
    private fun png(): ByteArray {
        val bitmap = Bitmap.createBitmap(400, 200, Bitmap.Config.ARGB_8888)
        for (y in 0 until 200) for (x in 0 until 400) bitmap.setPixel(x, y,
            if (x < 200) { if (y < 100) android.graphics.Color.RED else android.graphics.Color.BLUE }
            else { if (y < 100) android.graphics.Color.GREEN else android.graphics.Color.YELLOW })
        return ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it); bitmap.recycle() }.toByteArray()
    }
    private fun preview(kind: String, name: String, body: MessageMediaBody): ScreenState {
        val attachment = MessageAttachment("picture", "answer", name, kind, canOpen = true,
            linkTarget = if (kind == "file") "C:/workspace/$name" else null)
        val target = MessageMediaTarget("reference-chat", "turn", "answer", "picture")
        return ScreenState(selectedId = "reference-chat", mediaActive = true, mediaPreview = target,
            history = HistoryPage(1, "reference-chat", listOf(Turn("turn", "completed", messages = listOf(
                Message("answer", "assistant", "", attachments = listOf(attachment))))), revision = "preview", observedAt = 1),
            messageMedia = mapOf(target to MessageMediaState(body = body)))
    }
    @Test fun genericWorkspacePngOpensAsImageAndNonImagesRetainFileFallback() {
        val picture = preview("file", "02-object-and-explanation.png", MessageMediaBody(png(), "application/octet-stream"))
        val text = preview("file", "plain.txt", MessageMediaBody("Synthetic text".toByteArray(), "text/plain"))
        val invalid = preview("file", "invalid.png", MessageMediaBody(byteArrayOf(1, 2, 3), "application/octet-stream"))
        val pages = listOf(picture, text, invalid)
        val attachments = pages.mapIndexed { index, page -> page.messageMediaUi(true).previewAttachment!!.copy(id = "file-$index") }
        val bodies = pages.map { it.messageMedia.values.single().body!! }
        val message = Message("answer", "assistant", "[View PNG](<${attachments[0].linkTarget}>)", attachments = attachments)
        val history = HistoryPage(1, "reference-chat", listOf(Turn("turn", "completed", messages = listOf(message))), revision = "source-files", observedAt = 1)
        val caps = Capabilities(historicalAttachments = true)
        val session = Session(1, "reference-server", "reference-account", caps, "reference-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val reads = mutableListOf<List<String>>()
        val api = object : MobileApi {
            override suspend fun pair(secret: String, operationId: String) = session
            override suspend fun refresh(token: String, operationId: String) = session
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, caps)
            override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("reference-chat", "Image fixture", 1, "idle")), revision = "files", observedAt = 1, activityCoverage = "observed"))
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(history)
            override suspend fun messageMedia(token: String, id: String, turnId: String, attachment: MessageAttachment,
                requireActive: () -> Unit): MessageMediaState {
                reads += listOf(id, turnId, attachment.itemId, attachment.id)
                return MessageMediaState(body = bodies[attachments.indexOfFirst { it.id == attachment.id }])
            }
            override suspend fun logout(token: String) {}
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://reference.invalid", session = session, selectedId = "reference-chat", drafts = mapOf("reference-chat" to "Keep this independent draft"), theme = "dark")
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val controller = MobileController({ api }, store, scope)
        val execution = MobileExecution(computation = Dispatchers.Main.immediate)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.runOnIdle { controller.foreground() }
            compose.waitUntil(5000) { controller.state.value.history != null && controller.state.value.mediaActive }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                CompositionLocalProvider(LocalMobileExecution provides execution) {
                    ChatTheme("dark") {
                        Surface {
                            Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp)) {
                                MessageView(message, "turn", state, controller)
                                MessageAttachmentPreview(state.messageMediaUi(includePreview = true), controller.messageMediaUiActions)
                            }
                        }
                    }
                }
            }
            compose.onNodeWithText("View PNG").performTouchInput { click(center) }
            compose.onNodeWithTag("file-link-preview").assertIsEnabled().performTouchInput { click(center) }
            try {
                compose.waitUntil(15_000) { compose.onAllNodesWithTag("message-media-image").fetchSemanticsNodes().isNotEmpty() }
            } catch (failure: Throwable) {
                val state = controller.state.value
                val diagnostic = "preview=${state.mediaPreview}; reads=$reads; media=${state.messageMedia.values.map { "busy=${it.busy}; error=${it.error}; mime=${it.body?.mimeType}" }}\n" + semanticsTree()
                File(compose.activity.getExternalFilesDir(null), "message-image-diagnostic.txt").writeText(diagnostic)
                InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putString("imagePreviewDiagnostic", diagnostic) })
                runCatching { capture("message-image-failure.png") }
                throw failure
            }
            val state = compose.runOnIdle { controller.state.value }
            val resolved = state.messageMediaUi(true).previewAttachment!!
            val body = state.messageMedia.values.single().body!!
            assertEquals("image/png", messageImageMime(body.bytes))
            assertSame(body, previewImageBody(resolved, body))
            assertEquals(listOf(listOf("reference-chat", "turn", "answer", "file-0")), reads)
            compose.onNodeWithTag("message-media-rotate").assertIsDisplayed()
            compose.onNodeWithTag("message-media-open").assertIsEnabled()
            capture("message-file-image-preview.png")
            val pixels = requireNotNull(android.graphics.BitmapFactory.decodeFile(File(compose.activity.getExternalFilesDir(null), "message-file-image-preview.png").path))
            try {
                for (tag in listOf("message-media-close", "message-media-rotate", "message-media-open")) {
                    val bounds = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInWindow
                    var ink = 0
                    for (y in bounds.top.toInt() until bounds.bottom.toInt()) for (x in bounds.left.toInt() until bounds.right.toInt()) {
                        val color = pixels.getPixel(x, y)
                        if (android.graphics.Color.red(color) + android.graphics.Color.green(color) + android.graphics.Color.blue(color) > 600) ink++
                    }
                    assertTrue("The actual PNG window must draw its visible control: $tag", ink >= 8)
                }
            } finally { pixels.recycle() }
            val exported = runBlocking { MessageFileExport.intent(compose.activity, resolved.name, body) }
            try { assertEquals("image/png", exported.type) } finally { MessageFileExport.clear(compose.activity) }
            compose.onNodeWithTag("message-media-close").performTouchInput { click(center) }
            compose.runOnIdle { controller.previewMessageAttachment("turn", "answer", "file-1") }
            compose.waitUntil(5000) { compose.onAllNodesWithTag("message-file-text").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("message-file-text").assertTextEquals("Synthetic text")
            compose.onNodeWithTag("message-media-rotate").assertDoesNotExist()
            compose.onNodeWithTag("message-media-close").performTouchInput { click(center) }
            compose.runOnIdle { controller.previewMessageAttachment("turn", "answer", "file-2") }
            compose.waitUntil(5000) { controller.state.value.messageMedia.values.count { it.body != null } == 3 }
            compose.onNodeWithTag("message-media-image").assertDoesNotExist()
            compose.onNodeWithTag("message-media-open").assertIsEnabled()
            assertEquals("Keep this independent draft", controller.state.value.draft)
        } finally { controller.background(); scope.cancel() }
    }
    @Test fun imagePinchPanDoubleTapAndFourClockwiseTurnsUseRealTouches() {
        val fixture = ComposerReferenceFixture()
        val state = mutableStateOf(preview("image", "image.png", MessageMediaBody(png(), "image/png")))
        val execution = MobileExecution(computation = Dispatchers.Main.immediate)
        fun description() = compose.onNodeWithTag("message-media-image").fetchSemanticsNode().config[SemanticsProperties.StateDescription]
        try {
            val resolved = state.value.messageMediaUi(includePreview = true).previewAttachment
            assertNotNull("The synthetic source descriptor must resolve before rendering", resolved)
            val body = state.value.messageMedia.values.single().body!!
            assertEquals("The real encoded bitmap must have a PNG signature", "image/png", messageImageMime(body.bytes))
            assertSame("The shared preview must admit these exact loaded bytes", body, previewImageBody(resolved!!, body))
            compose.setFixtureContent { ChatTheme("dark") {
                // Measure the Activity behind the dialog. Decode this small fixture
                // on the test Activity's dispatcher before checking its gestures.
                Surface(Modifier.fillMaxSize()) {
                    CompositionLocalProvider(LocalMobileExecution provides execution) {
                        MessageAttachmentPreview(state.value.messageMediaUi(includePreview = true), fixture.controller.messageMediaUiActions)
                    }
                }
            } }
            try {
                compose.waitUntil(5000) { compose.onAllNodesWithTag("message-media-image").fetchSemanticsNodes().isNotEmpty() }
            } catch (failure: Throwable) {
                val decode = runCatching { decodeMessageImage(body.bytes) }.fold({ "${it.width}x${it.height}".also { _ -> it.recycle() } }, { it.javaClass.simpleName })
                val diagnostic = "mime=${messageImageMime(body.bytes)}; descriptor=${resolved.kind}; decode=$decode\n" + semanticsTree()
                File(compose.activity.getExternalFilesDir(null), "message-image-diagnostic.txt").writeText(diagnostic)
                InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putString("imagePreviewDiagnostic", diagnostic) })
                capture("message-image-failure.png")
                throw failure
            }
            compose.onNodeWithTag("message-media-rotate").assertIsDisplayed()
            val initial = description()
            compose.onNodeWithTag("message-media-image").performTouchInput {
                pinch(Offset(centerX - 40f, centerY), Offset(centerX + 40f, centerY), Offset(centerX - 120f, centerY), Offset(centerX + 120f, centerY))
            }
            assertNotEquals("Pinch must change displayed zoom", initial, description())
            val beforePan = compose.onNodeWithTag("message-media-image").captureToImage().toPixelMap()
            compose.onNodeWithTag("message-media-image").performTouchInput { swipe(center, center + Offset(width * .3f, 0f), 400) }
            val afterPan = compose.onNodeWithTag("message-media-image").captureToImage().toPixelMap()
            assertTrue("Panning must change displayed pixels", (1..9).any { x -> (1..9).any { y ->
                val px = beforePan.width * x / 10; val py = beforePan.height * y / 10
                beforePan[px, py] != afterPan[px, py]
            } })
            val beforeZoomOut = description()
            compose.onNodeWithTag("message-media-image").performTouchInput {
                pinch(Offset(centerX - 100f, centerY), Offset(centerX + 100f, centerY), Offset(centerX - 75f, centerY), Offset(centerX + 75f, centerY))
            }
            assertNotEquals("Pinching inward must decrease the displayed zoom", beforeZoomOut, description())
            compose.onNodeWithTag("message-media-image").performTouchInput { doubleClick(center) }
            assertEquals("Double tap after zoom fits the image", initial, description())
            val rotations = mutableSetOf(initial)
            repeat(4) { turn ->
                compose.onNodeWithTag("message-media-rotate").performTouchInput { click(center) }
                rotations += description()
                val pixels = compose.onNodeWithTag("message-media-image").captureToImage().toPixelMap()
                val offset = minOf(pixels.width, pixels.height) / 8
                val expected = listOf(Color.Blue, Color.Yellow, Color.Green, Color.Red)[turn]
                assertEquals("The rendered image must turn clockwise", expected, pixels[pixels.width / 2 - offset, pixels.height / 2 - offset])
                if (turn == 0) capture("message-image-rotated.png")
            }
            assertEquals(4, rotations.size)
            assertEquals("Four clockwise turns restore the original view", initial, description())
            compose.onNodeWithTag("message-media-image").performTouchInput { doubleClick(center) }
            assertNotEquals(initial, description())
            compose.runOnIdle { state.value = preview("image", "another.png", MessageMediaBody(png(), "image/png")) }
            compose.waitForIdle()
            assertEquals("Another image starts fitted and unrotated", initial, description())
            assertEquals("Keep this independent draft", fixture.controller.state.value.draft)
        } finally { fixture.close() }
    }
}
