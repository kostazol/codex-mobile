package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Surface
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.platform.UriHandler
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.By
import androidx.test.uiautomator.Until
import java.io.File
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Production history components, synthetic content. Not an original-runtime parity verdict. */
class HistoryReferenceScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun aViewportMoveReusesTheIndexedHistoryAndRowPresentationUntilTheReadableIntervalChanges() {
        val thread = "fixture-chat"
        val turns = listOf("first", "second").map { id -> Turn(id, "completed", messages = emptyList()) }
        val timelines = turns.associate { turn ->
            val event = TimelineEvent("message-${turn.id}", "message", message = Message("message-${turn.id}", "user", "Request ${turn.id}"))
            val page = TimelinePage(1, thread, turn.id, listOf(event), revision = "r-${turn.id}", observedAt = 1, grouped = true)
            turn.id to TimelineWindow(page, page, current = true)
        }
        var state by mutableStateOf(ScreenState(selectedId = thread, history = HistoryPage(1, thread, turns, revision = "r", observedAt = 1), timelines = timelines))
        lateinit var projection: HistoryProjection
        lateinit var presentation: HistoryRowPresentation
        compose.setFixtureContent {
            val current = rememberHistoryProjection(state, emptySet())
            val rowUi = rememberHistoryRowPresentation(state, current.source)
            SideEffect { projection = current; presentation = rowUi }
        }
        val initial = compose.runOnIdle { projection }
        val initialUi = compose.runOnIdle { presentation }
        compose.runOnIdle { state = state.copy(historyPosition = HistoryPosition(index = 1, offset = 12, followLatest = false, anchorKey = "event:first:message-first")) }
        compose.runOnIdle { assertSame(initial, projection); assertSame(initialUi, presentation) }
        compose.runOnIdle { state = state.copy(historyPosition = HistoryPosition(index = 0, offset = 75, followLatest = false, anchorKey = "event:second:message-second")) }
        compose.runOnIdle { assertSame(initial, projection); assertSame(initialUi, presentation) }
        compose.runOnIdle { state = state.copy(theme = "light") }
        compose.runOnIdle { assertSame(initial, projection); assertNotSame(initialUi, presentation) }
        compose.runOnIdle {
            val next = timelines.getValue("second")
            state = state.copy(historyPosition = HistoryPosition(followLatest = false, anchorKey = "event:first:message-first"),
                timelines = timelines + ("second" to next.copy(page = next.page!!.copy(olderCursor = "unread"))))
        }
        compose.runOnIdle {
            assertNotSame(initial, projection)
            assertEquals(listOf("first"), projection.slice.turns.map { it.id })
            assertNull(projection.indexOf("event:second:message-second"))
        }
    }

    @Test fun escapedTablePipesRenderAsLiteralTextInTheirNativeCells() {
        compose.setFixtureContent {
            ChatTheme("dark") {
                Surface {
                    ChatMarkdown("| Left \\| right | `code\\|value` |\n| --- | --- |\n| **bold\\|text** | \\|edge\\| |",
                        Modifier.fillMaxWidth())
                }
            }
        }
        listOf("Left | right", "code|value", "bold|text", "|edge|").forEach { text -> compose.onNodeWithText(text).assertExists() }
        compose.onNodeWithText("Left \\").assertDoesNotExist()
    }

    @Test fun desktopMarkupShowsCompletionAndOpensTheExactReferencedChat() {
        val fixture = ComposerReferenceFixture()
        val created = "019a0000-0000-7000-8000-000000000001"
        val linked = "019a0000-0000-7000-8000-000000000002"
        val completion = "Checked the rendered page"
        val before = "A new chat is ready."
        val after = "Review the linked chat"
        try {
            compose.waitUntil(5000) { fixture.controller.state.value.ready }
            compose.runOnIdle { fixture.controller.foreground() }
            compose.setFixtureContent {
                val state by fixture.controller.state.collectAsState()
                CompositionLocalProvider(LocalUriHandler provides object : UriHandler {
                    override fun openUri(uri: String) = error("A native thread link opened an external URI")
                }) {
                    ChatTheme("dark") {
                        Surface {
                            Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp)) {
                                MessageView(Message("browser-result", "assistant", "::browser-complete{title=\"$completion\"}"),
                                    "turn", state, fixture.controller, showCopy = false)
                                MessageView(Message("created-result", "assistant", "$before\n::created-thread{threadId=\"$created\"}\n[$after](codex://threads/$linked)"),
                                    "turn", state, fixture.controller, showCopy = false)
                            }
                        }
                    }
                }
            }
            compose.onNodeWithTag("history-browser-completed").assertIsDisplayed()
            compose.onNodeWithText(completion).assertIsDisplayed()
            compose.onNodeWithText("::browser-complete", substring = true).assertDoesNotExist()
            compose.onNodeWithText("::created-thread", substring = true).assertDoesNotExist()
            compose.onNodeWithText("codex://", substring = true).assertDoesNotExist()
            val button = compose.onNodeWithTag("history-created-thread").assertIsDisplayed().assertIsEnabled()
            val bounds = button.fetchSemanticsNode().boundsInRoot
            val preceding = compose.onNodeWithText(before).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val following = compose.onNodeWithText(after).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue(preceding.bottom <= bounds.top && bounds.bottom <= following.top)

            button.performTouchInput { click(center) }
            compose.waitUntil(5000) { fixture.controller.state.value.selectedId == created }
            compose.runOnIdle { fixture.controller.select("reference-chat") }
            compose.onNodeWithText(after).assertIsDisplayed().performTouchInput { click(center) }
            compose.waitUntil(5000) { fixture.controller.state.value.selectedId == linked }
            compose.runOnIdle { assertTrue(fixture.api.sent.isEmpty()) }
        } finally { fixture.close() }
    }

    @Test fun desktopMarkupInUserTextAndLiteralCodeDoesNotCreateActions() {
        val fixture = ComposerReferenceFixture()
        val marker = "::created-thread{threadId=\"019a0000-0000-7000-8000-000000000001\"}"
        val visualization = "\uE200visualize\uE202{\"path\":\"C:/example/literal-preview.html\"}\uE201"
        try {
            compose.setFixtureContent {
                ChatTheme("dark") {
                    Surface {
                        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp)) {
                            MessageView(Message("user-example", "user", "$marker\n$visualization"), "turn", ScreenState(), fixture.controller)
                            ChatMarkdown("~~~~text\n$marker\n$visualization\n~~~~\n\nExample `start\n$marker\nend`", renderDesktopMarkup = true)
                        }
                    }
                }
            }
            compose.onAllNodesWithText(marker, substring = true, useUnmergedTree = true).assertCountEquals(3)
            compose.onAllNodesWithText("literal-preview.html", substring = true, useUnmergedTree = true).assertCountEquals(2)
            compose.onNodeWithTag("history-created-thread").assertDoesNotExist()
            compose.onNodeWithTag("history-visualization-unavailable").assertDoesNotExist()
        } finally { fixture.close() }
    }

    @Test fun unavailableDesktopMediaShowsNoPrivatePathOrOpenAction() {
        val fixture = ComposerReferenceFixture()
        val preview = "\uE200visualize\uE202{\"path\":\"C:/example/other-thread/design.html\",\"title\":\"Illustration\"}\uE201"
        val alt = "Phone layout"
        val source = "Design review\n$preview\n![$alt](</C:/outside/Phone Image.png>)"
        var clipboard: androidx.compose.ui.platform.ClipboardManager? = null
        try {
            compose.setFixtureContent {
                clipboard = LocalClipboardManager.current
                ChatTheme("dark") {
                    Surface {
                        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp)) {
                            MessageView(Message("old-bridge", "assistant", source), "turn", ScreenState(), fixture.controller)
                        }
                    }
                }
            }
            compose.onNodeWithTag("history-visualization-unavailable").assertIsDisplayed()
                .assertTextEquals(compose.activity.getString(R.string.ui_visualization_open_failed)).assertHasNoClickAction()
            compose.onNodeWithText(alt).assertIsDisplayed().assertHasNoClickAction()
            compose.onNodeWithTag("message-visualization-open").assertDoesNotExist()
            compose.onNodeWithText("C:/", substring = true, useUnmergedTree = true).assertDoesNotExist()
            compose.onNodeWithTag("history-copy-old-bridge").assertIsEnabled().performClick()
            compose.runOnIdle { assertEquals(source, clipboard!!.getText()!!.text) }
        } finally { fixture.close() }
    }

    private fun capture(name: String) {
        compose.waitForIdle()
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        // Capture the committed Compose frame, not the Activity launch surface or
        // Android's transient clipboard overlay left by a preceding test.
        compose.mainClock.advanceTimeBy(1000)
        compose.waitForIdle()
        val bitmap = compose.onRoot().captureToImage().asAndroidBitmap()
        File(context.getExternalFilesDir(null), name).outputStream().use { assertTrue(bitmap.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it)) }
    }
    private fun captureRecoveryWindow(name: String) {
        compose.waitForIdle()
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        // Earlier copy journeys leave Android's clipboard preview over this
        // separate Activity. Clear only the isolated test emulator's clipboard.
        instrumentation.runOnMainSync { instrumentation.targetContext.getSystemService(android.content.ClipboardManager::class.java).clearPrimaryClip() }
        val device = UiDevice.getInstance(instrumentation)
        if (device.hasObject(By.res("com.android.systemui", "clipboard_ui"))) {
            val dismiss = device.wait(Until.findObject(By.res("com.android.systemui", "dismiss_button").enabled(true)), 2000)
            assertNotNull("The isolated clipboard preview must expose its enabled dismiss action", dismiss)
            dismiss!!.click()
            assertTrue("The system clipboard preview must close before inspecting the app", device.wait(Until.gone(By.res("com.android.systemui", "clipboard_ui")), 2000))
        }
        val labels = listOf(R.string.conversation_update_failed, R.string.ui_conversation).map {
            compose.onNodeWithText(compose.activity.getString(it), useUnmergedTree = true).assertIsDisplayed().fetchSemanticsNode().boundsInWindow
        }
        var bitmap: android.graphics.Bitmap? = null
        var diagnostic = ""
        try {
            // Check the compositor frame, not just semantics or a reused Compose
            // RenderNode capture whose unchanged text can be absent from a PNG.
            compose.waitUntil(2000) {
                bitmap?.recycle()
                val frame = requireNotNull(instrumentation.uiAutomation.takeScreenshot()).also { bitmap = it }
                val counts = labels.map { bounds ->
                    var glyphs = 0
                    for (y in bounds.top.toInt().coerceAtLeast(0) until bounds.bottom.toInt().coerceAtMost(frame.height))
                        for (x in bounds.left.toInt().coerceAtLeast(0) until bounds.right.toInt().coerceAtMost(frame.width)) {
                            val pixel = frame.getPixel(x, y)
                            if (android.graphics.Color.red(pixel) > 140 && android.graphics.Color.green(pixel) > 140 && android.graphics.Color.blue(pixel) > 140) glyphs++
                        }
                    glyphs
                }
                diagnostic = "frame=${frame.width}x${frame.height}; labels=$labels; glyphs=$counts"
                counts.zip(labels).all { (glyphs, bounds) -> glyphs > 40 && glyphs < bounds.width * bounds.height * .45f }
            }
        } finally {
            println("recoveryWindow $name $diagnostic")
            File(instrumentation.targetContext.getExternalFilesDir(null), "conversation-window-diagnostic.txt").writeText(diagnostic)
            UiDevice.getInstance(instrumentation).dumpWindowHierarchy(File(instrumentation.targetContext.getExternalFilesDir(null), "conversation-window-hierarchy.xml"))
            bitmap?.let { frame -> File(instrumentation.targetContext.getExternalFilesDir(null), name).outputStream().use { assertTrue(frame.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it)) }; frame.recycle() }
        }
    }
    @Test fun backgroundPollingKeepsHeaderAndReadingWindowStillWithoutNetworkIndicators() {
        val fixture = ComposerReferenceFixture()
        var state by mutableStateOf(ScreenState(ready = true, session = fixture.api.session, selectedId = "reference-chat",
            selectedChatSummary = Chat("reference-chat", "Quiet updates", 1, "idle"),
            history = HistoryPage(1, "reference-chat", listOf(Turn("turn", "completed", messages = listOf(Message("result", "assistant", "Keep reading while the PC updates.")))), revision = "h", observedAt = 1),
            freshness = "Up to date", draft = "Keep this draft"))
        try {
            compose.setFixtureContent { ChatTheme("dark") { MobileScreen(state, fixture.controller) } }
            compose.openRetainedChat()
            fun bounds(tag: String) = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot
            val header = bounds("remote-header")
            val history = bounds("history-list")
            val message = bounds("history-message-result")
            val composer = bounds("composer-shell")
            repeat(3) {
                compose.runOnIdle { state = state.copy(historyBusy = true, listBusy = true, activityBusy = true, queueBusy = true) }
                assertEquals("Polling must not move the reading viewport", history, bounds("history-list"))
                assertEquals(message, bounds("history-message-result"))
                assertEquals(header, bounds("remote-header"))
                assertEquals(composer, bounds("composer-shell"))
                compose.onNodeWithTag("history-loading").assertDoesNotExist()
                compose.onNodeWithTag("history-earlier-loading").assertDoesNotExist()
                compose.onNodeWithTag("history-initial-loading").assertDoesNotExist()
                compose.onNodeWithTag("activity-progress").assertDoesNotExist()
                compose.onNodeWithTag("draft-input").assertTextContains("Keep this draft")
                compose.runOnIdle { state = state.copy(historyBusy = false, listBusy = false, activityBusy = false, queueBusy = false) }
                assertEquals(history, bounds("history-list"))
            }
            capture("history-quiet-polling.png")
            compose.runOnIdle { state = state.copy(historyBusy = true, activityCurrent = true,
                activity = ActivityPage(1, "reference-chat", phase = "running", items = emptyList(), revision = "a", observedAt = 1)) }
            compose.onNodeWithTag("activity-progress").assertIsDisplayed()
            compose.onNodeWithTag("history-initial-loading").assertDoesNotExist()
            compose.onNodeWithTag("history-loading").assertDoesNotExist()
            capture("history-quiet-agent-running.png")
        } finally { fixture.close() }
    }
    @Test fun firstHistoryLoadFloatsBelowHeaderAndDisappearsAfterAnEmptyOrCachedResponse() {
        val fixture = ComposerReferenceFixture()
        var state by mutableStateOf(ScreenState(ready = true, session = fixture.api.session, selectedId = "reference-chat", historyBusy = true))
        try {
            compose.setFixtureContent { ChatTheme("dark") { MobileScreen(state, fixture.controller) } }
            compose.openRetainedChat()
            val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
            val loading = compose.onNodeWithTag("history-initial-loading").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Initial connection must float below the navigation", loading.top >= header.bottom)
            assertEquals("The initial loader must be circular", loading.width, loading.height, 1f)
            compose.onNodeWithTag("history-loading").assertDoesNotExist()
            compose.onNodeWithTag("history-earlier-loading").assertDoesNotExist()
            capture("history-initial-connection.png")
            compose.runOnIdle { state = state.copy(historyBusy = false, history = HistoryPage(1, "reference-chat", emptyList(), revision = "empty", observedAt = 1)) }
            compose.onNodeWithTag("history-initial-loading").assertDoesNotExist()
            // An empty response is still an established reading window; polling
            // it or revalidating a saved snapshot must remain silent.
            compose.runOnIdle { state = state.copy(historyBusy = true) }
            compose.onNodeWithTag("history-initial-loading").assertDoesNotExist()
            compose.onNodeWithTag("history-earlier-loading").assertDoesNotExist()
            compose.runOnIdle { state = state.copy(historyBusy = false, historyError = "The PC is unavailable", freshness = "Offline · saved view") }
            compose.onNodeWithTag("conversation-problems").assertIsDisplayed()
            compose.onNodeWithTag("conversation-problem-details").performClick()
            compose.onNodeWithText("The PC is unavailable").assertIsDisplayed()
            compose.onNodeWithTag("conversation-problem-close").performClick()
            compose.onNodeWithTag("freshness").assertDoesNotExist()
            assertEquals(header, compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot)
        } finally { fixture.close() }
    }
    @Test fun chatCatalogOnlyShowsConnectionProgressBeforeItsFirstResponse() {
        val reference = ComposerReferenceApi()
        val firstCatalog = CompletableDeferred<ChatPage>()
        val peer = object : MobileApi by reference {
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> =
                Reply(firstCatalog.await())
        }
        val store = object : PrivateStore {
            var saved = SavedState(serverUrl = "https://reference.invalid", session = reference.session)
            override suspend fun load() = saved
            override suspend fun save(value: SavedState) { saved = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ peer }, store, scope)
        var polling by mutableStateOf(false)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(if (polling) state.copy(listBusy = true) else state, controller) }
            }
            val progress = SemanticsMatcher.keyIsDefined(SemanticsProperties.ProgressBarRangeInfo) and
                hasAnyAncestor(hasTestTag("chat-list"))
            compose.waitUntil(5000) { compose.onAllNodes(progress, useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty() }
            compose.onNode(progress, useUnmergedTree = true).assertIsDisplayed()
            firstCatalog.complete(ChatPage(1, emptyList(), listOf(Chat("reference-chat", "Saved chat", 1, "idle")),
                revision = "c", observedAt = 1, activityCoverage = "observed"))
            compose.waitUntil(5000) {
                compose.onAllNodes(progress, useUnmergedTree = true).fetchSemanticsNodes().isEmpty() &&
                    compose.onNodeWithText("Saved chat").isDisplayed()
            }
            val chat = compose.onNodeWithText("Saved chat").fetchSemanticsNode().boundsInRoot
            repeat(3) {
                compose.runOnIdle { polling = true }
                compose.onNode(progress, useUnmergedTree = true).assertDoesNotExist()
                assertEquals(chat, compose.onNodeWithText("Saved chat").fetchSemanticsNode().boundsInRoot)
                compose.runOnIdle { polling = false }
            }
        } finally {
            compose.runOnIdle { controller.background() }
            scope.cancel()
        }
    }
    @Test fun lazyDisclosureKeepsItsArrowSlotAndAnchorThroughPendingLoadedAndRetryStates() {
        val fixture = ComposerReferenceFixture()
        val group = HistoryGroup("quiet-group", "group:quiet-group", "actions", 6, categories = listOf("commands"))
        val turn = Turn("turn", "inProgress", messages = emptyList())
        val outline = TimelinePage(1, "reference-chat", turn.id, listOf(
            TimelineEvent("before", "message", message = Message("before", "assistant", "Published progress before commands.")),
            TimelineEvent("group", "group", group = group),
            TimelineEvent("after", "message", message = Message("after", "assistant", "Continue reading the result.\n\n".repeat(6)))), revision = "r", observedAt = 1, grouped = true)
        var state by mutableStateOf(ScreenState(selectedId = "reference-chat", session = fixture.api.session.copy(capabilities = fixture.api.session.capabilities.copy(timeline = true)),
            history = HistoryPage(1, "reference-chat", listOf(turn), revision = "h", observedAt = 1), timelines = mapOf(turn.id to TimelineWindow(page = outline, current = true))))
        try {
            compose.setFixtureContent { ChatTheme("dark") { Surface(Modifier.fillMaxSize().safeDrawingPadding()) { HistoryScreen(state, fixture.controller, 64.dp) } } }
            val list = compose.onNodeWithTag("history-list")
            list.performScrollToNode(hasTestTag(group.key))
            val header = compose.onNodeWithTag(group.key).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            compose.onNodeWithTag(group.key).performClick()
            // The effect has not yet admitted a window; do not flash a Retry row
            // between the user's expansion and the request starting.
            compose.onNodeWithTag("history-group-retry-${group.id}").assertDoesNotExist()
            compose.onNode(hasTestTag("history-group-loading-${group.id}") and hasAnyAncestor(hasTestTag(group.key)), useUnmergedTree = true).assertIsDisplayed()
            assertEquals(header, compose.onNodeWithTag(group.key).fetchSemanticsNode().boundsInRoot)
            compose.runOnIdle { state = state.copy(historyGroups = mapOf(group.id to TimelineWindow(busy = true))) }
            assertEquals(header, compose.onNodeWithTag(group.key).fetchSemanticsNode().boundsInRoot)
            capture("history-group-pending.png")
            val body = outline.copy(events = (1..6).map { TimelineEvent("command-$it", "activity", activity = ActivityItem("command-$it", "tool", "Terminal", "echo command-$it", "completed")) }, groupId = group.id)
            compose.runOnIdle { state = state.copy(historyGroups = mapOf(group.id to TimelineWindow(page = body, current = true))) }
            compose.onNodeWithTag("history-group-loading-${group.id}").assertDoesNotExist()
            capture("history-group-loaded.png")
            assertEquals("Loading the body must keep its disclosure fixed", header.top, compose.onNodeWithTag(group.key).fetchSemanticsNode().boundsInRoot.top, 3f)
            val first = compose.onNodeWithTag("activity-item-command-1").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Loaded commands grow downward", first.top >= header.bottom)
            compose.runOnIdle { state = state.copy(historyGroups = mapOf(group.id to TimelineWindow(page = body, busy = true, current = true))) }
            compose.onNodeWithTag("history-group-loading-${group.id}").assertIsDisplayed()
            assertEquals("Revalidation must retain the readable body", first, compose.onNodeWithTag("activity-item-command-1").fetchSemanticsNode().boundsInRoot)
            compose.runOnIdle { state = state.copy(historyGroups = mapOf(group.id to TimelineWindow(error = "Commands unavailable"))) }
            compose.onNodeWithTag("history-group-loading-${group.id}").assertDoesNotExist()
            compose.onNodeWithTag("conversation-retry").assertIsDisplayed().assertIsEnabled()
            compose.onNodeWithTag("conversation-problem-details").performClick()
            compose.onNodeWithText("Commands unavailable").assertIsDisplayed()
            compose.onNodeWithTag("conversation-problem-close").performClick()
            compose.onNodeWithTag(group.key).performClick()
            compose.onNodeWithTag("history-group-retry-${group.id}").assertDoesNotExist()
            compose.onNodeWithTag("conversation-problems").assertDoesNotExist()
        } finally { fixture.close() }
    }
    @Test fun duplicateReadFailuresHaveOneBottomRetryAndDisappearOnRecovery() {
        val fixture = ComposerReferenceFixture()
        val offline = "The server address could not be resolved. Check the network and server address. Your draft has been kept."
        var state by mutableStateOf(ScreenState(ready = true, session = fixture.api.session, selectedId = "reference-chat",
            history = HistoryPage(1, "reference-chat", listOf(Turn("turn", "completed", messages = listOf(Message("result", "assistant", "Keep reading the visible response.")))), revision = "h", observedAt = 1),
            historyError = offline, listError = offline, activityError = offline, questionsError = offline,
            queueError = offline, composerError = offline, composerErrorIsLoad = true, freshness = "Offline · saved view", draft = "Keep my independent draft"))
        try {
            compose.setFixtureContent { ChatTheme("dark") { MobileScreen(state, fixture.controller) } }
            compose.openRetainedChat()
            compose.onAllNodesWithText("Retry").assertCountEquals(1)
            val banner = compose.onNodeWithTag("conversation-problems").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val composer = compose.onNodeWithTag("composer-shell").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("The one recovery surface belongs above the editor", banner.bottom <= composer.top)
            compose.onNodeWithTag("conversation-problem-count", useUnmergedTree = true).assertDoesNotExist()
            compose.onNodeWithTag("conversation-problem-details").performClick()
            compose.onAllNodesWithText(offline).assertCountEquals(1)
            compose.onNodeWithTag("conversation-problem-close").performClick()
            captureRecoveryWindow("conversation-one-problem.png")
            compose.runOnIdle { state = state.copy(historyError = null, listError = null, activityError = null, questionsError = null,
                composerError = null, composerErrorIsLoad = false, queueError = "Queue is temporarily unavailable", freshness = "Up to date") }
            compose.onAllNodesWithText("Retry").assertCountEquals(1)
            compose.onNodeWithTag("conversation-problem-details").performClick()
            compose.onNodeWithText(offline).assertDoesNotExist()
            compose.onNodeWithText("Queue is temporarily unavailable").assertIsDisplayed()
            compose.onNodeWithTag("conversation-problem-close").performClick()
            compose.runOnIdle { state = state.copy(historyError = "History needs recovery") }
            compose.onNodeWithTag("conversation-problem-count", useUnmergedTree = true).assertTextEquals("2")
            compose.onAllNodesWithText("Retry").assertCountEquals(1)
            captureRecoveryWindow("conversation-two-problems.png")
            compose.runOnIdle { state = state.copy(historyError = null, queueError = null, readRecoveryPending = true) }
            compose.onNodeWithTag("conversation-problems").assertIsDisplayed()
            compose.onNodeWithTag("conversation-retry").assertIsNotEnabled()
            compose.runOnIdle { state = state.copy(readRecoveryPending = false) }
            compose.onNodeWithTag("conversation-problems").assertDoesNotExist()
            compose.onAllNodesWithText("Retry").assertCountEquals(0)
            compose.onNodeWithTag("draft-input").assertTextContains("Keep my independent draft")
            compose.onNodeWithTag("history-message-result").assertIsDisplayed()
        } finally { fixture.close() }
    }
    @Test fun userMarkdownLinksAreReadableAndOpenTheirDestinationInBothThemes() {
        val fixture = ComposerReferenceFixture()
        val source = "Review [https://example.com/mobile](https://example.com/mobile)&#x20;and PWA."
        val expected = "Review https://example.com/mobile and PWA."
        val opened = mutableListOf<String>()
        var theme by mutableStateOf("dark")
        try {
            compose.setFixtureContent { CompositionLocalProvider(LocalUriHandler provides object : UriHandler { override fun openUri(uri: String) { opened += uri } }) {
                ChatTheme(theme) { Surface { Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp)) {
                    MessageView(Message("user-link", "user", source), "turn", ScreenState(selectedId = "reference-chat"), fixture.controller)
                } } }
            } }
            for (appearance in listOf("dark", "light")) {
                compose.runOnIdle { theme = appearance }
                val node = compose.onNodeWithText(expected).assertIsDisplayed()
                val layouts = mutableListOf<TextLayoutResult>()
                node.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
                val layout = layouts.single()
                val annotation = layout.layoutInput.text.getLinkAnnotations(0, expected.length).single()
                val link = annotation.item as androidx.compose.ui.text.LinkAnnotation.Url
                assertEquals("https://example.com/mobile", link.url)
                assertEquals(androidx.compose.ui.graphics.Color.White, link.styles!!.style!!.color)
                assertEquals(androidx.compose.ui.text.style.TextDecoration.Underline, link.styles!!.style!!.textDecoration)
                // Check the laid-out text before touching it: a tap must not be
                // required to make an otherwise invisible link appear.
                val instrumentation = InstrumentationRegistry.getInstrumentation()
                val bounds = node.fetchSemanticsNode().boundsInWindow
                var screen: android.graphics.Bitmap? = null
                // Semantics can settle before the window compositor presents the
                // text layer. Observe the real screen, with no tap/invalidation,
                // and bound that presentation delay instead of accepting metadata.
                compose.waitUntil(timeoutMillis = 2000) {
                    screen?.recycle()
                    val frame = instrumentation.uiAutomation.takeScreenshot().also { screen = it }
                    var white = 0; var blue = 0
                    for (y in bounds.top.toInt() until bounds.bottom.toInt()) for (x in bounds.left.toInt() until bounds.right.toInt()) {
                        val pixel = frame.getPixel(x, y)
                        val r = android.graphics.Color.red(pixel); val g = android.graphics.Color.green(pixel); val b = android.graphics.Color.blue(pixel)
                        if (r > 230 && g > 230 && b > 230) white++
                        if (r < 30 && g < 30 && b in 70..130) blue++
                    }
                    white > 30 && blue > white
                }
                File(instrumentation.targetContext.getExternalFilesDir(null), "history-reference-user-link-$appearance.png").outputStream().use { assertTrue(screen!!.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it)) }
                screen!!.recycle()
                node.performTouchInput { click(layout.getBoundingBox(annotation.start + 3).center) }
            }
            compose.runOnIdle { assertEquals(listOf("https://example.com/mobile", "https://example.com/mobile"), opened) }
        } finally { fixture.close() }
    }
    @Test fun userImagesAreASeparateTwoColumnGrid() {
        val fixture = ComposerReferenceFixture()
        val user = Message("user-grid", "user", "Review these four images", attachments = (1..4).map {
            MessageAttachment("image-$it", "user-grid", "Image $it.png", "image", "image/png", false, "Synthetic offline image")
        })
        try {
            compose.setFixtureContent { ChatTheme("dark") { Surface { Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp)) {
                MessageView(user, "turn", ScreenState(selectedId = "reference-chat"), fixture.controller)
            } } } }
            val first = compose.onNodeWithTag("message-attachment-image-1").fetchSemanticsNode().boundsInRoot
            val second = compose.onNodeWithTag("message-attachment-image-2").fetchSemanticsNode().boundsInRoot
            capture("history-reference-images.png")
            assertEquals("Two images share a row", first.top, second.top, 2f)
            assertTrue("Second image is to the right", second.left > first.right)
            val text = compose.onNodeWithText(user.text).fetchSemanticsNode().boundsInRoot
            assertTrue("Images use full history width outside the narrower bubble", first.left < text.left)
            val third = compose.onNodeWithTag("message-attachment-image-3").fetchSemanticsNode().boundsInRoot
            assertTrue(third.top >= first.bottom)
        } finally { fixture.close() }
    }
    @Test fun responseLinksAndCopyRemainUsable() {
        val fixture = ComposerReferenceFixture()
        val source = "**Verified** result. Open https://example.com/report_(test).\n\n[Release **notes**](https://example.com/release_(test))"
        val opened = mutableListOf<String>()
        var clipboard: androidx.compose.ui.platform.ClipboardManager? = null
        try {
            compose.setFixtureContent { CompositionLocalProvider(LocalUriHandler provides object : UriHandler { override fun openUri(uri: String) { opened += uri } }) {
                clipboard = LocalClipboardManager.current
                ChatTheme("dark") { Surface { Column(Modifier.fillMaxSize().safeDrawingPadding().verticalScroll(rememberScrollState()).padding(16.dp)) {
                MessageView(Message("answer", "assistant", source), "turn", ScreenState(selectedId = "reference-chat"), fixture.controller)
            } } } } }
            val layouts = mutableListOf<TextLayoutResult>()
            compose.onNode(hasText("Verified result.", substring = true)).performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
            val text = layouts.single().layoutInput.text
            assertEquals("Plain URL is a real link with balanced parentheses and no sentence punctuation", "https://example.com/report_(test)",
                (text.getLinkAnnotations(0, text.length).single().item as androidx.compose.ui.text.LinkAnnotation.Url).url)
            compose.onNodeWithText("Release notes").assertExists().performTouchInput { click(center) }
            compose.runOnIdle { assertEquals(listOf("https://example.com/release_(test)"), opened) }
            capture("history-reference-answer.png")
            compose.onNodeWithContentDescription("Copy message").performClick()
            compose.onNodeWithContentDescription("Message copied").assertExists()
            compose.runOnIdle { assertEquals(source, clipboard!!.getText()!!.text) }
        } finally { fixture.close() }
    }
    @Test fun workspaceLinkOpensNativeActionsAndCopiesItsExactPath() {
        val fixture = ComposerReferenceFixture()
        val target = "C:/workspace/My Report.md:12"
        val message = Message("answer", "assistant", "[Review file](<$target>)", attachments = listOf(
            MessageAttachment("report", "answer", "My Report.md", "file", "text/plain", true, null, linkTarget = target)))
        val opened = mutableListOf<String>()
        var preview by mutableStateOf(false)
        val mediaTarget = MessageMediaTarget("reference-chat", "turn", "answer", "report")
        val previewState = ScreenState(selectedId = "reference-chat", mediaActive = true, mediaPreview = mediaTarget,
            history = HistoryPage(1, "reference-chat", listOf(Turn("turn", "completed", messages = listOf(message))), revision = "file-preview", observedAt = 1),
            messageMedia = mapOf(mediaTarget to MessageMediaState(body = MessageMediaBody("Synthetic file content".toByteArray(), "text/plain"))))
        var clipboard: androidx.compose.ui.platform.ClipboardManager? = null
        try {
            compose.setFixtureContent { CompositionLocalProvider(LocalUriHandler provides object : UriHandler { override fun openUri(uri: String) { opened += uri } }) {
                clipboard = LocalClipboardManager.current
                ChatTheme("dark") { Surface { Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp)) {
                    MessageView(message, "turn", ScreenState(selectedId = "reference-chat"), fixture.controller)
                    if (preview) MessageAttachmentPreview(previewState.messageMediaUi(includePreview = true), fixture.controller.messageMediaUiActions)
                } } }
            } }
            compose.onNodeWithText("Review file").performTouchInput { click(center) }
            compose.onNodeWithText("My Report.md").assertIsDisplayed()
            compose.onNodeWithTag("file-link-preview").assertIsEnabled()
            compose.onNodeWithTag("file-link-copy").performClick()
            compose.onNodeWithTag("file-link-preview").assertDoesNotExist()
            compose.runOnIdle { assertEquals(target, clipboard!!.getText()!!.text); assertTrue(opened.isEmpty()) }
            compose.runOnIdle { preview = true }
            compose.waitUntil(5_000) { compose.onAllNodesWithTag("markdown-file-body").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("markdown-file-body").assertIsDisplayed()
            compose.onNodeWithText("Synthetic file content").assertIsDisplayed()
        } finally { fixture.close() }
    }
    @Test fun completedWorkDisclosureRestoresChronologyAndSingleCopyAction() {
        val fixture = ComposerReferenceFixture()
        val events = listOf(
            TimelineEvent("request", "message", message = Message("request", "user", "Check the release")),
            TimelineEvent("progress", "message", message = Message("progress", "assistant", "Checking the candidate")),
            TimelineEvent("tool", "activity", activity = ActivityItem("tool", "tool", "Terminal", "echo verified", "completed")),
            TimelineEvent("result", "message", message = Message("result", "assistant", "The candidate is ready.")))
        val page = TimelinePage(1, "reference-chat", "turn", events, revision = "r", observedAt = 1)
        val state = ScreenState(selectedId = "reference-chat", history = HistoryPage(1, "reference-chat", listOf(Turn("turn", "completed", messages = emptyList())), revision = "h", observedAt = 1),
            timelines = mapOf("turn" to TimelineWindow(page = page, latest = page, current = true)))
        try {
            compose.setFixtureContent { var expanded by remember { mutableStateOf(emptySet<String>()) }
                ChatTheme("dark") { Surface { Column(Modifier.fillMaxSize().safeDrawingPadding().verticalScroll(rememberScrollState()).padding(16.dp)) {
                    conversationRows(state, expanded).forEach { row -> key(row.key) { ConversationTimelineRow(row, state, fixture.controller) { key -> expanded = if (key in expanded) expanded - key else expanded + key } } }
                } } }
            }
            compose.onNodeWithText("Checking the candidate").assertDoesNotExist()
            compose.onNodeWithText("The candidate is ready.").assertIsDisplayed()
            capture("history-reference-collapsed.png")
            compose.onNodeWithContentDescription("Expand previous messages").performClick()
            val progress = compose.onNodeWithText("Checking the candidate").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val tool = compose.onNodeWithTag("activity-item-tool").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val disclosure = compose.onNodeWithTag("previous:turn:result").fetchSemanticsNode().boundsInRoot
            assertTrue(disclosure.bottom <= progress.top); assertTrue(progress.bottom <= tool.top)
            compose.onAllNodesWithContentDescription("Copy message").assertCountEquals(1)
            capture("history-reference-expanded.png")
            compose.onNodeWithContentDescription("Collapse previous messages").performClick()
            compose.onNodeWithText("Checking the candidate").assertDoesNotExist()
        } finally { fixture.close() }
    }
    @Test fun reverseHistoryDisclosureGrowsDownwardWithoutMovingItsButton() {
        val fixture = ComposerReferenceFixture()
        val turns = (1..9).map { Turn("turn-$it", "completed", messages = listOf(Message("u-$it", "user", "Request $it"), Message("f-$it", "assistant", "Response $it.\n\n".repeat(5)))) }
        val events = listOf(TimelineEvent("request", "message", message = Message("request", "user", "Check the release"))) +
            (1..20).map { TimelineEvent("progress-$it", "message", message = Message("progress-$it", "assistant", "Published step $it.\n".repeat(3))) } +
            TimelineEvent("result", "message", message = Message("result", "assistant", "Final response after all steps."))
        val page = TimelinePage(1, "reference-chat", "turn-5", events, revision = "r", observedAt = 1)
        val state = ScreenState(selectedId = "reference-chat", session = fixture.api.session.copy(capabilities = fixture.api.session.capabilities.copy(timeline = true)),
            history = HistoryPage(1, "reference-chat", turns, revision = "h", observedAt = 1), historyPosition = HistoryPosition(followLatest = false),
            timelines = turns.associate { turn ->
                val source = if (turn.id == "turn-5") page else TimelinePage(1, "reference-chat", turn.id, turn.messages.map { TimelineEvent(it.id, "message", message = it) }, revision = "r-${turn.id}", observedAt = 1)
                turn.id to TimelineWindow(page = source, latest = source, current = true)
            })
        val tag = "previous:turn-5:result"
        try {
            compose.setFixtureContent { ChatTheme("dark") { Surface(Modifier.fillMaxSize().safeDrawingPadding()) { HistoryScreen(state, fixture.controller, 64.dp) } } }
            val list = compose.onNodeWithTag("history-list")
            list.performScrollToIndex(conversationRows(state).asReversed().indexOfFirst { it.key == tag })
            // Place the actual disclosure away from either content boundary.
            list.performTouchInput { swipe(center, center.copy(y = height * .25f), 400) }
            compose.waitForIdle()
            val before = compose.onNodeWithTag(tag).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            capture("history-disclosure-before.png")
            fun windowFrame(name: String) {
                val bounds = compose.onNodeWithText("20 previous messages").assertIsDisplayed().fetchSemanticsNode().boundsInWindow
                val instrumentation = InstrumentationRegistry.getInstrumentation()
                var screen: android.graphics.Bitmap? = null
                compose.waitUntil(2000) {
                    screen?.recycle()
                    val frame = instrumentation.uiAutomation.takeScreenshot().also { screen = it }
                    var glyphs = 0
                    for (y in bounds.top.toInt() until bounds.bottom.toInt()) for (x in bounds.left.toInt() until bounds.right.toInt()) {
                        val pixel = frame.getPixel(x, y)
                        if (android.graphics.Color.red(pixel) > 140 && android.graphics.Color.green(pixel) > 140 && android.graphics.Color.blue(pixel) > 140) glyphs++
                    }
                    glyphs > 40
                }
                File(instrumentation.targetContext.getExternalFilesDir(null), name).outputStream().use { assertTrue(screen!!.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it)) }
                screen!!.recycle()
            }
            windowFrame("history-disclosure-window-before.png")
            compose.onNodeWithTag(tag).performTouchInput { click(center) }
            windowFrame("history-disclosure-window-after.png")
            capture("history-disclosure-after.png")
            compose.onNodeWithText("20 previous messages").assertIsDisplayed()
            val after = compose.onNodeWithTag(tag).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Disclosure moved on expansion: $before -> $after", kotlin.math.abs(before.top - after.top) <= 2f)
            val first = compose.onNodeWithTag("timeline-event-progress-1").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Revealed work must appear below the disclosure", first.top >= after.bottom)
            capture("history-disclosure-downward.png")
            compose.onNodeWithTag(tag).performTouchInput { click(center) }
            val collapsed = compose.onNodeWithTag(tag).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("Disclosure moved on collapse: $before -> $collapsed", kotlin.math.abs(before.top - collapsed.top) <= 2f)
            compose.onNodeWithTag("timeline-event-progress-1").assertDoesNotExist()
            capture("history-disclosure-collapsed.png")
        } finally { fixture.close() }
    }
    @Test fun pagingProgressAndRetryAreOnlyAboveTheContiguousReadingWindow() {
        val fixture = ComposerReferenceFixture()
        val latest = Turn("latest", "inProgress", messages = emptyList())
        val earlier = Turn("old", "completed", messages = listOf(Message("old", "assistant", "Hidden across the gap")))
        val page = TimelinePage(1, "reference-chat", "latest", listOf(TimelineEvent("visible", "message", message = Message("visible", "assistant", "Retain this readable message"))), olderCursor = "earlier", revision = "r", observedAt = 1)
        var state by mutableStateOf(ScreenState(selectedId = "reference-chat", session = fixture.api.session.copy(capabilities = fixture.api.session.capabilities.copy(timeline = true)),
            history = HistoryPage(1, "reference-chat", listOf(earlier, latest), revision = "h", observedAt = 1),
            timelines = mapOf("latest" to TimelineWindow(page = page, olderBusy = true))))
        try {
            compose.setFixtureContent { ChatTheme("dark") { Surface(Modifier.fillMaxSize().safeDrawingPadding()) { HistoryScreen(state, fixture.controller, 64.dp) } } }
            val loading = compose.onNodeWithTag("history-earlier-loading").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val content = compose.onNodeWithTag("timeline-event-visible").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue(loading.bottom <= content.top)
            compose.onNodeWithText("Hidden across the gap").assertDoesNotExist()
            capture("history-top-loading.png")
            compose.runOnIdle { state = state.copy(timelines = mapOf("latest" to TimelineWindow(page = page, error = "Earlier messages offline"))) }
            compose.onNodeWithTag("history-earlier-loading").assertDoesNotExist()
            // The 2026-11-01 user correction relocates read errors to one footer.
            // Keep the original positive retry/contiguous-window entry point.
            val error = compose.onNodeWithTag("conversation-problems").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val retained = compose.onNodeWithTag("timeline-event-visible").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue(error.top >= retained.bottom)
            compose.onNodeWithTag("conversation-retry").assertIsEnabled()
            compose.onNodeWithTag("conversation-problem-details").performClick()
            compose.onNodeWithText("Earlier messages offline").assertIsDisplayed()
            compose.onNodeWithTag("conversation-problem-close").performClick()
            capture("history-top-retry.png")
        } finally { fixture.close() }
    }
    @Test fun newUnloadedTailKeepsTheReadMessageAndOffersAnExplicitLatestAction() {
        val fixture = ComposerReferenceFixture()
        val message = Message("old-final", "assistant", "Keep reading this source message")
        val turn = Turn("old", "completed", messages = listOf(message))
        val page = TimelinePage(1, "reference-chat", "old", listOf(TimelineEvent(message.id, "message", message = message)), revision = "r", observedAt = 1)
        var state by mutableStateOf(ScreenState(selectedId = "reference-chat", session = fixture.api.session.copy(capabilities = fixture.api.session.capabilities.copy(timeline = true)),
            history = HistoryPage(1, "reference-chat", listOf(turn), revision = "h", observedAt = 1), historyPosition = HistoryPosition(followLatest = false, anchorKey = "event:old:old-final"),
            timelines = mapOf("old" to TimelineWindow(page = page))))
        try {
            compose.setFixtureContent { ChatTheme("dark") { Surface(Modifier.fillMaxSize().safeDrawingPadding()) { HistoryScreen(state, fixture.controller, 64.dp) } } }
            val before = compose.onNodeWithTag("timeline-event-old-final").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            capture("history-reader-tail-before.png")
            compose.runOnIdle { state = state.copy(history = state.history!!.copy(turns = listOf(turn, Turn("new", "inProgress", messages = listOf(Message("new-summary", "assistant", "New tail still loading")))))) }
            val after = compose.onNodeWithTag("timeline-event-old-final").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertTrue("A new unloaded tail must not move the reader", kotlin.math.abs(before.top - after.top) <= 2f)
            compose.onNodeWithText("New tail still loading").assertDoesNotExist()
            compose.onNodeWithTag("scroll-to-latest").assertIsDisplayed().assertIsEnabled()
            capture("history-reader-tail-after.png")
        } finally { fixture.close() }
    }

    @Composable private fun HistoryWithMenu(state: ScreenState, controller: MobileController) {
        val overflow = remember { mutableStateOf(false) }
        var tool by remember(state.historyThreadOwner()) { mutableStateOf<HistoryTool?>(null) }
        ChatTheme("dark") {
            Surface(Modifier.fillMaxSize().safeDrawingPadding()) {
                Box {
                    HistoryScreen(state, controller, 64.dp, historyTool = tool, closeHistoryTool = { tool = null })
                    Box(Modifier.align(Alignment.TopEnd)) { ChatOverflowMenu(state, controller, overflow) { tool = it } }
                }
            }
        }
    }

    private fun openHistoryTool(tag: String) {
        compose.onNodeWithTag("scroll-to-last-prompt").assertDoesNotExist()
        compose.onNodeWithTag("history-search-open").assertDoesNotExist()
        compose.onNodeWithTag("header-overflow").assertIsEnabled().performClick()
        compose.onNodeWithTag(tag).assertIsDisplayed().assertIsEnabled().performClick()
    }

    private fun chooseMessage(turnId: String, eventId: String) {
        val tag = "history-my-message-event:$turnId:$eventId"
        compose.waitUntil(5000) { compose.onNode(hasTestTag(tag) and isEnabled()).isDisplayed() }
        compose.onNodeWithTag(tag).performClick()
        compose.waitUntil(5000) { compose.onAllNodesWithTag("history-my-messages").fetchSemanticsNodes().isEmpty() }
    }

    @Test fun lastPromptNavigationShowsTheExactFollowUpAndKeepsTheLatestActionSeparate() {
        val fixture = ComposerReferenceFixture()
        val thread = "reference-chat"
        val turn = Turn("turn", "inProgress", messages = emptyList())
        val progress = (1..18).map { index -> TimelineEvent("progress-$index", "message", message = Message("progress-$index", "assistant", "Published step $index.\n\n".repeat(3))) }
        val first = TimelineEvent("first-request", "message", message = Message("first-request", "user", "Initial request"))
        val last = TimelineEvent("last-request", "message", message = Message("last-request", "user", "The exact follow-up"))
        val file = TimelineEvent("file-request", "message", message = Message("file-request", "user", "", attachments =
            listOf(MessageAttachment("report", "file-request", "Report.md", "file", "text/plain", false, "Offline file"))))
        val page = TimelinePage(1, thread, turn.id, listOf(first, file, last) + progress, revision = "current", observedAt = 1, grouped = true)
        val state = ScreenState(serverUrl = "https://reference.invalid", selectedId = thread, session = fixture.api.session,
            history = HistoryPage(1, thread, listOf(turn), revision = "current", observedAt = 1), freshness = "Up to date",
            timelines = mapOf(turn.id to TimelineWindow(page, page, current = true)))
        try {
            compose.waitUntil(5000) {
                val current = fixture.controller.state.value
                current.ready && current.historyThreadOwner() == state.historyThreadOwner() &&
                    current.historyResetGeneration == state.historyResetGeneration
            }
            compose.setFixtureContent { HistoryWithMenu(state, fixture.controller) }
            compose.onNodeWithTag("timeline-event-progress-18").assertIsDisplayed()
            openHistoryTool("history-my-messages-open")
            compose.waitUntil(5000) { compose.onNodeWithTag("history-my-message-event:turn:first-request").isDisplayed() }
            compose.onNodeWithTag("history-my-message-event:turn:file-request").assertTextContains("Report.md")
            compose.onNodeWithTag("history-my-message-event:turn:progress-18").assertDoesNotExist()
            chooseMessage(turn.id, last.id)
            compose.waitUntil(5000) { runCatching { compose.onNodeWithTag("timeline-event-last-request").assertIsDisplayed() }.isSuccess }
            compose.onNodeWithText("The exact follow-up").assertIsDisplayed()
            val before = compose.onNodeWithTag("timeline-event-last-request").fetchSemanticsNode().boundsInRoot
            openHistoryTool("history-my-messages-open")
            compose.onNodeWithTag("history-my-messages-close").performClick()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("history-my-messages").fetchSemanticsNodes().isEmpty() }
            val after = compose.onNodeWithTag("timeline-event-last-request").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertEquals("Closing the list must preserve the reading anchor", before.top, after.top, 2f)
            openHistoryTool("history-my-messages-open")
            chooseMessage(turn.id, file.id)
            compose.onNodeWithTag("timeline-event-file-request").assertIsDisplayed()
            compose.onNodeWithTag("scroll-to-latest").assertIsEnabled().performClick()
            compose.waitUntil(5000) { runCatching { compose.onNodeWithTag("timeline-event-progress-18").assertIsDisplayed() }.isSuccess }
            assertTrue(fixture.api.sent.isEmpty())
        } finally { fixture.close() }
    }

    @Test fun lastPromptNavigationLoadsEarlierRootWithoutSendingAndRetainsDraft() {
        val thread = "reference-chat"
        val turnId = "long-turn"
        val base = ComposerReferenceApi()
        val session = base.session.copy(capabilities = base.session.capabilities.copy(timeline = true))
        val progress = (1..18).map { index -> TimelineEvent("long-progress-$index", "message", message = Message("long-progress-$index", "assistant", "Published step $index.\n\n".repeat(3))) }
        val latest = TimelinePage(1, thread, turnId, progress, olderCursor = "previous", revision = "current", observedAt = 1, grouped = true)
        val user = TimelineEvent("located-request", "message", message = Message("located-request", "user", "Request from the earlier page"))
        val earlier = TimelinePage(1, thread, turnId, listOf(user), revision = "older", observedAt = 1, grouped = true)
        val cursors = mutableListOf<String?>()
        val api = object : MobileApi by base {
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, thread,
                listOf(Turn(turnId, "completed", messages = emptyList(), outline = latest)), revision = "current-history", observedAt = 1))
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                cursors += cursor
                return Reply(if (cursor == "previous") earlier else latest)
            }
        }
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://reference.invalid", session = session, selectedId = thread,
                drafts = mapOf(thread to "Keep this draft"))
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.runOnIdle { controller.foreground() }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                HistoryWithMenu(state, controller)
            }
            compose.waitUntil(5000) { controller.state.value.freshness == "Up to date" && controller.state.value.timelines[turnId]?.page == latest }
            compose.onNodeWithTag("timeline-event-located-request").assertDoesNotExist()
            openHistoryTool("history-my-messages-open")
            compose.waitUntil(5000) { compose.onNodeWithTag("history-my-message-event:long-turn:located-request").isDisplayed() }
            compose.onNodeWithTag("history-my-messages-earlier").assertDoesNotExist()
            compose.runOnIdle { assertEquals(latest, controller.state.value.timelines[turnId]?.page) }
            chooseMessage(turnId, user.id)
            compose.waitUntil(5000) { runCatching { compose.onNodeWithTag("timeline-event-located-request").assertIsDisplayed() }.isSuccess }
            compose.onNodeWithText("Request from the earlier page").assertIsDisplayed()
            compose.runOnIdle {
                assertEquals(listOf("previous"), cursors)
                assertFalse(controller.state.value.historyPosition.followLatest)
                assertEquals("Keep this draft", controller.state.value.draft)
                assertTrue(base.sent.isEmpty())
            }
        } finally { controller.background(); scope.cancel() }
    }

    @Test fun myMessagesWarnsAboutAPartialTurnAndStillOpensAnEarlierMessage() {
        val thread = "reference-chat"
        val base = ComposerReferenceApi()
        val session = base.session.copy(capabilities = base.session.capabilities.copy(timeline = true))
        fun turn(id: String, message: Message, truncated: Boolean = false): Turn {
            val root = TimelinePage(1, thread, id, listOf(TimelineEvent(message.id, "message", message = message)),
                revision = id, observedAt = 1, truncated = truncated, grouped = true)
            return Turn(id, "completed", messages = emptyList(), outline = root)
        }
        val additionalRequests = (1..18).map { index ->
            val id = "latest-previous-$index"
            TimelineEvent(id, "message", message = Message(id, "user", "Previous request $index"))
        }
        val latest = turn("latest", Message("latest-user", "user", "Latest request"), truncated = true).let { turn ->
            val root = requireNotNull(turn.outline)
            turn.copy(outline = root.copy(events = additionalRequests + root.events))
        }
        val earlier = turn("earlier", Message("earlier-user", "user", "Earlier request"))
        val group = HistoryGroup("a".repeat(64), "work:missing:unavailable", "actions", count = null, partial = true)
        val unavailable = TimelinePage(1, thread, "missing", listOf(TimelineEvent(group.id, "group", group = group)),
            revision = "missing", observedAt = 1, truncated = true, grouped = true)
        val missing = Turn(unavailable.turnId, "completed", messages = emptyList(), outline = unavailable)
        val finishFailedRead = CompletableDeferred<Unit>()
        var unavailableReads = 0
        var earlierReads = 0
        val api = object : MobileApi by base {
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                assertTrue(cursor == null || cursor == "before")
                if (cursor != null) earlierReads++
                val turns = if (cursor == null) listOf(missing, latest) else listOf(earlier)
                return Reply(HistoryPage(1, id, turns, nextCursor = "before".takeIf { cursor == null },
                    revision = turns.last().id, observedAt = 1))
            }
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                if (turnId != missing.id) return base.timeline(token, id, turnId, cursor, revision)
                assertNull(cursor)
                if (++unavailableReads == 1) {
                    finishFailedRead.await()
                    throw ApiFailure(503, "Could not read the previous turn.", retryable = true)
                }
                return Reply(unavailable)
            }
        }
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://reference.invalid", session = session, selectedId = thread)
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.runOnIdle { controller.foreground() }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                HistoryWithMenu(state, controller)
            }
            compose.waitUntil(5000) { controller.state.value.history?.nextCursor == "before" }
            openHistoryTool("history-my-messages-open")
            val list = compose.onNodeWithTag("history-my-messages-list")
            val readError = compose.onNodeWithTag("history-my-messages-error")
            val partialNotice = compose.onNodeWithTag("history-my-messages-partial")
            val latestRow = compose.onNodeWithTag("history-my-message-event:latest:latest-user")
            compose.waitUntil(5000) { latestRow.isDisplayed() }
            compose.runOnIdle { assertEquals(0, unavailableReads); assertEquals(0, earlierReads) }
            compose.onNodeWithTag("history-my-messages-earlier").assertDoesNotExist()
            readError.assertDoesNotExist()
            partialNotice.assertDoesNotExist()

            val lastInitialIndex = additionalRequests.size
            list.performScrollToIndex(lastInitialIndex)
            compose.waitUntil(5000) { unavailableReads == 1 }
            list.performScrollToNode(hasTestTag("history-my-messages-paging"))
            compose.onNodeWithTag("history-my-messages-paging").assertIsDisplayed()
            list.performScrollToIndex(0)
            latestRow.assertIsDisplayed().assertIsEnabled()
            compose.runOnIdle { assertEquals(1, unavailableReads); finishFailedRead.complete(Unit) }
            compose.waitUntil(5000) { readError.isDisplayed() }
            latestRow.assertIsDisplayed()
            partialNotice.assertDoesNotExist()
            compose.runOnIdle { assertEquals(1, unavailableReads); assertEquals(0, earlierReads) }
            val retry = hasText(compose.activity.getString(R.string.ui_retry)) and
                hasAnyAncestor(hasTestTag("history-my-messages-error"))
            compose.onNode(retry).assertIsEnabled().performClick()
            compose.waitUntil(5000) { unavailableReads == 2 && !readError.isDisplayed() }

            list.performScrollToIndex(lastInitialIndex)
            compose.waitUntil(5000) { earlierReads == 1 }
            val earlierRow = hasTestTag("history-my-message-event:earlier:earlier-user")
            list.performScrollToNode(earlierRow)
            readError.assertDoesNotExist()
            list.performScrollToNode(hasTestTag("history-my-messages-partial"))
            partialNotice.assertIsDisplayed()
            list.performScrollToIndex(0)
            latestRow.assertIsDisplayed()
            list.performScrollToNode(earlierRow)
            chooseMessage(earlier.id, "earlier-user")
            compose.waitUntil(5000) { compose.onNodeWithTag("timeline-event-earlier-user").isDisplayed() }
            compose.onNodeWithTag("timeline-event-earlier-user").assertIsDisplayed()
            assertTrue(base.sent.isEmpty())
        } finally { finishFailedRead.complete(Unit); controller.background(); scope.cancel() }
    }

    @Test fun historySearchAndOwnRequestNavigationReadEarlierRootWithoutSending() {
        val thread = "reference-chat"
        val turnId = "search-turn"
        val base = ComposerReferenceApi()
        val session = base.session.copy(capabilities = base.session.capabilities.copy(timeline = true))
        fun message(id: String, role: String, text: String) = TimelineEvent(id, "message", message = Message(id, role, text))
        val group = HistoryGroup("a".repeat(64), "previous:$turnId:new-answer", "work", 1)
        val progress = (1..12).map { message("progress-$it", "assistant", "Published step $it.\n\n".repeat(4)) }
        val latest = TimelinePage(1, thread, turnId, listOf(message("new-request", "user", "New user request"),
            TimelineEvent(group.id, "group", group = group)) + progress + message("new-answer", "assistant", "Newest Needle match"),
            olderCursor = "previous", revision = "current", observedAt = 1, grouped = true)
        val earlier = TimelinePage(1, thread, turnId, listOf(message("old-request", "user", "Older Needle match")),
            revision = "older", observedAt = 1, grouped = true)
        val cursors = mutableListOf<String?>()
        var groupReads = 0
        val api = object : MobileApi by base {
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, thread,
                listOf(Turn(turnId, "completed", messages = emptyList(), outline = latest)), revision = "current-history", observedAt = 1))
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                cursors += cursor
                return Reply(if (cursor == "previous") earlier else latest)
            }
            override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
                groupReads++; error("Search must not open work groups")
            }
        }
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://reference.invalid", session = session, selectedId = thread,
                drafts = mapOf(thread to "Keep search draft"))
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, store, scope)
        fun waitForMessage(id: String, matching: Boolean = false) {
            // The newest answer can already be visible before the asynchronous
            // search starts. Wait for the highlight on that exact row too.
            val event = hasTestTag("timeline-event-$id")
            val target = if (matching) event and hasAnyAncestor(hasTestTag("history-search-match")) else event
            try {
                compose.waitUntil(5000) {
                    compose.onNode(hasTestTag("history-request-older") and isEnabled()).isDisplayed() &&
                        compose.onNode(target, useUnmergedTree = true).isDisplayed()
                }
            } catch (failure: ComposeTimeoutException) {
                val status = compose.onAllNodesWithTag("history-search-status").fetchSemanticsNodes().size
                val matched = compose.onAllNodesWithTag("history-search-match", useUnmergedTree = true).fetchSemanticsNodes().size
                val enabled = runCatching { compose.onNodeWithTag("history-search-newer").assertIsEnabled() }.isSuccess
                throw AssertionError("Missing destination $id, status=$status, highlights=$matched, result=$enabled, earlier=${"previous" in cursors}", failure)
            }
        }
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.runOnIdle { controller.foreground() }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                HistoryWithMenu(state, controller)
            }
            compose.waitUntil(5000) { controller.state.value.freshness == "Up to date" && controller.state.value.timelines[turnId]?.page == latest }
            openHistoryTool("history-search-open")
            compose.onNodeWithTag("history-search-query").performTextInput("nEeDlE")
            compose.onNodeWithTag("history-search-find").assertIsEnabled().performClick()
            waitForMessage("new-answer", matching = true)
            compose.onNodeWithTag("history-search-match").assertIsDisplayed()
            compose.onNodeWithTag("history-search-older").assertIsEnabled().performClick()
            waitForMessage("old-request", matching = true)
            compose.onNodeWithTag("history-search-match").assertIsDisplayed()
            compose.onNodeWithTag("history-search-newer").assertIsEnabled().performClick()
            waitForMessage("new-answer", matching = true)
            compose.onNodeWithTag("history-request-older").assertIsEnabled().performClick()
            waitForMessage("new-request")
            compose.onNodeWithTag("history-request-older").performClick()
            waitForMessage("old-request")
            compose.onNodeWithTag("history-request-newer").performClick()
            waitForMessage("new-request")
            compose.onNodeWithTag("history-search-close").performClick()
            compose.onNodeWithTag("history-search-panel").assertDoesNotExist()
            compose.runOnIdle {
                assertTrue("Earlier root was read", "previous" in cursors)
                assertEquals(0, groupReads)
                assertEquals("Keep search draft", controller.state.value.draft)
                assertTrue(base.sent.isEmpty())
            }
        } finally { controller.background(); scope.cancel() }
    }
}
