package dev.codex.mobile

import android.content.ContextWrapper
import android.content.res.Configuration
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.Density
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.time.LocalDate
import java.time.ZoneId
import java.util.Locale
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class QuickServerPickerLayoutScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private class Pc(key: String, val name: String, priority: List<Chat>, recent: List<Chat>) {
        val origin = "https://$key.example.invalid"
        private val reference = ComposerReferenceApi()
        private val session = reference.session.copy(serverId = "$key-server", accountEpoch = "$key-account",
            deviceId = "$key-device", accessToken = "$key-access", refreshToken = "$key-refresh",
            capabilities = reference.session.capabilities.copy(createThreads = true, renameThreads = true, sessionStatus = true, timeline = true))
        val saved = SavedState(serverUrl = origin, serverName = name, session = session)
        val api = object : MobileApi by reference {
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
            override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(
                ChatPage(1, priority, recent, revision = "list-$key", observedAt = System.currentTimeMillis(), activityCoverage = "complete")
            )
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                val turns = when (id) {
                    "sync" -> listOf(
                        Turn("report", "completed", messages = listOf(
                            Message("report", "user", "После поездки в метро на телефоне появились две копии одной заметки. Проверь синхронизацию."),
                            Message("cause", "assistant", "Повторил ошибку. Когда связь возвращается, приложение отправляет ту же заметку ещё раз с новым идентификатором.")
                        )),
                        Turn("fix", "completed", messages = listOf(
                            Message("request", "user", "Исправь и добавь тест на обрыв связи."),
                            Message("result", "assistant", "Теперь при повторной отправке сохраняется исходный идентификатор. Проверил на тесте с обрывом связи. На обоих устройствах осталась одна заметка.")
                        ))
                    )
                    "release" -> listOf(Turn("build", "completed", messages = listOf(
                        Message("build-result", "assistant", "Сборка для Android прошла успешно.")
                    )))
                    else -> emptyList()
                }
                val now = System.currentTimeMillis()
                val history = turns.map { turn ->
                    val events = turn.messages.map { TimelineEvent(it.id, "message", message = it) }
                    turn.copy(outline = TimelinePage(1, id, turn.id, events, revision = "outline-${turn.id}", observedAt = now, grouped = true))
                }
                return Reply(HistoryPage(1, id, history, revision = "history-$id", observedAt = now))
            }
            override suspend fun sessionStatus(token: String, id: String) = SessionStatusPage(
                threadId = id, context = ContextUsage(), observedAt = System.currentTimeMillis(),
                limits = listOf(LimitBucket("codex", "Codex", primary = LimitWindow(76.0, 300)))
            )
        }
        fun row(chat: Chat) = "quick-chat-$origin-${chat.id}"
    }

    @Test fun russianPickerKeepsCompactRowsAndCollapsibleLocalDates() = runBlocking<Unit> {
        val zone = ZoneId.systemDefault()
        val midnight = LocalDate.now(zone).atStartOfDay(zone).toInstant().toEpochMilli()
        val priority = Chat("design", "Подготовить макеты для ревью", midnight, "waiting", project = "design-system")
        val release = Chat("release", "Проверить сборку приложения и подготовить обновление для Android",
            midnight + 5, "idle", project = "mobile-release-automation")
        val current = Chat("sync", "Исправить синхронизацию заметок", midnight + 1, "idle", project = "notes", projectId = "notes-project")
        val work = Pc("work", "STUDIO-WORKSTATION", listOf(priority), listOf(
            release,
            Chat("search", "Обновить поиск по проектам", midnight + 3, "idle", project = "workspace"),
            Chat("map", "Добавить карту маршрута", midnight + 2, "idle", project = "city-guide"),
            current,
            Chat("icons", "Проверить иконки в тёмной теме", midnight - 1, "idle", project = "design-system")
        ))
        val homeChat = Chat("photos", "Собрать альбом из поездки", midnight + 4, "idle",
            project = "photo-library", projectId = "photos-project")
        val home = Pc("home", "Дом", emptyList(), listOf(homeChat))
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val configuration = Configuration(base.resources.configuration).apply {
            setLocale(Locale.forLanguageTag("ru-RU"))
            fontScale = 1.15f
        }
        val resources = base.createConfigurationContext(configuration).resources
        val disk = EncryptedStore(object : ContextWrapper(base) {
            override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "quick-picker-layout").apply { mkdirs() }
        })
        disk.save(work.saved.copy(selectedId = current.id, selectedChatSummary = current, inactiveServers = listOf(home.saved)))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val peers = listOf(work, home).associateBy { it.origin }
        val controller = MobileController({ peers.getValue(it).api }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                CompositionLocalProvider(LocalResources provides resources, LocalConfiguration provides configuration,
                    LocalDensity provides Density(LocalDensity.current.density, configuration.fontScale)) {
                    val state by controller.state.collectAsState()
                    ChatTheme("dark") { MobileScreen(state, controller) }
                }
            }
            compose.waitUntil(5000) { controller.state.value.history != null }
            compose.openRetainedChat()
            click("chat-switcher")
            val row = work.row(release)
            compose.waitUntil(5000) { listOf(row, home.row(homeChat)).all { tag ->
                compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty()
            } }
            compose.onNodeWithTag("quick-server-all").assertIsSelected()
            val tasks = compose.onNodeWithTag("quick-scheduled-tasks").fetchSemanticsNode().boundsInRoot
            val folder = compose.onNodeWithTag("drawer-projects").assertIsDisplayed().assertIsEnabled()
                .assertContentDescriptionEquals("Проекты").fetchSemanticsNode().boundsInRoot
            val titleButton = compose.onNodeWithTag("quick-chat-close").fetchSemanticsNode().boundsInRoot
            val searchButton = compose.onNodeWithTag("quick-search-open").fetchSemanticsNode().boundsInRoot
            val settingsButton = compose.onNodeWithTag("drawer-settings").fetchSemanticsNode().boundsInRoot
            assertEquals(tasks.center.y, folder.center.y, 1f)
            assertTrue(listOf(tasks, folder, titleButton, searchButton, settingsButton)
                .zipWithNext().all { (left, right) -> left.right <= right.left })
            val viewport = compose.onNodeWithTag("quick-chat-viewport").fetchSemanticsNode().boundsInRoot
            val list = compose.onNodeWithTag("quick-active-list").fetchSemanticsNode().boundsInRoot
            assertEquals("The list uses the whole safe area below the filters", viewport.bottom, list.bottom, 1f)
            capture("quick-all.png")
            val filter = "quick-server-${work.origin}"
            click(filter)
            compose.onNodeWithTag(filter).assertIsSelected()
            compose.onNodeWithTag(row).assertIsDisplayed()
            capture("quick-pc.png")
            compose.onNodeWithTag(row).assertTextContains(release.project!!)
            compose.onNode(hasText(work.name) and hasAnyAncestor(hasTestTag(row)), useUnmergedTree = true).assertDoesNotExist()
            compose.onNodeWithTag(home.row(homeChat)).assertDoesNotExist()
            click("quick-server-all")
            val title = line(row, release.title, ellipsized = true)
            val pc = line(row, work.name)
            val project = line(row, release.project!!)
            assertTrue(title.bottom <= pc.top)
            assertTrue(pc.right <= project.left)
            assertEquals(pc.center.y, project.center.y, 2f)
            toggle("Приоритет")
            compose.onNodeWithTag(work.row(priority)).assertDoesNotExist()
            compose.onNodeWithTag(row).assertIsDisplayed()
            toggle("Приоритет")
            compose.onNodeWithTag(work.row(priority)).assertIsDisplayed()
            toggle("Сегодня")
            compose.onNodeWithTag(row).assertDoesNotExist()
            compose.onNodeWithText("Вчера").assertIsDisplayed()
            toggle("Сегодня")
            compose.onNodeWithTag(row).assertIsDisplayed()
            click("quick-search-open")
            compose.onNodeWithTag("drawer-projects").assertDoesNotExist()
            val search = compose.onNodeWithTag("quick-chat-search")
            search.performTextReplacement("PHOTO-LIBRARY")
            compose.onNodeWithTag(home.row(homeChat)).assertIsDisplayed()
            compose.onNodeWithTag(row).assertDoesNotExist()
            // A cached label can still be displayed on a row without proving current folder membership.
            search.performTextReplacement("mobile-release-automation")
            compose.onNodeWithTag(row).assertDoesNotExist()
            compose.onNodeWithTag(home.row(homeChat)).assertDoesNotExist()
            search.performTextReplacement("STUDIO")
            search.assertTextContains("STUDIO")
            compose.onNodeWithTag(home.row(homeChat)).assertDoesNotExist()
            // The IME can cover Today's first result below the Priority section on short displays.
            capture("quick-search-pc.png")
            compose.onNodeWithTag("quick-active-list").performScrollToNode(hasTestTag(row))
            compose.onNodeWithTag(row).assertIsDisplayed().assertTextContains(release.project!!)
            capture("quick-search-result.png")
            click("quick-search-close")
            compose.onNodeWithTag(home.row(homeChat)).assertIsDisplayed()
            click("quick-chat-close")
            compose.onNodeWithTag("quick-chat-picker").assertDoesNotExist()
            assertEquals(work.origin, controller.state.value.serverUrl)
            assertEquals(current.id, controller.state.value.selectedId)
            compose.onNodeWithTag("chat-switcher").assertIsDisplayed().assertIsEnabled()
                .assertTextContains(current.title).assertTextContains(work.name, substring = true)
                .assertTextContains(current.project!!, substring = true)
            compose.onNodeWithTag("header-context", useUnmergedTree = true).assertIsDisplayed()
            compose.onNodeWithTag("header-overflow").assertIsDisplayed().assertIsEnabled()
            compose.onNodeWithTag("history-message-result").assertIsDisplayed()
            compose.onNodeWithTag("history-message-request").assertIsDisplayed()
            capture("quick-chat.png")

            click("header-overflow")
            compose.waitUntil(5000) {
                compose.onAllNodesWithTag("status-limits-summary", useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty()
            }
            compose.onNodeWithTag("menu-new-chat").assertIsDisplayed().assertIsEnabled().assertTextContains("Новый чат")
            compose.onNodeWithTag("menu-rename-chat").assertIsDisplayed().assertIsEnabled().assertTextContains("Переименовать чат")
            compose.onNodeWithTag("menu-copy-session").assertIsDisplayed().assertIsEnabled().assertTextContains("Копировать…")
            capture("quick-menu.png")
            click("menu-copy-session")
            for (tag in listOf("menu-copy-session-id", "menu-copy-deep-link", "menu-copy-working-directory")) {
                compose.onNodeWithTag(tag).assertIsDisplayed().assertIsEnabled()
            }
            capture("quick-copy.png")
            click("menu-copy-back")
            compose.onNodeWithTag("menu-rename-chat").assertIsDisplayed()
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("menu-new-chat").fetchSemanticsNodes().isEmpty() }
            compose.onNodeWithTag("chat-switcher").assertTextContains(current.title)
            click("chat-switcher")
            compose.waitUntil(5000) { compose.onAllNodesWithTag(row).fetchSemanticsNodes().isNotEmpty() }
            click(row)
            compose.waitUntil(5000) { controller.state.value.history?.threadId == release.id }
            compose.onNodeWithTag("quick-chat-picker").assertDoesNotExist()
            compose.onNodeWithTag("chat-switcher").assertIsDisplayed().assertTextContains(release.title)
            compose.onNodeWithTag("history-message-build-result").assertIsDisplayed()
            assertEquals(work.origin, controller.state.value.serverUrl)
            assertEquals(release.id, controller.state.value.selectedId)
            capture("quick-switched.png")
        } finally {
            compose.runOnIdle { controller.background() }
            scope.coroutineContext.job.cancelAndJoin()
        }
    }

    @Test fun singlePcLightThemeKeepsSearchAndSeparateCalendarMonths() {
        val zone = ZoneId.systemDefault()
        val today = LocalDate.now(zone)
        fun stamp(day: LocalDate) = day.atStartOfDay(zone).toInstant().toEpochMilli()
        val year = today.year - 1
        val active = Chat("quick-servers-active", "Waiting for review", stamp(today), "waiting", queued = true)
        val recent = listOf(
            Chat("quick-servers-recent", "Recent change", stamp(today), "idle", project = "Notes"),
            Chat("later", "Second project", stamp(LocalDate.of(year, 8, 1)), "idle", project = "Mobile"),
            Chat("earlier", "First project", stamp(LocalDate.of(year, 7, 1)), "idle", project = "Web", projectId = "web-project")
        )
        val state = ScreenState(catalogCurrent = true, catalog = ChatPage(1, listOf(active), recent,
            revision = "light", observedAt = stamp(today), activityCoverage = "complete"))
        var opened: String? = null
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val config = Configuration(base.resources.configuration).apply { setLocale(Locale.US) }
        val resources = base.createConfigurationContext(config).resources
        compose.setFixtureContent {
            CompositionLocalProvider(LocalResources provides resources, LocalConfiguration provides config) {
                ChatTheme("light") {
                    androidx.compose.material3.Surface { ChatList(state, { opened = it }, {}, {}) }
                }
            }
        }
        compose.onNodeWithTag("chat-${active.id}").assertTextContains(active.title)
            .assert(SemanticsMatcher.expectValue(SemanticsProperties.StateDescription, "Needs attention, Queued"))
        compose.onNodeWithText("Today").assertIsDisplayed()
        compose.onNodeWithTag("chat-list").performScrollToNode(hasText("July $year"))
        toggle("July $year")
        compose.onNodeWithTag("chat-earlier").assertDoesNotExist()
        compose.onNodeWithTag("chat-list").performScrollToNode(hasText("August $year"))
        compose.onNodeWithTag("chat-later").assertIsDisplayed()
        compose.onNodeWithTag("chat-list").performScrollToNode(hasTestTag("chat-search"))
        compose.onNodeWithTag("chat-search").performTextReplacement("web")
        compose.onNodeWithTag("chat-later").assertDoesNotExist()
        click("chat-earlier")
        assertEquals("earlier", opened)
    }

    private fun line(row: String, text: String, ellipsized: Boolean = false): androidx.compose.ui.geometry.Rect {
        val node = compose.onNode(hasText(text) and hasAnyAncestor(hasTestTag(row)), useUnmergedTree = true)
        val layouts = mutableListOf<TextLayoutResult>()
        node.assertIsDisplayed().performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
        assertEquals(1, layouts.single().lineCount)
        if (ellipsized) assertTrue(layouts.single().isLineEllipsized(0))
        return node.fetchSemanticsNode().boundsInRoot
    }

    private fun click(tag: String) = compose.onNodeWithTag(tag).assertIsDisplayed().assertIsEnabled().performClick()
    private fun toggle(label: String) = compose.onNodeWithText(label).assertIsDisplayed().assertIsEnabled().performClick()
    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle(500)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
}
