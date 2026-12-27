package dev.codex.mobile

import android.content.res.Configuration
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.Locale
import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Production controller and lazy history windows with a synthetic Desktop projection. */
class HistoryDesktopActivityScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private lateinit var controller: MobileController

    private class Desktop(private val live: Boolean, reference: ComposerReferenceApi = ComposerReferenceApi()) : MobileApi by reference {
        val session = reference.session.copy(capabilities = reference.session.capabilities.copy(timeline = true))
        val chat = Chat("notes", "Поиск заметок", 1000, if (live) "running" else "idle", project = "notes-web")
        val reads = CopyOnWriteArrayList<String>()
        val commands = HistoryGroup("a".repeat(64), if (live) "work:turn:edit" else "work:turn:test", "actions", 2, categories = listOf("files", "commands"))
        val computer = HistoryGroup("b".repeat(64), "work:turn:open", "actions", 2, categories = listOf("tools"),
            running = true, actionKind = "computerUse", actionTitle = "Проверяю поиск в браузере")
        val previous = HistoryGroup("c".repeat(64), "previous:turn:result", "work", 10)

        init { reference.canStop = live }

        private fun group(value: HistoryGroup) = TimelineEvent(value.id, "group", group = value)
        private fun message(id: String, text: String, role: String = "assistant") =
            TimelineEvent(id, "message", message = Message(id, role, text))
        private fun agent(id: String, name: String) = TimelineEvent(id, "subagent", participant = ActivityParticipant(
            SubagentSummary("child-$id", chat.id, name, phase = if (live) "running" else "idle", updatedAt = 1000),
            id, if (live) "started" else "completed"))
        private fun action(id: String, kind: String, title: String? = null, status: String = "completed") =
            TimelineEvent(id, "activity", activity = ActivityItem(id, "tool", when (kind) {
                "computerUse" -> "cua_repl / js"
                "github" -> "github / get_pull_request"
                else -> "Context compaction"
            }, "", status, groupable = kind != "contextCompaction", actionKind = kind, actionTitle = title))

        private val request = message("request", "Проверь поиск заметок на телефоне.", "user")
        private val compact = action("compact", "contextCompaction")
        private val work = listOf(
            message("plan", "Проверю, как поиск работает без сети."),
            agent("search", "Поиск"), agent("layout", "Вёрстка"),
            group(commands), compact,
            message("progress", "При смене вкладки пропадал запрос. Исправил и проверяю ещё раз.")
        )
        private val outline = page(if (live) listOf(request) + work + group(computer) else listOf(
            request, group(previous), compact.copy(foldedBy = previous.id), message("result",
                "Поиск теперь сохраняет запрос при смене вкладки.\n\nПроверил в браузере без сети. Список заметок и фильтр остались на месте.")
        ))

        private fun page(events: List<TimelineEvent>, groupId: String? = null) =
            TimelinePage(1, chat.id, "turn", events, revision = groupId ?: "outline", observedAt = 1000, grouped = true, groupId = groupId)

        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1,
            listOf(chat).filter { live }, listOf(chat).filterNot { live }, revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
        override suspend fun activity(token: String, id: String, revision: String?) = Reply(ActivityPage(
            1, id, "turn", chat.phase, emptyList(), revision = "activity", observedAt = 1000,
            progress = if (live) ActivityProgress("progress", "Проверка работы без сети") else null, goalKnown = true))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id,
            listOf(Turn("turn", if (live) "inProgress" else "completed", messages = emptyList(), outline = outline)),
            revision = "history", observedAt = 1000))
        override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?) = Reply(outline)
        override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
            assertEquals(chat.id, id)
            assertEquals("turn", turnId)
            assertNull(cursor)
            reads.add(groupId)
            val events = when (groupId) {
                computer.id -> listOf(action("open", "computerUse", "Открыл страницу заметок"),
                    action("change", "computerUse", computer.actionTitle, "running"))
                commands.id -> listOf(
                    TimelineEvent("edit", "activity", activity = ActivityItem("edit", "tool", "File changes", "SearchBar.tsx", "completed")),
                    TimelineEvent("test", "activity", activity = ActivityItem("test", "tool", "Terminal", "npm test", "completed")))
                previous.id -> work + listOf(action("open", "computerUse", "Проверил поиск без сети"),
                    message("filter", "Теперь проверю фильтр."), action("change", "computerUse"), action("review", "github"))
                else -> error("Unexpected history group")
            }
            return Reply(page(events, groupId))
        }
    }

    @Test fun runningDesktopWorkRevealsOnlyTheRequestedSteps() = withChat(live = true) { api ->
        val list = compose.onNodeWithTag("history-list")
        compose.onNodeWithTag("timeline-subagent-group-search").assertIsDisplayed()
            .assertTextContains("Поиск", substring = true).assertTextContains("Вёрстка", substring = true)
        compose.onNodeWithTag(api.commands.key).assertIsDisplayed().assertHasClickAction().assertTextContains("Правки файлов и команды")
        checkCompaction()
        val computer = compose.onNodeWithTag(api.computer.key)
        computer.assertIsDisplayed().assertTextContains("Проверяю поиск в браузере", substring = true)
        compose.onNodeWithTag("activity-item-open").assertDoesNotExist()
        assertTrue(api.reads.isEmpty())
        capture("history-running.png")

        computer.assertIsEnabled().performClick()
        waitForBody(api.computer)
        list.performScrollToIndex(0)
        compose.onNodeWithTag("activity-item-open").assertIsDisplayed().assertTextContains("Открыл страницу заметок", substring = true)
        compose.onNodeWithTag("activity-item-change").assertIsDisplayed().assertTextContains("Проверяю поиск в браузере", substring = true)
        compose.onNodeWithText("cua_repl", substring = true).assertDoesNotExist()
        compose.onNodeWithTag("activity-item-test").assertDoesNotExist()
        assertEquals(listOf(api.computer.id), api.reads.toList())
        computer.assertTextContains("Управление компьютером")
        compose.onAllNodesWithText("Проверяю поиск в браузере").assertCountEquals(1)
        capture("history-steps.png")

        computer.assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("activity-item-open").assertDoesNotExist()
        computer.assertIsDisplayed().assertIsEnabled().performClick()
        waitForBody(api.computer)
        list.performScrollToIndex(0)
        compose.onNodeWithTag("activity-item-open").assertIsDisplayed()
        assertEquals("The prior response is reusable", listOf(api.computer.id), api.reads.toList())
    }

    @Test fun completedDesktopWorkPreservesItsSummaryAndNamedActions() = withChat(live = false) { api ->
        val list = compose.onNodeWithTag("history-list")
        val summary = compose.onNodeWithTag(api.previous.key)
        val answer = compose.onNodeWithTag("history-message-result")
        answer.assertIsDisplayed()
        summary.assertIsDisplayed().assertIsEnabled()
        checkCompaction()
        assertTrue(api.reads.isEmpty())
        capture("history-summary.png")

        summary.performClick()
        waitForBody(api.previous)
        val expanded = conversationRows(controller.state.value, setOf(api.previous.key))
        assertEquals(1, expanded.count { it.event?.id == "compact" })
        assertEquals(api.previous.id, expanded.single { it.event?.id == "compact" }.sourceGroupId)
        list.performScrollToNode(hasTestTag("timeline-compaction-compact"))
        checkCompaction()
        list.performScrollToIndex(0)
        answer.assertIsDisplayed()
        compose.onNodeWithTag("activity-item-review").assertIsDisplayed().assertTextContains("GitHub", substring = true)
        compose.onNodeWithTag("activity-item-change").assertIsDisplayed().assertTextContains("Управление компьютером", substring = true)
        compose.onNodeWithTag("activity-item-open").assertIsDisplayed().assertTextContains("Проверил поиск без сети", substring = true)
        compose.onNodeWithText("cua_repl", substring = true).assertDoesNotExist()
        capture("history-completed.png")

        // A visible node can still be under the floating header. Anchor the
        // complete row in the reverse list and tap away from the latest button.
        val commandIndex = expanded.asReversed().indexOfFirst { it.key == api.commands.key }
        assertTrue(commandIndex >= 0)
        list.performScrollToIndex(commandIndex)
        val commands = compose.onNodeWithTag(api.commands.key)
        val bounds = commands.fetchSemanticsNode().boundsInRoot
        assertTrue(bounds.top >= compose.onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot.bottom)
        assertTrue(bounds.bottom <= compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot.top)
        assertEquals(listOf(api.previous.id), api.reads.toList())
        commands.assertIsDisplayed().assertIsEnabled().performTouchInput { click(center.copy(x = width * .25f)) }
        waitForBody(api.commands)
        list.performScrollToNode(hasTestTag("activity-item-test"))
        compose.onNodeWithTag("activity-item-test").assertIsDisplayed().assertTextContains("npm test", substring = true)
        assertEquals(listOf(api.previous.id, api.commands.id), api.reads.toList())
    }

    @Test fun onlyCurrentActiveCompactionClaimsToBeRunning() {
        val fixture = ComposerReferenceFixture()
        try {
            showRussian {
                Column(Modifier.safeDrawingPadding()) {
                    @Composable fun row(id: String, status: String, active: Boolean, current: Boolean) {
                        val item = ActivityItem(id, "tool", "Context compaction", "", status, actionKind = "contextCompaction")
                        val event = TimelineEvent(id, "activity", activity = item)
                        val turn = Turn(id, if (active) "inProgress" else "completed", messages = emptyList())
                        val page = TimelinePage(1, "notes", id, listOf(event), revision = id, observedAt = 1000, grouped = true)
                        val state = ScreenState(selectedId = "notes", timelines = mapOf(id to TimelineWindow(page, page, current = current)))
                        ConversationTimelineRow(ConversationRow(id, turn, event, serverProjected = true), state, fixture.controller)
                    }
                    row("live", "running", active = true, current = true)
                    row("saved", "running", active = true, current = false)
                    row("past", "running", active = false, current = true)
                    row("unknown", "unknown", active = true, current = true)
                }
            }
            compose.onNodeWithTag("timeline-compaction-live").assertHasNoClickAction().assertTextContains("Сжимаю контекст")
            for (id in listOf("saved", "past", "unknown")) {
                compose.onNodeWithTag("timeline-compaction-$id").assertHasNoClickAction().assertTextContains("Сжатие контекста")
            }
        } finally { fixture.close() }
    }

    @Test fun russianHistoryAndStatusDistinguishObservedSettingsFromTheDraft() {
        val turns = listOf(
            Turn("old", "completed", messages = listOf(Message("answer", "assistant", "Готово.")),
                settings = TurnSettings("a", "low", "default")),
            Turn("live", "inProgress", messages = listOf(Message("request", "user", "Проверь ещё раз.")),
                settings = TurnSettings("b", "xhigh", "default"))
        )
        val state = ScreenState(selectedId = "notes", selectedModel = "a", selectedEffort = "low",
            composer = ComposerOptions(models = listOf(ComposerModel("a", "Луна"), ComposerModel("b", "Астра")),
                speed = ComposerSpeed(known = true, selectedTier = "priority")),
            history = HistoryPage(1, "notes", turns, revision = "history", observedAt = 1000),
            timelines = turns.associate { turn ->
                val message = turn.messages.single()
                val page = TimelinePage(1, "notes", turn.id, listOf(TimelineEvent(message.id, "message", message = message)),
                    revision = turn.id, observedAt = 1000, grouped = true)
                turn.id to TimelineWindow(page, page, current = true)
            },
            speedChanges = listOf(ChatSpeedChange("speed", "live", "default", "priority", "request")))
        val details = mutableStateOf(false)
        val status = mutableStateOf(state.sessionStatusUi())
        val actions = object : SessionStatusUiActions {
            override fun closeSessionStatus() { details.value = false }
            override fun refreshSessionStatus() {}
        }
        val fixture = ComposerReferenceFixture()
        try {
            showRussian {
                Column(Modifier.safeDrawingPadding()) {
                    conversationRows(state).forEach { ConversationTimelineRow(it, state, fixture.controller) }
                    SessionStatusMenuItem(state.sessionStatusUi()) { details.value = true }
                }
                if (details.value) SessionStatusSheet(status.value, actions)
            }
            fun bounds(tag: String) = compose.onNodeWithTag(tag).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val divider = bounds("turn-settings:live")
            val request = bounds("timeline-event-request")
            assertTrue(bounds("timeline-event-answer").bottom <= divider.top && divider.bottom <= request.top)
            assertTrue(request.bottom <= bounds("speed-change:live:speed").top)
            compose.onNodeWithTag("turn-settings:live").assertHasNoClickAction()
            compose.onNodeWithTag("speed-change:live:speed").assertHasNoClickAction()
            compose.onNodeWithText("Луна → Астра").assertIsDisplayed()
            compose.onNodeWithText("Низкий → Очень высокий").assertIsDisplayed()
            compose.onNodeWithText("Обычная → Быстрая").assertIsDisplayed()
            compose.onNodeWithTag("session-status-open").assertIsEnabled().performClick()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("status-model").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithText("Сейчас отвечает").assertIsDisplayed()
            compose.onNodeWithTag("status-model").assertIsDisplayed().assertTextEquals("Астра")
            compose.onNodeWithTag("status-effort").assertIsDisplayed().assertTextEquals("Очень высокий")
            compose.onNodeWithTag("status-reply-speed").assertIsDisplayed().assertTextEquals("Обычная")
            compose.onNodeWithTag("status-speed").assertIsDisplayed().assertTextEquals("Быстрая")
            compose.onNodeWithTag("status-last-known-speed").assertDoesNotExist()
            compose.runOnIdle {
                status.value = state.copy(composer = state.composer?.copy(speed = ComposerSpeed(
                    lastKnownTier = "priority", desktopWritable = true))).sessionStatusUi()
            }
            compose.onNodeWithTag("status-reply-speed").assertTextEquals("Обычная")
            compose.onNodeWithTag("status-speed").assertTextEquals("Нет данных")
            compose.onNodeWithTag("status-last-known-speed").assertIsDisplayed().assertTextEquals("Быстрая")
            compose.onNodeWithText("Последняя для модели").assertIsDisplayed()
        } finally { fixture.close() }
    }

    private fun checkCompaction() {
        compose.onNodeWithTag("timeline-compaction-compact").assertIsDisplayed().assertHasNoClickAction()
        compose.onNodeWithText("Контекст сжат").assertIsDisplayed()
        compose.onNodeWithTag("activity-item-compact").assertDoesNotExist()
    }

    private fun waitForBody(group: HistoryGroup) {
        compose.waitUntil(5000) { controller.state.value.historyGroups[group.id]?.current == true }
        compose.waitForIdle()
    }

    private fun withChat(live: Boolean, check: (Desktop) -> Unit) = runBlocking<Unit> {
        val api = Desktop(live)
        val store = object : PrivateStore {
            var saved = SavedState(serverUrl = "https://notes.example.invalid", session = api.session,
                selectedId = api.chat.id, selectedChatSummary = api.chat)
            override suspend fun load() = saved
            override suspend fun save(value: SavedState) { saved = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        controller = MobileController({ api }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            showRussian {
                val state by controller.state.collectAsState()
                MobileScreen(state, controller)
            }
            compose.openRetainedChat()
            compose.waitUntil(5000) {
                val state = controller.state.value
                state.history != null && state.timelines["turn"]?.current == true && state.activityCurrent && state.composer != null
            }
            check(api)
        } catch (failure: Throwable) {
            runCatching { capture("history-desktop-failure.png") }
            throw failure
        } finally {
            compose.runOnIdle { controller.background() }
            scope.coroutineContext.job.cancelAndJoin()
        }
    }

    private fun showRussian(content: @Composable () -> Unit) {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val config = Configuration(base.resources.configuration).apply { setLocale(Locale.forLanguageTag("ru-RU")); fontScale = 1.15f }
        val resources = base.createConfigurationContext(config).resources
        compose.setFixtureContent {
            CompositionLocalProvider(LocalResources provides resources, LocalConfiguration provides config,
                LocalDensity provides Density(LocalDensity.current.density, config.fontScale)) {
                ChatTheme("dark", content)
            }
        }
    }

    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle(500)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
}
