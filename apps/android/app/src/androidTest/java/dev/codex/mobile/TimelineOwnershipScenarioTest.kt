package dev.codex.mobile

import android.content.ContextWrapper
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Mounted production screen/controller, real Keystore and controlled read owners. */
class TimelineOwnershipScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val capabilities = Capabilities(timeline = true, composer = true, commands = true)
    private val session = Session(1, "history-server", "history-host", capabilities, "history-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
    private inner class Api(private val holdOldGroups: Boolean) : MobileApi by ComposerReferenceApi() {
        val revoked = AtomicBoolean(false)
        val release = CompletableDeferred<Unit>(); val oldEntered = CompletableDeferred<Unit>()
        val oldJobs = mutableListOf<Job>(); val newReads = AtomicInteger()
        fun group(id: String, index: Int) = HistoryGroup((if (index == 0) "a" else "b").repeat(64), "work:$id-turn:command-$index", "actions", 1, categories = listOf("commands"))
        fun outline(id: String) = TimelinePage(1, id, "$id-turn", listOf(
            TimelineEvent("$id-request", "message", message = Message("$id-request", "user", "Current $id request")),
            TimelineEvent(group(id, 0).id, "group", group = group(id, 0)), TimelineEvent(group(id, 1).id, "group", group = group(id, 1)),
            TimelineEvent("$id-final", "message", message = Message("$id-final", "assistant", "Current $id result"))), revision = "outline-$id", observedAt = 1000, grouped = true)
        override suspend fun pair(secret: String, operationId: String) = session
        override suspend fun refresh(token: String, operationId: String) = session
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("old", "Old synthetic history", 1, "idle"), Chat("new", "New synthetic history", 1, "idle")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, listOf(Turn("$id-turn", "completed", messages = emptyList(), outline = outline(id))), revision = "history-$id", observedAt = 1000))
        override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
            if (revoked.get()) throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked")
            return Reply(outline(id))
        }
        override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
            if (id == "old" && holdOldGroups) {
                oldJobs += currentCoroutineContext().job
                if (oldJobs.size == 2) oldEntered.complete(Unit)
                withContext(NonCancellable) { release.await() }
            } else if (id == "new") newReads.incrementAndGet()
            return Reply(TimelinePage(1, id, turnId, listOf(TimelineEvent("$id-command", "activity", activity = ActivityItem("$id-command", "tool", "Terminal", "Synthetic command", "completed"))), revision = "body-$id", observedAt = 1000, grouped = true, groupId = groupId))
        }
    }
    private suspend fun store(name: String): EncryptedStore {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) { override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "timeline-owner-$name").apply { mkdirs() } }
        return EncryptedStore(isolated).also { it.save(SavedState(serverUrl = "https://history.example.invalid", session = session, selectedId = "old", drafts = mapOf("old" to "Independent old draft", "new" to "Independent new draft"))) }
    }
    private fun show(controller: MobileController) = compose.setFixtureContent {
        val state by controller.state.collectAsState()
        ChatTheme("dark") { MobileScreen(state, controller) }
    }
    private fun failure(name: String, controller: MobileController) {
        val instrumentation = InstrumentationRegistry.getInstrumentation(); val state = controller.state.value
        val directory = instrumentation.targetContext.getExternalFilesDir(null)
        File(directory, "timeline-owner-$name-failure.txt").writeText("ready=${state.ready}\npaired=${state.session != null}\nhistoryBusy=${state.historyBusy}\nwindows=${state.timelines.size}\ngroups=${state.historyGroups.size}\n")
        UiDevice.getInstance(instrumentation).takeScreenshot(File(directory, "timeline-owner-$name-failure.png"))
    }

    @Test fun currentReadRevocationClearsTheMountedChatAndEncryptedCredentials() = runBlocking {
        val api = Api(false); val disk = store("revoke"); val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }; show(controller)
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.timelines["old-turn"]?.page != null }
            api.revoked.set(true); compose.runOnIdle { controller.refreshTimeline("old-turn") }
            compose.waitUntil(5000) { controller.state.value.session == null }
            compose.onNodeWithTag("pair-mode-link").assertIsDisplayed()
            assertNull(disk.load().session); assertTrue(disk.load().drafts.isEmpty()); assertTrue(controller.state.value.timelines.isEmpty())
        } catch (error: Throwable) { runCatching { failure("revoke", controller) }; throw error }
        finally { compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }

    @Test fun oldNonCancellableGroupsCannotBlockOrReplaceTheNewChatWindow() = runBlocking {
        val api = Api(true); val disk = store("admission"); val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }; show(controller)
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.timelines["old-turn"]?.page != null }
            compose.runOnIdle { controller.loadHistoryGroup("old-turn", api.group("old", 0)); controller.loadHistoryGroup("old-turn", api.group("old", 1)) }
            compose.waitUntil(5000) { api.oldEntered.isCompleted }
            compose.runOnIdle { controller.select("new") }
            compose.waitUntil(5000) { controller.state.value.history?.threadId == "new" && controller.state.value.timelines["new-turn"]?.page != null }
            assertEquals("Closed new groups must not be fetched", 0, api.newReads.get())
            compose.runOnIdle { controller.loadHistoryGroup("new-turn", api.group("new", 0)) }
            compose.waitUntil(5000) { controller.state.value.historyGroups[api.group("new", 0).id]?.page?.threadId == "new" }
            assertEquals(1, api.newReads.get()); assertFalse(api.oldJobs.all { it.isCompleted })
            api.release.complete(Unit); compose.waitUntil(5000) { api.oldJobs.all { it.isCompleted } }
            assertEquals("new", controller.state.value.historyGroups[api.group("new", 0).id]?.page?.threadId)
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent new draft")
            compose.onNodeWithText("Current new result").assertIsDisplayed()
            assertEquals(session, disk.load().session)
        } catch (error: Throwable) { runCatching { failure("admission", controller) }; throw error }
        finally { api.release.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
}
