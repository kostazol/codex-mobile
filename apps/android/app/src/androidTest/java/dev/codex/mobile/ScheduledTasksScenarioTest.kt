package dev.codex.mobile

import android.content.ContextWrapper
import android.content.res.Configuration
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.Locale
import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ScheduledTasksScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private class Pc(
        val key: String, val label: String, val writable: Boolean = true,
        empty: Boolean = false, val supported: Boolean = true
    ) {
        private val reference = ComposerReferenceApi()
        val origin = "https://$key.example.invalid"
        private val session = reference.session.copy(serverId = "$key-server", accountEpoch = "$key-account",
            deviceId = "$key-device", accessToken = "$key-access", refreshToken = "$key-refresh",
            capabilities = reference.session.capabilities.copy(scheduledTasks = supported))
        val requests = CopyOnWriteArrayList<ScheduledTaskRequest>()
        val cursors = CopyOnWriteArrayList<String?>()
        private val now = System.currentTimeMillis()
        private val conversation = Chat("notes", "Сверить изменения в заметках", now - 60_000, "idle", project = "notes")
        val draft = "Черновик · $label"
        val saved = SavedState(serverUrl = origin, serverName = label, session = session,
            selectedId = conversation.id, selectedChatSummary = conversation,
            drafts = mapOf(conversation.id to draft, "older" to "Прошлый запуск · $label"))
        var task = ScheduledTask("daily", "Утренняя проверка сборки", "cron", "ACTIVE",
            "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR;BYHOUR=9;BYMINUTE=0", "r0",
            nextRunAt = now + 86_400_000, runCount = 3, canEdit = writable, canRun = writable)
        private var prompt = "Проверь ночную сборку Android. Напиши, что изменилось и какие проверки требуют внимания."
        private var exists = !empty
        private val current = Chat("today", "Проверка сборки за сегодня", now, if (writable) "waiting" else "idle",
            project = "mobile", automationId = task.id, automationName = task.name)
        private val previous = current.copy(id = "previous", title = "Сборка за вчера", updatedAt = now - 86_400_000, phase = "idle")
        private val older = previous.copy(id = "older", title = "Выпуск для тестирования", updatedAt = now - 172_800_000)
        val group get() = "scheduled-group-$origin-daily"
        val child get() = "quick-chat-$origin-today"
        private val seedRuns = !empty && supported
        val api = object : MobileApi by reference {
            override suspend fun identity(token: String): Identity {
                assertEquals(session.accessToken, token)
                return Identity(1, session.serverId, session.accountEpoch, session.capabilities)
            }

            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                assertEquals(session.accessToken, token)
                val priority = listOf(current).filter { seedRuns && writable }
                val recent = listOf(conversation) + if (seedRuns) listOf(current, previous) else emptyList()
                return Reply(ChatPage(1, priority, recent.sortedByDescending { it.updatedAt },
                    revision = "page-$key", observedAt = now, activityCoverage = "complete"))
            }

            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                assertEquals(session.accessToken, token)
                return Reply(HistoryPage(1, id, emptyList(), revision = "history-$key-$id", observedAt = now))
            }

            override suspend fun scheduledTasks(token: String): ScheduledTaskList {
                assertEquals(session.accessToken, token)
                assertTrue(supported)
                val tasks = when {
                    !exists -> emptyList()
                    !seedRuns -> listOf(task)
                    else -> listOf(task,
                        task.copy(id = "inbox", name = "Разобрать новые обращения", rrule = "FREQ=HOURLY;INTERVAL=2"),
                        task.copy(id = "weekly", name = "Подготовить отчёт за неделю", status = "PAUSED",
                            rrule = "FREQ=WEEKLY;BYDAY=FR;BYHOUR=17;BYMINUTE=30"))
                }
                return ScheduledTaskList(tasks, "Asia/Krasnoyarsk", canCreate = writable)
            }

            override suspend fun scheduledTask(token: String, id: String, cursor: String?): ScheduledTaskDetailPage {
                assertEquals(session.accessToken, token)
                assertEquals(task.id, id)
                cursors.add(cursor)
                val runs = when {
                    !seedRuns -> emptyList()
                    cursor == null -> listOf(current, previous)
                    else -> { assertEquals("older-$key", cursor); listOf(older) }
                }
                return ScheduledTaskDetailPage(task, prompt, runs.map { ScheduledRun(it,
                    if (it.phase == "waiting") "IN_REVIEW" else "COMPLETED", it.updatedAt) },
                    "Asia/Krasnoyarsk", if (seedRuns && cursor == null) "older-$key" else null)
            }

            override suspend fun changeScheduledTask(token: String, request: ScheduledTaskRequest): CreateThreadResult {
                assertEquals(session.accessToken, token)
                assertTrue(writable)
                assertEquals(task.id.takeIf { exists }, request.taskId)
                assertEquals(task.revision.takeIf { exists }, request.revision)
                requests.add(request)
                if (request.action == "run") return CreateThreadResult(request.operationId, "accepted", "create",
                    current.copy(id = "manual", phase = "running", automationName = task.name))
                val status = when (request.action) {
                    "pause" -> "PAUSED"
                    "resume" -> "ACTIVE"
                    "create" -> checkNotNull(request.status)
                    "update" -> task.status
                    else -> error("Unexpected action")
                }
                exists = true
                prompt = request.prompt ?: prompt
                task = task.copy(name = request.name ?: task.name, rrule = request.rrule ?: task.rrule,
                    status = status, revision = "r${requests.size}")
                return CreateThreadResult(request.operationId, "accepted", "settings")
            }
        }
    }

    @Test fun scheduledTasksStayOnTheirPcAndOpenTheExactRun() {
        val work = Pc("work", "Студия")
        val home = Pc("home", "Дом", writable = false)
        val legacy = Pc("old", "Архив", supported = false)
        scenario(work, home, legacy) { controller ->
            click("chat-switcher")
            waitFor(work.group)
            waitFor(home.group)
            compose.onNodeWithTag(work.group).assertTextContains(work.label)
            compose.onNodeWithTag(home.group).assertTextContains(home.label)
            compose.onNodeWithTag(work.child).assertDoesNotExist()
            capture("scheduled-groups.png")
            click(work.group)
            compose.onNodeWithTag(work.child).assertIsDisplayed()
            compose.onNodeWithTag(home.child).assertDoesNotExist()
            capture("scheduled-expanded.png")
            click("scheduled-details-${work.origin}-daily")
            waitFor("task-run")
            capture("scheduled-detail.png")
            click("task-back")
            waitFor(work.child)
            click("quick-scheduled-tasks")
            waitFor("scheduled-create")
            capture("scheduled-tasks.png")
            chooseServer(legacy)
            waitFor("scheduled-list-error")
            compose.onNodeWithTag("scheduled-create").assertDoesNotExist()
            chooseServer(home)
            waitFor("scheduled-task-daily")
            compose.onNodeWithTag("scheduled-create").assertDoesNotExist()
            click("scheduled-task-daily")
            waitFor("task-runs")
            compose.onNodeWithTag("task-run").assertDoesNotExist()
            compose.onNodeWithTag("task-pause").assertDoesNotExist()
            compose.onNodeWithTag("task-edit").assertDoesNotExist()
            compose.onNodeWithTag("task-runs").performScrollToNode(hasTestTag("task-runs-more"))
            click("task-runs-more")
            compose.waitUntil(5000) { home.cursors.size == 2 }
            compose.onNodeWithTag("task-runs").performScrollToNode(hasTestTag("task-chat-older"))
            assertEquals(listOf(null, "older-home"), home.cursors.toList())
            assertEquals(work.origin, controller.state.value.serverUrl)
            assertEquals(work.draft, controller.state.value.draft)
            click("task-chat-older")
            compose.waitUntil(5000) { controller.state.value.history?.revision == "history-home-older" }
            assertEquals(home.origin, controller.state.value.serverUrl)
            assertEquals("older", controller.state.value.selectedId)
            assertEquals("Прошлый запуск · Дом", controller.state.value.draft)
            assertTrue(work.requests.isEmpty() && home.requests.isEmpty() && legacy.requests.isEmpty())
        }
    }

    @Test fun singlePcOffersCreationAndEditsOnlyWhenSupported() {
        val pc = Pc("single", "Студия", empty = true)
        scenario(pc) { controller ->
            click("chat-switcher")
            click("quick-scheduled-tasks")
            click("scheduled-create")
            compose.onNodeWithTag("task-save").assertIsNotEnabled()
            compose.onNodeWithTag("task-name").performTextReplacement("Проверить сборку")
            compose.onNodeWithTag("task-prompt").performTextReplacement("Проверь ночную сборку и подготовь краткую сводку.")
            capture("scheduled-create.png")
            click("task-save")
            click("task-cancel")
            assertTrue(pc.requests.isEmpty())
            confirm("task-save")
            click("scheduled-task-daily")
            click("task-edit")
            compose.onNodeWithTag("task-save").assertIsNotEnabled()
            compose.onNodeWithTag("task-name").performTextReplacement("Проверить сборку Android")
            confirm("task-save")
            confirm("task-pause")
            confirm("task-resume")
            waitFor("task-pause")
            assertEquals(pc.draft, controller.state.value.draft)
            confirm("task-run")
            compose.waitUntil(5000) { controller.state.value.history?.revision == "history-single-manual" }
            assertEquals("manual", controller.state.value.selectedId)
            assertEquals(listOf("create", "update", "pause", "resume", "run"), pc.requests.map { it.action })
            assertEquals(5, pc.requests.map { it.operationId }.distinct().size)
            assertEquals("Проверить сборку Android", pc.task.name)
            assertEquals("ACTIVE", pc.task.status)
            assertEquals(pc.requests.first().rrule, pc.requests[1].rrule)
        }
    }

    private fun scenario(first: Pc, vararg others: Pc, exercise: (MobileController) -> Unit) = runBlocking<Unit> {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val config = Configuration(base.resources.configuration).apply { setLocale(Locale.forLanguageTag("ru-RU")) }
        val resources = base.createConfigurationContext(config).resources
        val disk = EncryptedStore(object : ContextWrapper(base) {
            override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "scheduled-${first.key}").apply { mkdirs() }
        })
        disk.save(first.saved.copy(inactiveServers = others.map { it.saved }))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val peers = (listOf(first) + others).associateBy { it.origin }
        val controller = MobileController({ peers.getValue(it).api }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                CompositionLocalProvider(LocalResources provides resources, LocalConfiguration provides config) {
                    val state by controller.state.collectAsState()
                    ChatTheme(if (others.isEmpty()) "light" else "dark") { MobileScreen(state, controller) }
                }
            }
            compose.waitUntil(5000) { controller.state.value.history?.revision == "history-${first.key}-notes" }
            compose.onNodeWithContentDescription(resources.getString(R.string.ui_back_chats))
                .assertIsDisplayed().assertIsEnabled().performClick()
            click("drawer-scheduled-tasks")
            waitFor("scheduled-create")
            click("scheduled-back")
            compose.closeOverview(resources)
            compose.onNodeWithTag("draft-input").assertTextEquals(first.draft)
            assertEquals(first.origin, controller.state.value.serverUrl)
            assertTrue(first.requests.isEmpty())
            exercise(controller)
        } finally {
            compose.runOnIdle { controller.background() }
            scope.coroutineContext.job.cancelAndJoin()
        }
    }

    private fun chooseServer(pc: Pc) {
        val tag = "scheduled-${pc.origin}"
        compose.onNodeWithTag("scheduled-servers").performScrollToNode(hasTestTag(tag))
        click(tag)
        compose.onNodeWithTag(tag).assertIsSelected()
    }

    private fun waitFor(tag: String) = compose.waitUntil(5000) {
        compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty()
    }

    private fun click(tag: String) {
        waitFor(tag)
        compose.onNodeWithTag(tag).assertIsDisplayed().assertIsEnabled().performClick()
    }

    private fun confirm(tag: String) {
        click(tag)
        click("task-confirm")
    }

    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle(500)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
}
