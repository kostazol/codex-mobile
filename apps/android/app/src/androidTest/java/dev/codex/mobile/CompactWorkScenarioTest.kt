package dev.codex.mobile

import android.content.res.Configuration
import androidx.compose.runtime.CompositionLocalProvider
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

class CompactWorkScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private class Desktop(reference: ComposerReferenceApi = ComposerReferenceApi()) : MobileApi by reference {
        val session = reference.session.copy(capabilities = reference.session.capabilities.copy(timeline = true))
        val chat = Chat("dates", "Проверить даты в календаре", 1000, "running", project = "calendar-web")
        val reads = CopyOnWriteArrayList<String>()
        val first = HistoryGroup("a".repeat(64), "work:turn:edit", "actions", 2, categories = listOf("files", "commands"))
        val second = HistoryGroup("b".repeat(64), "work:turn:check", "actions", 1, categories = listOf("commands"))
        val third = HistoryGroup("c".repeat(64), "work:turn:build", "actions", 1, categories = listOf("commands"))
        val browser = HistoryGroup("d".repeat(64), "work:turn:open", "actions", 10, categories = listOf("tools"),
            running = true, actionKind = "computerUse", actionTitle = "Переключаю месяц в браузере")

        init { reference.canStop = true }

        private fun message(id: String, text: String, role: String = "assistant") =
            TimelineEvent(id, "message", message = Message(id, role, text))
        private fun group(value: HistoryGroup) = TimelineEvent(value.id, "group", group = value)
        private fun agent(id: String, name: String, event: String) = TimelineEvent(id, "subagent", participant = ActivityParticipant(
            SubagentSummary(name, chat.id, name, phase = if (event == "completed") "idle" else "running", updatedAt = 1000), id, event))
        private fun page(id: String) = if (id == chat.id) TimelinePage(1, id, "turn", listOf(
            message("request", "Проверь, как календарь показывает начало месяца.", "user"),
            message("plan", "Сверю даты с эталоном и проверю вёрстку на телефоне."),
            group(first), agent("calendar", "Calendar", "updated"), group(second),
            agent("ended", "Reference", "completed"), agent("resumed", "Reference", "updated"), group(third),
            message("progress", "Нашёл сдвиг на один день. Поправил расчёт и проверяю переход между месяцами."),
            group(browser)
        ), revision = "outline", observedAt = 1000, grouped = true)
        else TimelinePage(1, id, "child", listOf(message("answer", "Первый день месяца совпадает с эталоном.")),
            revision = "child-$id", observedAt = 1000, grouped = true)

        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, listOf(chat), emptyList(),
            revision = "catalog", observedAt = 1000, activityCoverage = "observed"))
        override suspend fun activity(token: String, id: String, revision: String?) = Reply(ActivityPage(
            1, id, page(id).turnId, if (id == chat.id) "running" else "idle", emptyList(),
            revision = "activity-$id", observedAt = 1000, goalKnown = true))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id,
            listOf(Turn(page(id).turnId, if (id == chat.id) "inProgress" else "completed", messages = emptyList(), outline = page(id))),
            revision = "history-$id", observedAt = 1000))
        override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?) = Reply(page(id))
        override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
            reads.add(groupId)
            assertEquals(second.id, groupId)
            val item = ActivityItem("check", "tool", "Terminal", "npm test", "completed")
            return Reply(TimelinePage(1, id, turnId, listOf(TimelineEvent(item.id, "activity", activity = item)),
                revision = groupId, observedAt = 1000, grouped = true, groupId = groupId))
        }
    }

    @Test fun oneRowOpensTheOriginalStepsAndBothAgentsWithoutEagerReads() = runBlocking<Unit> {
        val api = Desktop()
        val store = object : PrivateStore {
            var saved = SavedState(serverUrl = "https://calendar.example.invalid", session = api.session,
                selectedId = api.chat.id, selectedChatSummary = api.chat)
            override suspend fun load() = saved
            override suspend fun save(value: SavedState) { saved = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            val base = InstrumentationRegistry.getInstrumentation().targetContext
            val config = Configuration(base.resources.configuration).apply { setLocale(Locale.forLanguageTag("ru-RU")); fontScale = 1.15f }
            val resources = base.createConfigurationContext(config).resources
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                CompositionLocalProvider(LocalResources provides resources, LocalConfiguration provides config,
                    LocalDensity provides Density(LocalDensity.current.density, config.fontScale)) {
                    ChatTheme("dark") { MobileScreen(state, controller) }
                }
            }
            compose.openRetainedChat()
            compose.waitUntil(5000) {
                val state = controller.state.value
                state.history != null && state.timelines["turn"]?.current == true && state.activityCurrent && state.composer != null
            }
            val key = "work:turn:compact:edit"
            val list = compose.onNodeWithTag("history-list")
            val summary = compose.onNodeWithTag(key)
            summary.assertIsDisplayed().assertTextContains("Правки, команды и агенты")
            compose.onNodeWithTag("compact-agent-Calendar", useUnmergedTree = true).assertIsDisplayed()
            compose.onNodeWithTag("compact-agent-Reference", useUnmergedTree = true).assertIsDisplayed()
            compose.onNodeWithTag(api.browser.key).assertIsDisplayed().assertTextContains(api.browser.actionTitle!!)
            compose.onNodeWithTag("history-message-progress").assertIsDisplayed()
            compose.onNodeWithTag("timeline-subagent-calendar").assertDoesNotExist()
            compose.onNodeWithTag(api.second.key).assertDoesNotExist()
            assertTrue(api.reads.isEmpty())
            capture("history-compact.png")

            val before = summary.fetchSemanticsNode().boundsInRoot.top
            summary.assertIsEnabled().performClick()
            summary.assertIsDisplayed()
            assertEquals(before, summary.fetchSemanticsNode().boundsInRoot.top, 4f)
            val rows = conversationRows(controller.state.value, setOf(key))
            val events = rows.map { it.key }
            assertEquals(listOf(api.first.key, "event:turn:calendar", api.second.key, "event:turn:ended",
                "event:turn:resumed", api.third.key), events.drop(events.indexOf(key) + 1).take(6))
            list.performScrollToIndex(rows.asReversed().indexOfFirst { it.key == api.third.key })
            compose.onNodeWithTag("timeline-subagent-ended").assertIsDisplayed()
            compose.onNodeWithTag("timeline-subagent-resumed").assertIsDisplayed()
            assertTrue(api.reads.isEmpty())
            capture("history-expanded.png")

            for ((event, target) in listOf("calendar" to "Calendar", "resumed" to "Reference")) {
                val tag = "timeline-subagent-$event"
                list.performScrollToNode(hasTestTag(tag))
                val row = compose.onNodeWithTag(tag).assertIsDisplayed().assertIsEnabled()
                val anchor = row.fetchSemanticsNode().boundsInRoot.top
                row.performClick()
                compose.waitUntil(5000) { controller.state.value.let { it.selectedId == target && it.history?.threadId == target } }
                compose.onNodeWithTag("chat-switcher").assertTextContains(target, substring = true)
                compose.onNodeWithTag("subagent-back").assertIsDisplayed().assertIsEnabled().performClick()
                compose.waitUntil(5000) { controller.state.value.let { it.selectedId == api.chat.id && it.timelines["turn"]?.current == true } }
                assertEquals(anchor, row.assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top, 4f)
            }
            assertTrue(api.reads.isEmpty())
            list.performScrollToNode(hasTestTag(api.second.key))
            compose.onNodeWithTag(api.second.key).assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.historyGroups[api.second.id]?.current == true }
            list.performScrollToNode(hasTestTag("activity-item-check"))
            compose.onNodeWithTag("activity-item-check").assertIsDisplayed().assertTextContains("npm test")
            list.performScrollToNode(hasTestTag(key))
            summary.assertIsDisplayed().assertIsEnabled().performClick()
            compose.onNodeWithTag("activity-item-check").assertDoesNotExist()
            assertEquals(listOf(api.second.id), api.reads.toList())
        } catch (failure: Throwable) {
            runCatching { capture("history-compact-failure.png") }
            throw failure
        } finally {
            compose.runOnIdle { controller.background() }
            scope.coroutineContext.job.cancelAndJoin()
        }
    }

    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle(500)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
}
