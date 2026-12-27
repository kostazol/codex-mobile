package dev.codex.mobile

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.decodeFromString
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Synthetic queue layout and capability coverage in a narrow viewport with larger text. */
class QueueLayoutScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun editingSecondQueuedMessageSurvivesRemovalOfFirstWithNewRevision() {
        val first = QueueItem("first", MessageRequest("first-op", "First message"), emptyList(), "queued", createdAt = 1)
        val second = QueueItem("second", MessageRequest("second-op", "Second message", "reference-model-1", "medium"),
            emptyList(), "queued", createdAt = 2)
        val edited = "Edited second message"
        val draft = "Keep this independent draft"
        val fixture = ComposerReferenceFixture()
        val api = fixture.api
        val controller = fixture.controller
        fun ready(tag: String): SemanticsNodeInteraction {
            val enabled = hasTestTag(tag) and isEnabled()
            compose.waitUntil(5000) { compose.onAllNodes(enabled).fetchSemanticsNodes().size == 1 }
            return compose.onNode(enabled).assertIsDisplayed()
        }
        try {
            api.phase = "running"
            api.canStop = true
            api.queueItems = listOf(first, second)
            fixture.show(compose, locale = "ru")
            compose.waitUntil(5000) {
                val state = controller.state.value
                state.activityCurrent && state.activity?.phase == "running"
            }
            val original = requireNotNull(controller.state.value.queue)
            val input = compose.onNodeWithTag("draft-input")
            input.assertTextEquals(draft)
            compose.onNodeWithTag("queue-list").performScrollToNode(hasTestTag("queue-more-second"))
            ready("queue-more-second").performClick()
            ready("queue-edit-second").performClick()
            input.assertTextEquals(second.message.text).performTextReplacement(edited)
            compose.waitUntil(5000) { controller.state.value.queueEdit?.text == edited }

            // Another client removes the first row. Only the subsequent edit comes from this composer.
            val removal = QueueMutation("other-client", original.revision, "remove", first.id)
            val updated = runBlocking(Dispatchers.Main.immediate) {
                api.changeQueue(api.session.accessToken, original.threadId, removal).also { controller.refreshQueue() }
            }
            assertNotEquals(original.revision, updated.revision)
            compose.waitUntil(5000) {
                val state = controller.state.value
                state.queueCurrent && state.queue?.revision == updated.revision && !state.queueBusy
            }
            input.assertTextEquals(edited)
            compose.onNodeWithTag("queue-edit-error").assertDoesNotExist()
            compose.runOnIdle {
                assertEquals(draft, controller.state.value.draft)
                assertEquals(listOf(second), api.queueItems)
                assertEquals(listOf(removal), api.queueMutations)
            }
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).waitForIdle()
            ready("send-message").assertContentDescriptionEquals(compose.activity.getString(R.string.ui_save_queue)).performClick()
            compose.waitUntil(5000) {
                val state = controller.state.value
                state.queueCurrent && state.queueEdit == null && !state.queueMutating &&
                    state.queue?.items?.singleOrNull()?.message?.text == edited
            }
            compose.runOnIdle {
                val request = api.queueMutations.drop(1).single()
                assertEquals("edit", request.action)
                assertEquals(second.id, request.itemId)
                assertEquals(updated.revision, request.expectedRevision)
                assertEquals(edited, request.text)
                assertEquals(listOf(second.copy(message = second.message.copy(text = edited))), api.queueItems)
                assertTrue(api.sent.isEmpty())
                assertTrue(api.delivered.isEmpty())
                assertEquals(draft, controller.state.value.draft)
            }
            input.assertTextEquals(draft)
        } finally { fixture.close() }
    }

    @Test fun queueOnlyRestoresOnlyTheExplicitlyFlaggedSavedClaim() {
        val threadId = "reference-chat"
        val draft = "Keep this independent draft"
        val flagged = "claimed-flagged"
        val unflagged = "claimed-unflagged"
        val initial = WireJson.decodeFromString<QueuePage>(
            """{
                "schemaVersion":1,"threadId":"$threadId","source":"codex","items":[],"revision":"before-restore","observedAt":1,
                "legacyItems":[
                    {"id":"$flagged","message":{"operationId":"flagged-original","text":"Same saved text","delivery":"queue"},"attachments":[],"state":"queued","createdAt":1,"editable":false,"canSendNow":true,"canRestoreToSharedQueue":true},
                    {"id":"$unflagged","message":{"operationId":"unflagged-original","text":"Same saved text","delivery":"queue"},"attachments":[],"state":"queued","createdAt":1,"editable":false,"canSendNow":true}
                ]
            }"""
        )
        val restored = initial.legacyItems.first().message
        val peer = ComposerReferenceApi().apply { queueOnly = true }
        var page = initial
        val mutations = mutableListOf<QueueMutation>()
        val api = object : MobileApi by peer {
            override suspend fun queue(token: String, id: String, revision: String?) = Reply(page)
            override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
                mutations += mutation
                check(id == threadId && mutation.action == "migrate" && mutation.itemId == flagged)
                check(mutation.expectedRevision == page.revision && page.legacyItems.any { it.id == flagged })
                val claim = page.legacyItems.single { it.id == flagged }
                val native = QueueItem("restored-native", claim.message, claim.attachments, "queued", createdAt = claim.createdAt)
                page = page.copy(items = page.items + native,
                    legacyItems = page.legacyItems.filterNot { it.id == flagged }, revision = "after-restore")
                return page
            }
        }
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://reference.invalid", session = peer.session,
                selectedId = threadId, drafts = mapOf(threadId to draft))
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, store, scope)
        fun openSavedMenu(id: String) {
            val tag = "queue-more-saved-$id"
            compose.onNodeWithTag("queue-list").performScrollToNode(hasTestTag(tag))
            compose.onNodeWithTag(tag).assertIsEnabled().performClick()
        }

        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.runOnIdle {
                controller.foreground()
                controller.refreshComposer()
            }
            compose.waitUntil(5000) {
                val state = controller.state.value
                state.composer?.queueOnly == true && state.queueCurrent && state.queue?.revision == initial.revision
            }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { ChatComposer(state, controller) }
            }
            compose.onNodeWithTag("draft-input").assertTextEquals(draft)

            openSavedMenu(unflagged)
            compose.onNodeWithTag("queue-migrate-$unflagged").assertDoesNotExist()
            compose.onNodeWithTag("queue-send-saved-$unflagged").assertDoesNotExist()
            compose.onNodeWithTag("queue-remove-saved-$unflagged").assertIsEnabled()
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()

            compose.runOnIdle {
                controller.migrateQueued(unflagged)
                controller.sendSavedQueuedNow(flagged)
                controller.sendSavedQueuedNow(unflagged)
            }
            compose.runOnIdle { assertTrue(mutations.isEmpty()) }

            openSavedMenu(flagged)
            compose.onNodeWithTag("queue-send-saved-$flagged").assertDoesNotExist()
            compose.onNodeWithTag("queue-migrate-$flagged").assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.queue?.revision == "after-restore" }
            compose.runOnIdle { controller.migrateQueued(flagged) }
            compose.runOnIdle {
                val request = mutations.single()
                assertEquals("migrate", request.action)
                assertEquals(flagged, request.itemId)
                assertEquals(initial.revision, request.expectedRevision)
                assertNull(request.text)
                val state = controller.state.value
                assertEquals(listOf(restored), state.queue?.items?.map { it.message })
                assertEquals(listOf(unflagged), state.queue?.legacyItems?.map { it.id })
                assertEquals(draft, store.value.drafts[threadId])
                assertTrue(peer.sent.isEmpty())
            }
            compose.onNodeWithTag("draft-input").assertTextEquals(draft)
        } finally {
            controller.background()
            scope.cancel()
        }
    }

    @Test fun narrowQueueAndRecoveryKeepEveryActionTargetWhole() {
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ error("This layout test must not access the network") }, object : PrivateStore {
            override suspend fun load() = SavedState()
            override suspend fun save(value: SavedState) {}
        }, scope)
        val native = QueueItem("native", MessageRequest("native-operation", "Test"), emptyList(), "queued", createdAt = 1, canSendNow = true, previewAttachments = listOf(QueuePreviewAttachment("image.png", "image"), QueuePreviewAttachment("note.txt", "file")))
        val legacy = native.copy(id = "legacy", state = "failed", message = native.message.copy(operationId = "legacy-operation", text = "Saved message"))
        val goal = ThreadGoal("A deliberately long synthetic goal objective that must truncate before the controls", status = "active")
        val state = ScreenState(selectedId = "layout", queue = QueuePage(1, "layout", listOf(native), "queue", 1, source = "codex", legacyItems = listOf(legacy)), queueCurrent = true,
            activity = ActivityPage(1, "layout", phase = "running", items = emptyList(), revision = "activity", observedAt = 1, goalKnown = true, goal = goal),
            goalPage = GoalPage("layout", "goal", goal, listOf("pause", "remove", "edit")))
        var queue by mutableStateOf(state.queueUi())
        val moves = mutableListOf<Pair<String, Int>>()
        val immediateSends = mutableListOf<String>()
        val queueActions = object : QueueUiActions by controller.queueUiActions {
            override fun moveQueued(id: String, index: Int) { moves.add(id to index) }
            override fun sendQueuedNow(id: String) { immediateSends.add(id) }
        }
        var density = 1f
        var goalDetails by mutableStateOf(false)
        try {
            compose.setFixtureContent {
                density = LocalDensity.current.density
                CompositionLocalProvider(LocalDensity provides Density(density, fontScale = 1.5f)) {
                    ChatTheme("dark") {
                        Box(Modifier.width(320.dp).height(560.dp)) { ChatQueue(queue, queueActions, maxListHeight = 440.dp, attached = true) }
                        ChatGoalDialog(state.copy(goalVisible = goalDetails), controller)
                    }
                }
            }
            // User-selected Desktop variant: one connected queue, without a count toolbar.
            compose.onNodeWithTag("queue-header").assertDoesNotExist()
            val list = compose.onNodeWithTag("queue-list").fetchSemanticsNode().boundsInWindow
            val pill = compose.onNodeWithTag("queue-item-native").fetchSemanticsNode().boundsInWindow
            assertEquals("Every row shares the queue container width", list.width, pill.width, 1f)
            assertEquals("Queue rows align with the container", list.left, pill.left, 1f)
            val goalRow = compose.onNodeWithTag("chat-goal").assertIsDisplayed().fetchSemanticsNode().boundsInWindow
            var previousRight = goalRow.left
            // The user's later correction keeps state/toggle and details in the
            // compact row and moves Edit/Remove into its details popup.
            compose.onNodeWithTag("goal-remove").assertDoesNotExist()
            for (tag in listOf("goal-pause", "goal-details")) {
                val button = compose.onNodeWithTag(tag).assertIsDisplayed().fetchSemanticsNode().boundsInWindow
                assertTrue("Whole separated 48dp goal action at Large text: $tag $button density=$density row=$goalRow previous=$previousRight", button.width >= 48 * density - 1 && button.height >= 48 * density - 1 && button.left >= previousRight && button.right <= goalRow.right + 1)
                previousRight = button.right
            }
            compose.runOnIdle { goalDetails = true }
            for (tag in listOf("goal-edit", "goal-remove")) {
                compose.onNodeWithTag(tag).performScrollTo()
                val button = compose.onNodeWithTag(tag).assertIsDisplayed().assertIsEnabled().fetchSemanticsNode().boundsInWindow
                val dialog = compose.onNodeWithTag("goal-dialog").fetchSemanticsNode().boundsInWindow
                val whole = button.width >= 48 * density - 1 && button.height >= 48 * density - 1 && button.left >= dialog.left - 1 && button.right <= dialog.right + 1 && button.top >= dialog.top - 1 && button.bottom <= dialog.bottom + 1
                if (!whole) {
                    val instrumentation = InstrumentationRegistry.getInstrumentation()
                    UiDevice.getInstance(instrumentation).takeScreenshot(File(instrumentation.targetContext.getExternalFilesDir(null), "queue-goal-detail-target-failure.png"))
                }
                assertTrue("Whole 48dp goal detail action at Large text: $tag button=$button dialog=$dialog density=$density", whole)
            }
            compose.runOnIdle { goalDetails = false }
            val textPixels = compose.onNodeWithText("Test", useUnmergedTree = true).captureToImage().toPixelMap()
            var readablePixels = 0
            for (y in 0 until textPixels.height) for (x in 0 until textPixels.width) {
                val color = textPixels[x, y]
                if (color.red > .8f && color.green > .8f && color.blue > .8f) readablePixels++
            }
            assertTrue("Dark queued text must stay readable independently of the parent content color", readablePixels > 10)
            for (header in listOf("queue-recovery-summary")) {
                val bounds = compose.onNodeWithTag(header).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
                assertTrue("Queue header remains a48dp target: $header $bounds", bounds.height >= 48 * density - 1)
            }
            for ((row, tags) in listOf("queue-item-native" to listOf("queue-send-now-native", "queue-edit-native", "queue-remove-native"),
                "queue-saved-legacy" to listOf("queue-migrate-legacy", "queue-send-saved-legacy", "queue-remove-saved-legacy"))) {
                compose.onNodeWithTag("queue-list").performScrollToNode(hasTestTag(row))
                val rowBounds = compose.onNodeWithTag(row).fetchSemanticsNode().boundsInWindow
                val suffix = if (row == "queue-saved-legacy") "saved-legacy" else "native"
                val more = compose.onNodeWithTag("queue-more-$suffix").assertIsDisplayed().fetchSemanticsNode().boundsInWindow
                assertTrue("The complete48dp overflow target remains inside its queue row", more.width >= 48 * density - 1 && more.height >= 48 * density - 1 && more.left >= rowBounds.left - 1 && more.right <= rowBounds.right + 1 && more.top >= rowBounds.top - 1 && more.bottom <= rowBounds.bottom + 1)
                compose.onNodeWithTag("queue-more-$suffix").performClick()
                val menu = compose.onNodeWithTag("queue-actions-$suffix").assertIsDisplayed().fetchSemanticsNode().boundsInWindow
                if (row == "queue-item-native") {
                    compose.onNodeWithTag("queue-up-native").assertDoesNotExist()
                    compose.onNodeWithTag("queue-down-native").assertDoesNotExist()
                }
                if (row == "queue-saved-legacy") {
                    compose.onNodeWithTag("queue-migrate-legacy").assertIsEnabled()
                    compose.onNodeWithTag("queue-send-saved-legacy").assertIsEnabled()
                }
                val targets = tags.map { tag ->
                    val bounds = compose.onNodeWithTag(tag).assertIsDisplayed().fetchSemanticsNode().boundsInWindow
                    assertTrue("Complete48dp action: $tag $bounds", bounds.width >= 48 * density - 1 && bounds.height >= 48 * density - 1)
                    assertTrue("Action stays wholly inside its contextual menu: $tag", bounds.left >= menu.left - 1 && bounds.right <= menu.right + 1 && bounds.top >= menu.top - 1 && bounds.bottom <= menu.bottom + 1)
                    bounds
                }
                targets.forEachIndexed { index, bounds -> targets.drop(index + 1).forEach { next ->
                    assertFalse("Queue action targets must not overlap", bounds.overlaps(next))
                } }
                val instrumentation = InstrumentationRegistry.getInstrumentation()
                val name = if (row == "queue-item-native") "queue-narrow-native.png" else "queue-narrow-recovery.png"
                assertTrue(UiDevice.getInstance(instrumentation).takeScreenshot(File(instrumentation.targetContext.getExternalFilesDir(null), name)))
                UiDevice.getInstance(instrumentation).pressBack()
            }
            val next = native.copy(id = "next", message = MessageRequest("next-operation", "Third native message"))
            val middle = native.copy(id = "middle", message = MessageRequest("middle-operation", "Second native message"))
            val pending = native.copy(id = "pending", message = MessageRequest("pending-operation", "Desktop pending message"),
                editable = false, canMutate = false, canSendNow = false)
            val following = next.copy(id = "following", message = MessageRequest("following-operation", "Behind the Desktop row"))
            val mixedPage = QueuePage(1, "layout", listOf(native, middle, next, pending, following).map { it.copy(canSendNow = false) },
                "mixed-queue", 2, source = "codex")
            val mixed = state.copy(queue = mixedPage, composer = ComposerOptions(queueOnly = true), activityCurrent = true).queueUi()
            compose.runOnIdle { queue = mixed }
            fun openMenu(id: String) {
                compose.onNodeWithTag("queue-list").performScrollToNode(hasTestTag("queue-more-$id"))
                compose.onNodeWithTag("queue-more-$id").assertIsDisplayed().performClick()
            }
            fun closeMenu() { UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack() }
            val queued = compose.activity.getString(R.string.ui_queued)
            compose.onNodeWithTag("queue-status-native", useUnmergedTree = true).assertIsDisplayed().assertTextEquals(queued)
            compose.onNodeWithTag("queue-status-pending", useUnmergedTree = true).assertIsDisplayed().assertTextEquals(queued)
            openMenu("pending")
            compose.onNodeWithTag("queue-unavailable-pending").assertIsDisplayed().assertTextEquals(compose.activity.getString(R.string.ui_queue_manage_in_desktop))
            for (action in listOf("edit", "send-now", "move-front", "up", "down", "remove")) {
                compose.onNodeWithTag("queue-$action-pending").assertDoesNotExist()
            }
            compose.onNodeWithTag("queue-view-pending").assertIsEnabled().performClick()
            compose.onNodeWithTag("queue-detail-pending").assertIsDisplayed()
            compose.onNodeWithTag("queue-preview-close").performClick()
            openMenu("following")
            compose.onNodeWithTag("queue-move-front-following").assertDoesNotExist()
            compose.onNodeWithTag("queue-up-following").assertDoesNotExist()
            closeMenu()
            openMenu("native")
            compose.onNodeWithTag("queue-move-front-native").assertDoesNotExist()
            compose.onNodeWithTag("queue-down-native").assertIsEnabled()
            closeMenu()
            openMenu("next")
            compose.onNodeWithTag("queue-up-next").assertIsEnabled()
            compose.onNodeWithTag("queue-send-now-next").assertDoesNotExist()
            compose.onNodeWithTag("queue-unavailable-next").assertIsDisplayed().assertTextEquals(compose.activity.getString(R.string.ui_queue_immediate_unavailable))
            compose.onNodeWithTag("queue-move-front-next").assertIsEnabled().assertTextEquals(compose.activity.getString(R.string.ui_move_queue_front)).performClick()
            compose.runOnIdle {
                assertEquals(listOf("next" to 0), moves)
                assertTrue(immediateSends.isEmpty())
                queue = mixed.copy(queueCurrent = false)
            }

            val lastObserved = compose.activity.getString(R.string.ui_last_observed, queued)
            compose.onNodeWithTag("queue-status-next", useUnmergedTree = true).assertTextEquals(lastObserved)
            openMenu("next")
            for (action in listOf("move-front", "up", "edit", "remove")) {
                compose.onNodeWithTag("queue-$action-next").assertIsNotEnabled()
            }
            compose.onNodeWithTag("queue-view-next").assertIsEnabled()
            compose.runOnIdle { queue = mixed.copy(pendingQueueMutation = true, queueMutationUncertain = true) }
            for (action in listOf("move-front", "up", "edit", "remove")) {
                compose.onNodeWithTag("queue-$action-next").assertIsNotEnabled()
            }
            compose.onNodeWithTag("queue-view-next").assertIsEnabled()
            closeMenu()
            compose.onNodeWithTag("queue-mutation-reviewed").assertIsDisplayed()

            compose.runOnIdle { queue = mixed.copy(queue = mixedPage.copy(truncated = true)) }
            openMenu("next")
            compose.onNodeWithTag("queue-move-front-next").assertDoesNotExist()
            compose.onNodeWithTag("queue-up-next").assertDoesNotExist()
            closeMenu()
            compose.runOnIdle { queue = mixed.copy(queue = mixedPage.copy(truncated = true, orderComplete = true)) }
            compose.onNodeWithText(compose.activity.getString(R.string.ui_queue_limited)).assertDoesNotExist()
            openMenu("next")
            compose.onNodeWithTag("queue-move-front-next").assertIsEnabled()
            compose.onNodeWithTag("queue-up-next").assertIsEnabled().performClick()
            compose.runOnIdle { queue = mixed.copy(composer = ComposerOptions()) }
            openMenu("next")
            compose.onNodeWithTag("queue-move-front-next").assertIsEnabled()
            compose.onNodeWithTag("queue-send-now-next").assertDoesNotExist()
            closeMenu()
            val current = mixedPage.copy(items = mixedPage.items.map { if (it.id == next.id) it.copy(canSendNow = true) else it })
            compose.runOnIdle { queue = mixed.copy(queue = current) }
            openMenu("next")
            compose.onNodeWithTag("queue-send-now-next").assertIsEnabled().assertTextEquals(compose.activity.getString(R.string.ui_steer)).performClick()
            compose.runOnIdle {
                assertEquals(listOf("next" to 0, "next" to 1), moves)
                assertEquals(listOf("next"), immediateSends)
            }
        } finally { controller.background(); scope.cancel() }
    }
}
