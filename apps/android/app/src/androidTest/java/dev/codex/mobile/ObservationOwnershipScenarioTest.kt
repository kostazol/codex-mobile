package dev.codex.mobile

import android.content.ContextWrapper
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ObservationOwnershipScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val capabilities = Capabilities(composer = true, commands = true, activity = true, activityDetails = true, subagents = true)
    private val session = Session(1, "observation-server", "observation-host", capabilities, "observation-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
    private inner class Api : MobileApi by ComposerReferenceApi() {
        val holdOld = AtomicBoolean(false)
        val release = CompletableDeferred<Unit>()
        val entered = ConcurrentHashMap.newKeySet<String>()
        val jobs = ConcurrentHashMap<String, Job>()
        private suspend fun hold(kind: String, id: String) {
            jobs["$kind-$id"] = currentCoroutineContext().job
            if (id == "observation-old" && holdOld.get()) {
                entered += kind
                withContext(NonCancellable) { release.await() }
                if (kind == "activity") throw ApiFailure(401, "Synthetic old revocation", code = "device_revoked")
            }
        }
        override suspend fun pair(secret: String, operationId: String) = session
        override suspend fun refresh(token: String, operationId: String) = session
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("observation-old", "Old synthetic work", 1, "running"), Chat("observation-new", "New synthetic work", 1, "running")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id,
            listOf(Turn("$id-turn", "running", messages = listOf(Message("source", "user", "Synthetic work"), Message("comment", "assistant", "Synthetic progress")))),
            revision = "history-$id", observedAt = 1000))
        override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
            hold("activity", id)
            return Reply(ActivityPage(1, id, "$id-turn", "running", listOf(ActivityItem("command", "tool", "Terminal", "Synthetic command", "completed")), revision = "activity-$id", observedAt = 1000))
        }
        override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
            hold("detail", id)
            return Reply(ActivityDetail(1, id, turnId, itemId, "tool", "Terminal", "completed", command = "echo synthetic", output = "Current synthetic output", available = true, revision = "detail-$id", observedAt = 1000))
        }
        override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> {
            hold("agents", id)
            return Reply(SubagentPage(1, id, agents = listOf(SubagentSummary("$id-child", id, "Synthetic child", phase = "running", updatedAt = 1000)), revision = "agents-$id", observedAt = 1000))
        }
    }
    private suspend fun store(): EncryptedStore {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) { override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "observation-owner").apply { mkdirs() } }
        return EncryptedStore(isolated).also { it.save(SavedState(serverUrl = "https://observation.example.invalid", session = session, selectedId = "observation-old", drafts = mapOf("observation-old" to "Old work draft", "observation-new" to "New independent draft"))) }
    }
    private fun failure(controller: MobileController) {
        val instrumentation = InstrumentationRegistry.getInstrumentation(); val state = controller.state.value
        val directory = instrumentation.targetContext.getExternalFilesDir(null)
        File(directory, "observation-owner-failure.txt").writeText("paired=${state.session != null}\nactivityBusy=${state.activityBusy}\nactivityCurrent=${state.activityCurrent}\ndetailBusy=${state.activityDetailBusy}\nagentBusy=${state.subagentsBusy}\nchild=${state.isSubagent}\n")
        UiDevice.getInstance(instrumentation).takeScreenshot(File(directory, "observation-owner-failure.png"))
    }
    @Test fun retiredProgressDetailsAndAgentsCannotReplaceTheNewChatAndItsParentReturn() = runBlocking {
        val api = Api(); val disk = store(); val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent { val state by controller.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, controller) } }
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.activityCurrent && api.jobs["activity-observation-old"]?.isCompleted == true }
            api.holdOld.set(true)
            compose.runOnIdle { controller.refreshActivity(); controller.openActivityDetail("observation-old-turn", "command"); controller.openSubagents() }
            compose.waitUntil(5000) { api.entered.size == 3 }
            val oldJobs = listOf("activity", "detail", "agents").map { api.jobs.getValue("$it-observation-old") }
            compose.runOnIdle { controller.select("observation-new") }
            compose.waitUntil(5000) { controller.state.value.activity?.threadId == "observation-new" && controller.state.value.activityCurrent && controller.state.value.history?.threadId == "observation-new" }
            compose.onNodeWithTag("header-overflow").assertIsEnabled().performClick()
            compose.onNodeWithTag("subagents-open").assertIsEnabled().performClick()
            compose.runOnIdle { controller.openActivityDetail("observation-new-turn", "command") }
            compose.waitUntil(5000) { controller.state.value.subagents?.threadId == "observation-new" && controller.state.value.activityDetail?.threadId == "observation-new" && controller.state.value.activityDetailCurrent }
            api.release.complete(Unit); compose.waitUntil(5000) { oldJobs.all { it.isCompleted } }
            assertNotNull(controller.state.value.session); assertEquals("observation-new", controller.state.value.activity?.threadId)
            assertEquals("observation-new", controller.state.value.activityDetail?.threadId); assertEquals("observation-new-child", controller.state.value.subagents?.agents?.single()?.id)
            compose.onNodeWithTag("subagent-observation-new-child").assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.isSubagent && controller.state.value.history?.threadId == "observation-new-child" }
            compose.onNodeWithTag("subagent-read-only").assertIsDisplayed()
            compose.onNodeWithTag("subagent-back").assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.selectedId == "observation-new" && !controller.state.value.isSubagent }
            compose.onNodeWithTag("draft-input").assertTextEquals("New independent draft")
            assertEquals(session, disk.load().session); assertNull(controller.state.value.parentChat)
        } catch (error: Throwable) { runCatching { failure(controller) }; throw error }
        finally { api.release.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
}
