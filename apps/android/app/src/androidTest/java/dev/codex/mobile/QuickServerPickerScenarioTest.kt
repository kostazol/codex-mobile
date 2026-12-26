package dev.codex.mobile

import android.content.ContextWrapper
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipeLeft
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.job
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class QuickServerPickerScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private class Pc(val key: String, val name: String, val active: Boolean = false, val offline: Boolean = false,
        sharedRecent: Boolean = false, staleProject: Boolean = false) {
        private val reference = ComposerReferenceApi()
        private val projectMoved = AtomicBoolean(!staleProject)
        val origin = "https://$key.example.invalid"
        val session = reference.session.copy(serverId = "$key-server", accountEpoch = "$key-account",
            deviceId = "$key-device", accessToken = "$key-access", refreshToken = "$key-refresh",
            capabilities = reference.session.capabilities.copy(projects = true))
        val shared = Chat(SHARED, "Conversation on $key", 3, "waiting")
        val recent = Chat(if (sharedRecent) SHARED_RECENT else "recent-$key", "Recent chat on $key", key.single().code.toLong(),
            "idle", project = "Project on $key", projectId = "project-$key")
        val older = Chat("older-$key", "Older chat on $key", 1, "idle")
        val archivedMatch = Chat("old-search-$key", "Graylog on $key", 1, "idle")
        val searches = AtomicInteger()
        val searchProjectless = AtomicBoolean()
        val historyRevision = "history-on-$key"
        val api: MobileApi = object : MobileApi by reference, ChatLookupApi {
            override suspend fun lookupChats(token: String, ids: List<String>): ChatPage {
                assertEquals(session.accessToken, token)
                val rows = listOf(shared, recent, older.copy(project = "Moved on $key", projectId = "moved-$key"), archivedMatch)
                return ChatPage(1, emptyList(), rows.filter { it.id in ids }, revision = "lookup-$key",
                    observedAt = 4, activityCoverage = "observed")
            }
            override suspend fun identity(token: String): Identity {
                assertEquals(session.accessToken, token)
                return Identity(1, session.serverId, session.accountEpoch, session.capabilities)
            }

            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                assertEquals(session.accessToken, token)
                if (offline) throw ApiFailure(0, "Synthetic PC is unavailable")
                return if (cursor == null) Reply(ChatPage(1, listOf(shared).filter { active }, listOf(recent),
                    nextCursor = "older-page-$key", revision = "catalog-$key", observedAt = 3, activityCoverage = "complete"))
                else {
                    assertEquals("older-page-$key", cursor)
                    Reply(ChatPage(1, listOf(shared).filter { active }, listOf(older), revision = "older-$key",
                        observedAt = 3, activityCoverage = "complete"))
                }
            }

            override suspend fun searchChats(token: String, query: String, projectId: String?, projectless: Boolean,
                cursor: String?): ChatPage {
                assertEquals(session.accessToken, token)
                if (query == "Unmatched") return ChatPage(1, emptyList(), emptyList(), revision = "empty-$key",
                    observedAt = 3, activityCoverage = "observed", searchCoverage = "complete")
                assertEquals("graylog", query.lowercase())
                searches.incrementAndGet()
                if (offline) throw ApiFailure(0, "Synthetic PC is unavailable")
                if (projectless) searchProjectless.set(true)
                val page = ChatPage(1, emptyList(), emptyList(), nextCursor = "find-graylog-$key", revision = "search-$key",
                    observedAt = 3, activityCoverage = "observed", searchCoverage = "partial")
                return if (cursor == null) page else {
                    assertEquals("find-graylog-$key", cursor)
                    page.copy(recent = listOf(archivedMatch), nextCursor = null, searchCoverage = "complete")
                }
            }

            override suspend fun projects(token: String, cursor: String?, revision: String?, query: String?): Reply<ProjectPage> {
                assertEquals(session.accessToken, token)
                if (offline) throw ApiFailure(0, "Synthetic PC is unavailable")
                val id = if (projectMoved.get()) "project-$key" else "old-project-$key"
                return Reply(ProjectPage(1, listOf(Project(id, "Project on $key")), revision = "projects-$id", observedAt = 3))
            }

            override suspend fun projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String?, revision: String?): Reply<ChatPage> {
                assertEquals(session.accessToken, token)
                if (projectId == "old-project-$key" && projectMoved.compareAndSet(false, true)) {
                    throw ApiFailure(404, "This project is unavailable.", code = "project_unavailable")
                }
                if (projectless) return Reply(ChatPage(1, emptyList(), emptyList(), revision = "projectless-$key",
                    observedAt = 3, activityCoverage = "observed"))
                assertEquals("project-$key", projectId)
                return Reply(ChatPage(1, emptyList(), listOf(recent), revision = "project-chats-$key", observedAt = 3, activityCoverage = "complete"))
            }

            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                assertEquals(session.accessToken, token)
                return Reply(HistoryPage(1, id, listOf(Turn("turn-$key", "completed",
                    messages = listOf(Message("message-$key", "assistant", "History from server $key")))),
                    revision = historyRevision, observedAt = 3))
            }
        }

        fun saved(selected: String? = null) = SavedState(serverUrl = origin, session = session, selectedId = selected,
            selectedChatSummary = shared.takeIf { selected == shared.id },
            drafts = mapOf(SHARED to "Draft on $key", recent.id to "Recent draft on $key"), serverName = name)
        val activeRow get() = "quick-chat-$origin-$SHARED"
        val recentRow get() = "quick-chat-$origin-${recent.id}"
        val notificationProfileId get() = pushProfileId(origin, session.serverId, session.deviceId)
        fun rowKey(chatId: String) = "$origin\u0000$chatId"
    }

    @Test fun allFiltersBrowseAndOpenKeepTheirServerScope() = runBlocking<Unit> {
        val first = Pc("a", "Main work workstation", active = true)
        val second = Pc("b", "Living room workstation", sharedRecent = true)
        val third = Pc("c", "Laptop for daytime travel", offline = true)
        val fourth = Pc("d", "Secondary shared computer")
        val last = Pc("e", "Spare home workstation", active = true, sharedRecent = true, staleProject = true)
        val renamed = "Dedicated reporting workstation"
        val peers = listOf(first, second, third, fourth, last).associateBy { it.origin }
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) {
            override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "quick-server-picker-scenario").apply { mkdirs() }
        }
        val disk = EncryptedStore(isolated)
        disk.save(first.saved(SHARED).copy(inactiveServers = listOf(second, third, fourth, last).map { it.saved() }))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ peers.getValue(it).api }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(state, controller) }
            }
            compose.waitUntil(5000) { controller.state.value.history?.revision == first.historyRevision }
            assertCurrent(controller, first)
            compose.openRetainedChat()
            compose.onNodeWithTag("draft-input").assertTextEquals("Draft on a")
            renameInactivePc(last, renamed)
            assertEquals(renamed, disk.load().inactiveServers.single { it.serverUrl == last.origin }.serverName)
            assertCurrent(controller, first)

            click("chat-switcher")
            compose.onNodeWithTag("quick-server-all").assertIsDisplayed().assertIsSelected()
            waitForTag(first.activeRow)
            waitForTag(last.activeRow)
            val offline = compose.activity.getString(R.string.quick_servers_unavailable, third.name)
            compose.waitUntil(5000) { compose.onAllNodes(hasText(offline)).fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithText(offline).assertIsDisplayed()
            compose.onNodeWithTag(first.activeRow).assertTextContains(first.name)
            compose.onNodeWithTag(last.activeRow).assertTextContains(renamed)
            val orderedRecent = listOf(last, fourth, second, first).map { it.rowKey(it.recent.id) }
            compose.waitUntil(5000) { orderedRecent.all { quickListIndex(it) >= 0 } }
            val activeHeading = quickListIndex("quick-servers-active")
            val recentHeading = quickListIndex("quick-servers-recent")
            assertTrue(activeHeading >= 0 && recentHeading > activeHeading)
            listOf(first, last).forEach { pc ->
                assertTrue(quickListIndex(pc.rowKey(SHARED)) in (activeHeading + 1) until recentHeading)
            }
            val recentIndices = orderedRecent.map(::quickListIndex)
            assertTrue(recentIndices.first() > recentHeading)
            assertTrue(recentIndices.zipWithNext().all { (newer, older) -> newer < older })
            assertEquals(-1, quickListIndex(third.rowKey(third.recent.id)))
            assertEquals(-1, quickListIndex(last.rowKey(last.older.id)))
            scrollToQuickRow(last.recentRow)
            compose.onNodeWithTag(last.recentRow).assertIsDisplayed().assertTextContains(renamed)
            scrollToQuickRow(second.recentRow)
            compose.onNodeWithTag(second.recentRow).assertIsDisplayed().assertTextContains(second.name)

            val activeChip = "quick-server-${last.origin}"
            swipeToChip("quick-server-filters", activeChip)
            click(activeChip)
            compose.onNodeWithTag(activeChip).assertIsSelected()
            assertEquals(-1, quickListIndex(first.rowKey(SHARED)))
            assertEquals(-1, quickListIndex(first.rowKey(first.recent.id)))
            assertEquals(-1, quickListIndex(second.rowKey(second.recent.id)))
            assertTrue(quickListIndex(last.rowKey(last.recent.id)) > quickListIndex("quick-servers-recent"))
            scrollToQuickRow(last.activeRow)
            compose.onNodeWithTag(last.activeRow).assertIsDisplayed()
            assertCurrent(controller, first)

            // A filtered PC opens its Projects directly, retaining the feed's filter on Back.
            click("drawer-projects")
            compose.onNodeWithTag("quick-server-all").assertDoesNotExist()
            val browseChip = "quick-browse-${last.origin}"
            compose.waitUntil(5000) { compose.onNodeWithTag(browseChip).isDisplayed() }
            compose.onNodeWithTag(browseChip).assertIsSelected()
            waitForTag("project-old-project-e")
            click("project-old-project-e")
            compose.waitUntil(5000) { compose.onNodeWithTag("project-search").isDisplayed() }
            // Refresh the index after stale membership has been reported.
            click("overview-back")
            click("drawer-projects")
            waitForTag("project-project-e")
            click("project-project-e")
            waitForTag(last.recentRow)
            assertCurrent(controller, first)
            click("overview-back")
            click("project-none")
            click("quick-search-open")
            compose.onNodeWithTag("quick-chat-search").performTextReplacement("Graylog")
            click("feed-search-remote")
            val match = "quick-chat-${last.origin}-${last.archivedMatch.id}"
            waitForTag(match)
            assertTrue(last.searchProjectless.get())
            assertEquals(2, last.searches.get())
            assertCurrent(controller, first)
            click("feed-search-local")
            checkEmptySearch(R.string.feed_no_matches_folder)
            click("quick-search-close")
            click("overview-back")
            click("overview-back")

            waitForTag(last.activeRow)
            compose.onNodeWithTag(activeChip).assertIsDisplayed().assertIsSelected()
            compose.onNodeWithTag(first.activeRow).assertDoesNotExist()
            scrollToQuickRow("load-more-chats")
            click("load-more-chats")
            val olderRow = "quick-chat-${last.origin}-${last.older.id}"
            scrollToQuickRow(olderRow)
            compose.onNodeWithTag(olderRow).assertIsDisplayed().assertTextContains(last.older.title)
            compose.waitUntil(5000) {
                compose.onAllNodes(hasTestTag(olderRow) and hasText("Moved on e")).fetchSemanticsNodes().isNotEmpty()
            }
            compose.onNodeWithTag(olderRow).assertIsDisplayed().assertTextContains("Moved on e")
            assertCurrent(controller, first)
            scrollToQuickRow(last.activeRow)
            click(last.activeRow)
            compose.waitUntil(5000) { controller.state.value.history?.revision == last.historyRevision }
            assertCurrent(controller, last)
            compose.onNodeWithTag("quick-chat-picker").assertDoesNotExist()
            compose.onNodeWithTag("chat-switcher").assertTextContains(renamed)
            compose.onNodeWithTag("draft-input").assertTextEquals("Draft on e")

            openSettings()
            compose.onNodeWithTag("settings-notifications").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            val lastProfileTag = "settings-notification-profile-${last.notificationProfileId}"
            val activeProfile = compose.onNodeWithTag(lastProfileTag)
            val inactiveProfile = compose.onNodeWithTag("settings-notification-profile-${first.notificationProfileId}")
            val notificationPc = compose.onNodeWithTag("settings-notification-pc")
            activeProfile.performScrollTo().assertIsDisplayed().assertTextContains(renamed, substring = false)
            compose.onNodeWithTag("settings-notification-active-${last.notificationProfileId}", useUnmergedTree = true)
                .assertIsDisplayed()
            activeProfile.assertIsEnabled().performClick()
            notificationPc.assertIsDisplayed().assertTextEquals(renamed)
            click("settings-back")

            inactiveProfile.performScrollTo().assertIsDisplayed().assertTextContains(first.name, substring = false)
            compose.onNodeWithTag("settings-notification-active-${first.notificationProfileId}", useUnmergedTree = true)
                .assertDoesNotExist()
            val selectionGeneration = controller.state.value.serverSelectionGeneration
            inactiveProfile.assertIsEnabled().performClick()
            notificationPc.assertIsDisplayed().assertTextEquals(first.name)
            assertCurrent(controller, last)
            assertEquals(selectionGeneration, controller.state.value.serverSelectionGeneration)

            val back = compose.activity.onBackPressedDispatcher
            compose.runOnIdle { back.onBackPressed() }
            waitForTag(lastProfileTag)
            notificationPc.assertDoesNotExist()
            activeProfile.performScrollTo().assertIsDisplayed().assertTextContains(renamed, substring = false)
            compose.runOnIdle { back.onBackPressed() }
            waitForTag("settings-notifications")
            compose.onNodeWithTag("settings-notifications").assertIsDisplayed()
            notificationPc.assertDoesNotExist()
            compose.leaveSettingsForChat()
            assertCurrent(controller, last)

            click("chat-switcher")
            click("quick-server-all")
            compose.onNodeWithTag("quick-server-all").assertIsSelected()
            waitForTag(first.activeRow)
            click("drawer-projects")
            // PC e has the newest raw catalog update, independent of the current open chat or grouping.
            compose.waitUntil(5000) { compose.onNodeWithTag(browseChip).isDisplayed() }
            compose.onNodeWithTag(browseChip).assertIsSelected()
            compose.onNodeWithTag("quick-browse-servers").performScrollToNode(hasTestTag("quick-browse-${third.origin}"))
            click("quick-browse-${third.origin}")
            compose.onNodeWithTag("quick-browse-${third.origin}").assertIsSelected()
            assertCurrent(controller, last)
            click("overview-back")
            compose.onNodeWithTag("quick-server-all").assertIsSelected()
            click("quick-search-open")
            val search = compose.onNodeWithTag("quick-chat-search")
            search.performTextReplacement("Graylog")
            compose.onNodeWithTag("feed-search-remote").assertDoesNotExist()
            assertEquals(0, first.searches.get())
            click("quick-server-${first.origin}")
            search.assertTextContains("Graylog")
            click("feed-search-remote")
            waitForTag("quick-chat-${first.origin}-${first.archivedMatch.id}")
            assertEquals(2, first.searches.get())
            click("feed-search-local")
            compose.onNodeWithTag("quick-chat-${first.origin}-${first.archivedMatch.id}").assertDoesNotExist()
            checkEmptySearch(R.string.feed_no_matches_pc)
            click("quick-search-close")
            waitForTag(first.activeRow)
            click(first.activeRow)
            compose.waitUntil(5000) { controller.state.value.history?.revision == first.historyRevision }
            assertCurrent(controller, first)
            compose.onNodeWithTag("draft-input").assertTextEquals("Draft on a")

            click("chat-switcher")
            val idleChip = "quick-server-${second.origin}"
            compose.onNodeWithTag("quick-server-filters").performScrollToNode(hasTestTag(idleChip))
            click(idleChip)
            compose.waitUntil(5000) { quickListIndex(second.rowKey(second.recent.id)) >= 0 }
            compose.onNodeWithTag("quick-servers-recent").assertIsDisplayed()
            assertEquals(-1, quickListIndex(first.rowKey(SHARED)))
            assertEquals(-1, quickListIndex(last.rowKey(last.recent.id)))
            scrollToQuickRow(second.recentRow)
            click(second.recentRow)
            compose.waitUntil(5000) {
                val state = controller.state.value
                state.serverUrl == second.origin && state.selectedId == SHARED_RECENT && state.history?.revision == second.historyRevision
            }
            compose.onNodeWithTag("quick-chat-picker").assertDoesNotExist()
            compose.onNodeWithTag("chat-switcher").assertTextContains(second.name, substring = true)
            compose.onNodeWithTag("draft-input").assertTextEquals("Recent draft on b")
        } finally {
            compose.runOnIdle { controller.background() }
            scope.coroutineContext.job.cancelAndJoin()
        }
    }

    private fun renameInactivePc(pc: Pc, name: String) {
        openSettings()
        compose.onNodeWithTag("settings-computers").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("server-rename-${pc.origin}").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("server-name-input").performTextReplacement(name)
        click("server-name-save")
        compose.waitUntil(5000) { compose.onAllNodes(hasTestTag("server-rename-dialog")).fetchSemanticsNodes().isEmpty() }
        click("settings-back")
        compose.leaveSettingsForChat()
    }

    private fun openSettings() {
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.ui_back_chats))
            .assertIsDisplayed().assertIsEnabled().performClick()
        click("drawer-settings")
    }

    private fun swipeToChip(row: String, tag: String) {
        repeat(4) {
            compose.onNodeWithTag(row).performTouchInput { swipeLeft() }
            // LazyRow may precompose a chip that is still outside its clipped viewport.
            if (compose.onNodeWithTag(tag).isDisplayed()) return
        }
        compose.onNodeWithTag(tag).assertIsDisplayed()
    }

    private fun assertCurrent(controller: MobileController, pc: Pc) = compose.runOnIdle {
        val state = controller.state.value
        assertEquals(pc.origin, state.serverUrl)
        assertEquals(SHARED, state.selectedId)
        assertEquals("Draft on ${pc.key}", state.draft)
        assertEquals(pc.historyRevision, state.history?.revision)
    }

    private fun checkEmptySearch(expected: Int) {
        compose.onNodeWithTag("quick-chat-search").performTextReplacement("Unmatched")
        val local = compose.activity.getString(R.string.ui_chats_no_matches)
        val remote = compose.activity.getString(expected)
        compose.waitUntil(5000) { compose.onAllNodes(hasText(local)).fetchSemanticsNodes().isNotEmpty() }
        click("feed-search-remote")
        compose.waitUntil(5000) { compose.onAllNodes(hasText(remote)).fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithText(remote).assertIsDisplayed()
        compose.onNodeWithText(local).assertDoesNotExist()
        click("feed-search-local")
    }

    private fun waitForTag(tag: String) = compose.waitUntil(5000) { compose.onAllNodes(hasTestTag(tag)).fetchSemanticsNodes().isNotEmpty() }

    private fun quickListIndex(key: String) = compose.onNodeWithTag("quick-active-list")
        .fetchSemanticsNode().config[SemanticsProperties.IndexForKey](key)

    private fun scrollToQuickRow(tag: String) = compose.onNodeWithTag("quick-active-list").performScrollToNode(hasTestTag(tag))

    private fun click(tag: String) = compose.onNodeWithTag(tag).assertIsDisplayed().assertIsEnabled().performClick()

    private companion object {
        const val SHARED = "same-thread-id"
        const val SHARED_RECENT = "same-recent-thread-id"
    }
}
