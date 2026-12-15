package dev.codex.mobile

import android.graphics.BitmapFactory
import android.graphics.Color
import android.os.Bundle
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class NavigationActivityScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private lateinit var controller: MobileController
    private var activityTag = "activity-item-chat-01-terminal"
    private val device get() = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }
    private fun capture(name: String) {
        clearKnownLauncherDialog(compose.activity, device, name.removeSuffix(".png"))
        compose.waitForIdle(); device.waitForIdle()
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
    private fun waitTag(tag: String) = compose.waitUntil(15000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }

    private fun assertScreenCanvas(name: String, expected: Int) {
        capture(name)
        val file = File(compose.activity.getExternalFilesDir(null), name)
        val bitmap = requireNotNull(BitmapFactory.decodeFile(file.path))
        try {
            assertEquals("$name status-bar background", expected, bitmap.getPixel(bitmap.width / 2, 1))
            assertEquals("$name page background", expected, bitmap.getPixel(1, bitmap.height / 3))
        } finally {
            bitmap.recycle()
        }
    }

    @Test fun overviewProjectsAndSettingsShareTheDarkCanvas() {
        waitTag("navigation-drawer")
        assertEquals("dark", saved().theme)
        compose.onNodeWithTag("draft-input").assertDoesNotExist()
        compose.onNodeWithTag("drawer-projects").assertIsDisplayed().assertIsEnabled().performClick()
        waitTag("project-search")
        assertScreenCanvas("oled-projects.png", Color.BLACK)
        compose.onNodeWithTag("overview-back").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("drawer-settings").assertIsDisplayed().assertIsEnabled()
        assertScreenCanvas("oled-home.png", Color.BLACK)
        compose.onNodeWithTag("drawer-settings").performClick()
        compose.onNodeWithTag("settings-app-version").assertIsDisplayed()
        assertScreenCanvas("oled-settings.png", Color.BLACK)
        compose.onNodeWithTag("settings-search-open").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("settings-search-input").assertIsDisplayed()
        assertScreenCanvas("oled-settings-search.png", Color.BLACK)
    }

    @Test fun recentChatsAreInThumbReachAndPinsChangeProjectOrder() {
        waitTag("navigation-drawer")
        waitTag("chat-chat-02")
        val feed = compose.onNodeWithTag("navigation-drawer").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val fab = compose.onNodeWithTag("feed-new-chat").assertIsEnabled().fetchSemanticsNode().boundsInRoot
        assertTrue("New chat stays in the lower right", fab.center.x > feed.center.x && fab.center.y > feed.center.y)
        capture("overview-thumb-reach.png")

        compose.onNodeWithTag("drawer-projects").assertIsEnabled().performClick()
        waitTag("project-project-beta")
        fun row(id: String) = compose.onNodeWithTag("project-$id").assertIsDisplayed()
        fun y(id: String) = row(id).fetchSemanticsNode().boundsInRoot.top
        val byPosition = listOf("project-alpha", "project-beta").sortedBy(::y)
        val first = byPosition.first()
        val pinned = byPosition.last()
        val pin = compose.onNodeWithTag("project-pin-$pinned")
        pin.assertIsDisplayed().assertIsEnabled().assertIsOff().performClick().assertIsOn()
        compose.waitUntil(10000) { saved().pinnedProjects.firstOrNull()?.id == pinned }
        assertTrue("Pinned project moves ahead of the previously first project", y(pinned) < y(first))
        capture("overview-pinned-project.png")
        pin.performClick().assertIsOff()
        compose.waitUntil(10000) { saved().pinnedProjects.isEmpty() }
        assertTrue("Unpin restores project activity order", y(first) < y(pinned))
        compose.onNodeWithTag("overview-back").performClick()
        chooseChat("chat-02")
        compose.onNodeWithContentDescription("Back to chats").assertIsEnabled().performClick()
        chooseChat("chat-01")
    }

    @Test fun fifthRecentChatRaisesTheWholeSectionByOneRow() {
        waitTag("navigation-drawer")
        val controls = listOf("quick-scheduled-tasks", "drawer-projects", "quick-search-open", "drawer-settings")
            .map { compose.onNodeWithTag(it).assertIsEnabled().fetchSemanticsNode().boundsInRoot }
        assertTrue(controls.zipWithNext().all { (left, right) -> left.right <= right.left })
        compose.onNodeWithTag("quick-server-all").assertDoesNotExist()
        compose.onNodeWithTag("quick-server-filters").assertDoesNotExist()
        val list = compose.onNodeWithTag("chat-list")
        list.performScrollToNode(hasTestTag("load-more-chats"))
        list.performTouchInput { swipeUp() }
        compose.onNodeWithTag("load-more-chats").assertIsDisplayed().assertIsEnabled()
        val fab = compose.onNodeWithTag("feed-new-chat").assertIsDisplayed()
        assertTrue("Scroll padding keeps the load control above the FAB",
            compose.onNodeWithTag("load-more-chats").getUnclippedBoundsInRoot().bottom <= fab.getUnclippedBoundsInRoot().top)
        capture("overview-five-recent.png")
    }

    private fun outline(turnId: String): TimelinePage {
        compose.waitUntil(15000) {
            controller.state.value.timelines[turnId]?.let { it.current && it.page?.grouped == true } == true
        }
        return controller.state.value.timelines.getValue(turnId).page!!
    }
    private fun openActivityGroup(group: HistoryGroup, itemId: String) {
        assertNull(controller.state.value.historyGroups[group.id]?.page)
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag(group.key))
        compose.onNodeWithTag(group.key).assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(15000) {
            controller.state.value.historyGroups[group.id]?.let { window ->
                window.current && window.page?.events?.any { it.activity?.id == itemId } == true
            } == true
        }
    }
    private fun chooseChat(id: String) {
        compose.onNodeWithTag("chat-$id").performClick()
        compose.waitUntil(10000) { saved().selectedId == id }
        waitTag("draft-input")
    }
    private fun activityEvidence(checkpoint: String) {
        fun bounds(tag: String) = runCatching { compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot.toString() }.getOrDefault("not composed")
        val description = runCatching { compose.onNodeWithTag(activityTag).fetchSemanticsNode().config[SemanticsProperties.StateDescription] }.getOrDefault("not composed")
        val state = controller.state.value
        val text = "$checkpoint selected=${state.selectedId} row=$activityTag bounds=${bounds(activityTag)} state=$description history=${bounds("history-list")} header=${bounds("remote-header")} latest=${bounds("scroll-to-latest")} composer=${bounds("composer-shell")} detail=${state.activityDetailTarget?.itemId} detailCurrent=${state.activityDetailCurrent} anchor=${state.historyPosition}"
        File(compose.activity.getExternalFilesDir(null), "navigation-activity-diagnostic.txt").appendText(text + "\n")
        InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putString("navigationActivityDiagnostic", text) })
    }
    private fun tapActivity(itemId: String, checkpoint: String) {
        activityTag = "activity-item-$itemId"
        val index = compose.runOnIdle { conversationRows(controller.state.value, controller.state.value.historyPosition.expandedWork.toSet()).asReversed().indexOfFirst { it.event?.activity?.id == itemId } }
        assertTrue("The actual source activity must be loaded: $itemId", index >= 0)
        compose.onNodeWithTag("history-list").performScrollToIndex(index)
        compose.waitForIdle()
        activityEvidence("before-$checkpoint")
        capture("navigation-activity-before-$checkpoint.png")
        val row = compose.onNodeWithTag(activityTag).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val history = compose.onNodeWithTag("history-list").fetchSemanticsNode().boundsInRoot
        val header = compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
        val latest = compose.onAllNodesWithTag("scroll-to-latest").fetchSemanticsNodes().singleOrNull()?.boundsInRoot
        assertTrue("The complete activity row must be inside history and below the floating header: $row", row.top >= maxOf(history.top, header.bottom) - 1 && row.bottom <= history.bottom + 1)
        val point = Offset(row.left + row.width * .25f, row.center.y)
        assertTrue("The real activity tap must avoid the floating latest button", latest?.contains(point) != true)
        // Match the proven timeline interaction: bottom-align the source row and
        // touch its exposed title, never a center point covered by another control.
        compose.onNodeWithTag(activityTag).performTouchInput { click(Offset(width * .25f, centerY)) }
        compose.waitForIdle()
        activityEvidence("after-$checkpoint")
        capture("navigation-activity-after-$checkpoint.png")
        compose.onNodeWithTag(activityTag).assert(SemanticsMatcher("The tapped activity is expanded") {
            runCatching { it.config[SemanticsProperties.StateDescription] }.getOrNull()?.contains("; expanded;") == true
        })
    }

    @Test fun projectsQuickSwitchAndActualActivityAreSeparateReachableViews() {
        compose.runOnIdle { controller = ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        try { checkProjectsAndActivity() }
        catch (failure: Throwable) {
            runCatching { activityEvidence("failure") }
            runCatching { capture("navigation-activity-failure.png") }
            throw failure
        }
    }
    private fun checkProjectsAndActivity() {
        compose.openRetainedChat()
        waitTag("draft-input")
        assertEquals("chat-01", saved().selectedId)
        compose.onNodeWithContentDescription("Device settings").assertDoesNotExist()
        compose.onNodeWithTag("mode-picker").assertDoesNotExist()
        waitTag("activity-progress")
        compose.onNodeWithTag("activity-progress").assertIsDisplayed()
        waitTag("activity-headline")
        compose.onNodeWithTag("activity-headline").assertIsDisplayed().assertTextContains("Reading table contract")
        val active = outline("chat-01-turn-35")
        assertTrue("Active history keeps reasoning headings out of the timeline", active.events.none { it.activity?.kind == "reasoning" })
        compose.onNodeWithTag("activity-summary-chat-01-reasoning").assertDoesNotExist()
        compose.onNodeWithTag("activity-item-chat-01-reasoning").assertDoesNotExist()
        compose.onNodeWithTag("activity-item-chat-01-terminal").assertDoesNotExist()
        capture("navigation-activity-closed-work.png")
        capture("chat-active-work.png")
        val actions = active.events.firstNotNullOf { it.group?.takeIf { descriptor -> descriptor.key == "work:chat-01-turn-35:chat-01-terminal" } }
        openActivityGroup(actions, "chat-01-terminal")
        tapActivity("chat-01-terminal", "terminal")
        waitTag("activity-detail-command")
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("activity-detail-command"))
        compose.onNodeWithTag("activity-detail-command").assertTextEquals("synthetic-check --inspect")
        compose.onNodeWithTag("activity-detail-output").assertTextContains("Checks passed.", substring = true)
        capture("remote-command-detail.png")
        compose.onNodeWithTag("copy-activity-command").performClick()
        compose.onNodeWithTag("copy-activity-command").assertTextContains("Copied", substring = true)
        compose.onNodeWithTag("activity-detail-close").performClick()
        compose.onNodeWithTag("activity-detail-command").assertDoesNotExist()
        // The timeline scenario opens this same group from persisted reading state.
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag(actions.key))
        compose.onNodeWithTag(actions.key).assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(10000) { saved().historyPositions["chat-01"]?.expandedWork?.contains(actions.key) == false }
        compose.onNodeWithTag("activity-item-chat-01-terminal").assertDoesNotExist()

        compose.onNodeWithTag("chat-switcher").performClick()
        compose.onNodeWithTag("quick-chat-picker").assertIsDisplayed()
        compose.onNodeWithTag("quick-chat-close").assertTextContains("Chats")
        compose.onNodeWithTag("navigation-drawer").assertIsNotDisplayed()
        compose.onNodeWithTag("chat-chat-01").assertIsDisplayed().assertTextContains("Project Alpha")
        compose.onNodeWithTag("chat-chat-02").assertIsDisplayed().assertTextContains("Project Beta")
        capture("chat-quick-switcher.png")
        compose.onNodeWithTag("quick-search-open").performClick()
        val chatSearch = compose.onNodeWithTag("quick-chat-search")
        chatSearch.performTextInput("project alpha")
        compose.onNodeWithTag("chat-chat-02").assertDoesNotExist()
        compose.onNodeWithTag("chat-list").performScrollToNode(hasTestTag("chat-chat-03"))
        compose.onNodeWithTag("chat-chat-03").assertIsDisplayed().assertTextContains("Project Alpha")
        chooseChat("chat-03")
        compose.onNodeWithTag("quick-chat-picker").assertDoesNotExist()
        val completed = outline("chat-03-turn-35")
        compose.onNodeWithTag("activity-item-chat-03-failed-tool").assertDoesNotExist()
        val previous = completed.events.firstNotNullOf { it.group?.takeIf { descriptor -> descriptor.kind == "work" } }
        openActivityGroup(previous, "chat-03-failed-tool")
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("activity-item-chat-03-failed-tool"))
        // Failed tools remain explicit in their actual chronological positions.
        compose.onNodeWithTag("activity-item-chat-03-failed-tool").assertIsDisplayed().assertTextContains("Failed", substring = true)
        tapActivity("chat-03-failed-tool", "failed-terminal")
        waitTag("activity-detail-command")
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("activity-detail-command"))
        compose.onNodeWithTag("activity-detail-command").assertTextEquals("synthetic-check --fail")
        compose.onNodeWithTag("activity-detail-close").performClick()
        capture("chat-completed-work.png")

        checkOverview()
        compose.onNodeWithTag("drawer-projects").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        waitTag("project-project-alpha")
        compose.onNodeWithTag("project-search").performTextInput("bEtA")
        compose.waitUntil(15000) { compose.onAllNodesWithTag("project-project-alpha").fetchSemanticsNodes().isEmpty() }
        compose.onNodeWithTag("project-project-alpha").assertDoesNotExist()
        compose.onNodeWithTag("project-project-beta").assertIsDisplayed()
        capture("chat-project-search.png")
        compose.onNodeWithTag("clear-project-search").performClick()
        waitTag("project-project-alpha")
        capture("chat-projects.png")
        compose.onNodeWithTag("project-project-alpha").performClick()
        waitTag("chat-chat-01")
        compose.onNodeWithTag("chat-chat-02").assertDoesNotExist()
        val projectChats = compose.onNodeWithTag("chat-list")
        projectChats.performScrollToNode(hasTestTag("load-more-chats"))
        compose.onNodeWithTag("load-more-chats").assertIsEnabled().performClick()
        compose.waitUntil(10000) {
            compose.onAllNodesWithTag("load-more-chats").fetchSemanticsNodes().isEmpty()
        }
        projectChats.performScrollToNode(hasTestTag("chat-chat-18"))
        compose.onNodeWithTag("chat-chat-18").assertIsDisplayed()
        capture("chat-project-history.png")
        compose.onNode(hasText("Project Alpha", substring = true) and SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading)).assertIsDisplayed()
        compose.onNodeWithTag("overview-back").assertIsDisplayed().assertIsEnabled()
        chooseChat("chat-18")
        compose.onNodeWithTag("chat-switcher").assertTextContains("Example chat 18", substring = true)

        compose.onNodeWithContentDescription("Back to chats").performClick()
        compose.onNodeWithTag("overview-back").performClick()
        compose.onNodeWithTag("project-none").assertIsDisplayed().assertIsEnabled().performClick()
        waitTag("chat-chat-25")
        compose.onNodeWithTag("chat-chat-01").assertDoesNotExist()
        chooseChat("chat-25")
        compose.onNodeWithTag("chat-switcher").assertTextContains("Example chat 25", substring = true)

        compose.onNodeWithTag("chat-switcher").performClick()
        compose.onNodeWithTag("overview-back").performClick()
        compose.onNodeWithTag("overview-back").performClick()
        chooseChat("chat-01")
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")
        // History still exposes the full catalog, independent of the last folder.
        compose.onNodeWithContentDescription("Back to chats").performClick()
        compose.openOverviewHistory()
        chooseChat("chat-01")
    }

    private fun checkOverview() {
        compose.onNodeWithContentDescription("Back to chats").assertIsEnabled().performClick()
        compose.onNodeWithTag("quick-chat-search").assertTextContains("project alpha")
        compose.onNodeWithTag("quick-search-close").performClick()
        val feed = compose.onNodeWithTag("navigation-drawer").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        assertEquals("The feed occupies the entire chat canvas",
            compose.onNodeWithTag("chat-canvas").fetchSemanticsNode().boundsInRoot, feed)
        compose.onNodeWithTag("drawer-settings").assertIsDisplayed().assertIsEnabled()
        compose.onNodeWithTag("quick-scheduled-tasks").assertIsDisplayed().assertIsEnabled()
        compose.onNodeWithTag("feed-new-chat").assertIsDisplayed().assertIsEnabled()
        compose.onNodeWithTag("chat-chat-02").assertIsDisplayed().assertTextContains("Review needs attention")
        assertEquals("chat-03", controller.state.value.selectedId)

        compose.onNodeWithTag("quick-search-open").performClick()
        compose.onNodeWithTag("quick-chat-search").performTextReplacement("Example chat 3")
        compose.onNodeWithTag("chat-list").performScrollToNode(hasTestTag("chat-chat-03"))
        compose.onNodeWithTag("chat-chat-02").assertDoesNotExist()
        compose.onNodeWithTag("feed-matching-projects").assertIsEnabled()
        compose.onNodeWithTag("chat-chat-03").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("navigation-drawer").assertDoesNotExist()
        compose.onNodeWithTag("chat-switcher").assertTextContains("Example chat 3", substring = true)
        compose.onNodeWithContentDescription("Back to chats").assertIsEnabled().performClick()
        compose.onNodeWithTag("quick-chat-search").assertTextContains("Example chat 3")
        compose.onNodeWithTag("quick-search-close").performClick()
    }
}
