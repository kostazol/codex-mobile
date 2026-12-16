package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.Serializable
import org.junit.Assert.*
import org.junit.Test

private fun goalSession() = Session(1, "server", "account", Capabilities(), "device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
@Serializable private data class CSharpGoalWireCase(val route: String, val page: GoalPage)
private class GoalStore(var value: SavedState = SavedState(serverUrl = "https://example.com", session = goalSession(), selectedId = "one", drafts = mapOf("one" to "Keep my message"))) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}
private class GoalApi : MobileApi {
    var capabilities = Capabilities()
    var queueOnly = false
    var page = GoalPage("one", "v1", ThreadGoal("Synthetic objective", status = "paused"), listOf("resume", "remove", "edit"))
    var activityGoal: ThreadGoal? = null
    val writes = mutableListOf<GoalMutation>()
    var beforeWrite: suspend () -> Unit = {}
    var beforeRead: suspend () -> Unit = {}
    override suspend fun goal(token: String, id: String): GoalPage { val result = page.copy(threadId = id); beforeRead(); return result }
    override suspend fun mutateGoal(token: String, id: String, body: GoalMutation): CommandResult {
        writes += body; beforeWrite()
        page = page.copy(revision = "v${writes.size + 1}", goal = if (body.action == "remove") null else if (body.action == "create") ThreadGoal(body.objective!!, status = "active") else page.goal?.copy(objective = body.objective ?: page.goal!!.objective, status = if (body.action == "pause") "paused" else "active"), canCreate = body.action == "remove")
        return CommandResult(body.operationId, "accepted", "settings")
    }
    override suspend fun pair(secret: String, operationId: String) = goalSession()
    override suspend fun refresh(token: String, operationId: String) = goalSession()
    override suspend fun identity(token: String) = Identity(1, "server", "account", capabilities)
    override suspend fun composer(token: String, id: String) = ComposerOptions(canSend = true, queueOnly = queueOnly)
    override suspend fun activity(token: String, id: String, revision: String?) = Reply(ActivityPage(1, id,
        phase = "idle", items = emptyList(), revision = activityGoal?.status ?: "absent", observedAt = 1,
        goalKnown = true, goal = activityGoal))
    override suspend fun transcribe(token: String, operationId: String, wav: ByteArray) = DictationResult(operationId, "Spoken goal")
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), emptyList(), revision = "chats", observedAt = 1, activityCoverage = "observed"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1))
    override suspend fun logout(token: String) {}
}

@OptIn(ExperimentalCoroutinesApi::class)
class GoalStateTest {
    @Test fun freshGoalPermissionsRestoreControlsBeforeTheComposerRefreshes() = runTest {
        val goal = ThreadGoal("Synthetic objective", status = "paused")
        val api = GoalApi().apply {
            queueOnly = true
            capabilities = Capabilities(composer = true)
            page = GoalPage("one", "desktop", goal, unavailableReason = "Manage goals in Desktop.")
        }
        val store = GoalStore().apply { value = value.copy(session = goalSession().copy(capabilities = api.capabilities)) }
        val controller = MobileController({ api }, store, backgroundScope)
        runCurrent()
        controller.foreground(); runCurrent()
        controller.openGoal(); runCurrent()
        assertTrue(controller.state.value.composer?.queueOnly == true)
        controller.beginGoalComposer(edit = true)
        controller.mutateGoal("resume")
        runCurrent()
        assertNull(controller.state.value.goalEditor)
        assertTrue(api.writes.isEmpty())

        api.page = GoalPage("one", "released", goal, listOf("resume", "edit", "remove"))
        controller.refreshGoal(); runCurrent()
        assertTrue(controller.state.value.composer?.queueOnly == true)
        controller.beginGoalComposer(edit = true); runCurrent()
        assertEquals(goal.objective, controller.state.value.goalEditor?.text)
        controller.draft("Updated objective")
        api.page = api.page.copy(revision = "changed")
        controller.refreshGoal(); runCurrent()
        assertFalse(controller.state.value.goalComposerCanSubmit)
        controller.reviewGoalComposer()
        assertTrue(controller.state.value.goalComposerCanSubmit)
        controller.submitGoalComposer(); runCurrent()
        assertEquals(listOf("edit"), api.writes.map { it.action })
        assertEquals("changed", api.writes.single().expectedRevision)
        assertEquals("Keep my message", controller.state.value.draft)
        controller.mutateGoal("remove"); runCurrent()
        assertEquals(listOf("edit", "remove"), api.writes.map { it.action })
        controller.beginGoalComposer(); runCurrent()
        controller.draft("Next objective")
        controller.submitGoalComposer(); runCurrent()
        assertEquals(listOf("edit", "remove", "create"), api.writes.map { it.action })
    }

    @Test fun observedOwnerChangeRetiresAnInFlightGoalPageBeforeItCanGrantWrites() = runTest {
        val goal = ThreadGoal("Synthetic objective", status = "paused")
        val api = GoalApi().apply {
            capabilities = Capabilities(composer = true)
            page = GoalPage("one", "writable", goal, listOf("resume", "edit"))
        }
        val store = GoalStore().apply { value = value.copy(session = goalSession().copy(capabilities = api.capabilities)) }
        val controller = MobileController({ api }, store, backgroundScope)
        runCurrent()
        controller.foreground(); runCurrent()
        controller.openGoal(); runCurrent()
        assertEquals(listOf("resume", "edit"), controller.state.value.goalPage?.actions)

        val oldRead = CompletableDeferred<Unit>()
        var reads = 0
        api.beforeRead = { if (++reads == 1) oldRead.await() }
        controller.refreshGoal(); runCurrent()
        api.queueOnly = true
        api.page = GoalPage("one", "desktop", goal, unavailableReason = "Manage goals in Desktop.")
        controller.refreshComposer(); runCurrent()
        assertTrue(controller.state.value.composer?.queueOnly == true)
        oldRead.complete(Unit); runCurrent()
        assertEquals(2, reads)
        assertEquals("desktop", controller.state.value.goalPage?.revision)
        controller.mutateGoal("resume"); runCurrent()
        assertTrue(api.writes.isEmpty())
    }
    @Test fun productionCSharpGoalPagesKeepAllActionsAndDesktopGuidanceThroughNativeState() = runTest {
        val resource = requireNotNull(javaClass.classLoader!!.getResourceAsStream("csharp-goals.json"))
        val rows = resource.bufferedReader().use { WireJson.decodeFromString<List<CSharpGoalWireCase>>(it.readText()) }
        assertEquals(26, rows.size)
        for (row in rows) {
            val page = row.page.copy(threadId = "one")
            val actions = page.actions + if (page.canCreate) listOf("create") else emptyList()
            for (action in actions.ifEmpty { listOf("resume") }) {
                val api = GoalApi().apply { this.page = page }
                val attachment = Attachment("retained-file", "notes.txt", "text/plain", 5, Long.MAX_VALUE)
                val store = GoalStore().apply { value = value.copy(attachments = mapOf("one" to listOf(attachment))) }
                val c = MobileController({ api }, store, backgroundScope)
                runCurrent(); c.openGoal(); runCurrent()
                assertEquals(page, c.state.value.goalPage); assertTrue(c.state.value.goalVisible)
                if (row.route == "desktop") {
                    assertTrue(page.actions.isEmpty()); assertFalse(page.canCreate); assertNotNull(page.unavailableReason)
                    c.beginGoalComposer(edit = true); runCurrent(); assertNull(c.state.value.goalEditor)
                    c.mutateGoal("resume"); runCurrent(); assertTrue(api.writes.isEmpty())
                } else if (actions.isNotEmpty()) {
                    if (action == "edit") {
                        c.beginGoalComposer(edit = true); runCurrent(); assertEquals(page.goal!!.objective, c.state.value.goalEditor!!.text)
                        c.cancelGoalComposer(); runCurrent()
                    }
                    val objective = if (action in listOf("edit", "create")) "Revised synthetic goal" else null
                    c.mutateGoal(action, objective, page.revision); runCurrent()
                    assertEquals(action, api.writes.single().action); assertEquals(objective, api.writes.single().objective)
                }
                assertEquals("Keep my message", c.state.value.draft)
                assertEquals(listOf(attachment), store.value.attachments["one"])
                assertTrue(store.value.pendingCommands.isEmpty()); assertTrue(store.value.pendingQueueMutations.isEmpty())
            }
        }
    }
    @Test fun recordedGoalSendUsesTheGoalOperationAndKeepsTheMessageDraft() = runTest {
        val api = GoalApi().apply { capabilities = Capabilities(dictation = true) }
        val store = GoalStore().apply { value = value.copy(session = goalSession().copy(capabilities = api.capabilities)) }
        val capture = object : PcmCapture {
            override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording { onProgress(500, .3f); return PcmRecording.memory(ByteArray(16000)) }
            override fun finish() {}
            override fun cancel() {}
        }
        val c = MobileController({ api }, store, backgroundScope, captureFactory = { capture })
        runCurrent(); c.foreground(); runCurrent(); c.refreshGoal(); runCurrent(); c.beginGoalComposer(edit = true); runCurrent()
        c.startMainDictation(); runCurrent(); assertEquals("recorded", c.state.value.recordedDictation!!.phase)
        c.sendRecordedDictation(); runCurrent()
        assertEquals("edit", api.writes.single().action)
        assertEquals("Synthetic objective Spoken goal", api.writes.single().objective)
        assertNull(c.state.value.goalEditor); assertNull(c.state.value.recordedDictation)
        assertEquals("Keep my message", c.state.value.draft)
    }
    @Test fun goalReadFinishingAfterBackgroundRefreshesInsteadOfLeavingTheEditorBusy() = runTest {
        val api = GoalApi(); val c = MobileController({ api }, GoalStore(), backgroundScope)
        runCurrent(); c.foreground(); runCurrent()
        val gate = CompletableDeferred<Unit>(); var reads = 0
        api.beforeRead = { reads++; gate.await() }
        c.beginGoalComposer(); runCurrent(); assertTrue(c.state.value.goalBusy)
        c.background(); runCurrent(); assertFalse(c.state.value.goalBusy)
        c.foreground(); runCurrent(); gate.complete(Unit); runCurrent()
        assertEquals(2, reads); assertFalse(c.state.value.goalBusy); assertNotNull(c.state.value.goalPage)
        assertNotNull(c.state.value.goalEditor!!.expectedRevision)
    }
    @Test fun composerGoalRequiresReplacementConsentAndPreservesTheMessageDraftAndFiles() = runTest {
        val api = GoalApi(); val attachment = Attachment("saved-file", "notes.txt", "text/plain", 5, Long.MAX_VALUE)
        val store = GoalStore().apply { value = value.copy(attachments = mapOf("one" to listOf(attachment)), composerSelections = mapOf("one" to ComposerSelection("synthetic-model", "low", pluginIds = listOf("synthetic-plugin")))) }
        val c = MobileController({ api }, store, backgroundScope)
        runCurrent(); c.beginGoalComposer(); runCurrent()
        assertEquals("Keep my message", c.state.value.goalEditor!!.text)
        c.draft("Replacement objective"); runCurrent(); c.send(); runCurrent()
        assertTrue(c.state.value.goalReplacementVisible); assertTrue(api.writes.isEmpty())
        c.dismissGoalReplacement(); runCurrent(); assertEquals("Replacement objective", c.state.value.goalEditor!!.text)
        c.submitGoalComposer(replaceConfirmed = true); runCurrent()
        assertEquals("edit", api.writes.single().action); assertEquals("Replacement objective", api.writes.single().objective)
        assertNull(c.state.value.goalEditor); assertTrue(store.value.goalDrafts.isEmpty())
        assertEquals("Keep my message", c.state.value.draft)
        assertEquals(listOf(attachment), store.value.attachments["one"])
        assertEquals(listOf("synthetic-plugin"), c.state.value.selectedPluginIds)
    }

    @Test fun plusGoalPreservesALongMultibyteDraftUntilItFitsTheGoalLimit() = runTest {
        val text = "я".repeat(9000)
        val api = GoalApi().apply { page = GoalPage("one", "empty", canCreate = true) }
        val store = GoalStore().apply { value = value.copy(drafts = mapOf("one" to text)) }
        val controller = MobileController({ api }, store, backgroundScope)
        runCurrent(); controller.beginGoalComposer(); runCurrent()
        assertEquals(text, controller.state.value.goalEditor?.text)
        controller.send(); runCurrent()
        assertTrue(api.writes.isEmpty())
        advanceTimeBy(121); runCurrent()
        assertEquals(text, privateStateForWrite(store.value, 1).goalDrafts["one"]?.text)

        val shorter = text.take(8000)
        controller.draft(shorter); controller.send(); runCurrent()
        assertEquals(shorter, api.writes.single().objective)
        assertEquals(text, controller.state.value.draft)
    }

    @Test fun observedGoalCompletionInvalidatesAnOlderInFlightGoalRead() = runTest {
        val active = ThreadGoal("Synthetic objective", status = "active")
        val api = GoalApi().apply {
            capabilities = Capabilities(activity = true)
            activityGoal = active
            page = GoalPage("one", "active", active, listOf("pause"))
        }
        val store = GoalStore().apply { value = value.copy(session = goalSession().copy(capabilities = api.capabilities)) }
        val controller = MobileController({ api }, store, backgroundScope)
        runCurrent(); controller.foreground(); runCurrent()
        val staleRead = CompletableDeferred<Unit>()
        val currentRead = CompletableDeferred<Unit>()
        var reads = 0
        api.beforeRead = {
            when (++reads) {
                1 -> staleRead.await()
                2 -> currentRead.await()
                else -> Unit
            }
        }
        controller.refreshGoal(); runCurrent()
        assertEquals(1, reads)

        val complete = active.copy(status = "complete")
        api.activityGoal = complete
        api.page = GoalPage("one", "complete", complete)
        controller.refreshActivity(); runCurrent()
        assertEquals(complete, controller.state.value.goalUi().visibleGoal())
        assertNull(controller.state.value.goalPage)

        staleRead.complete(Unit); runCurrent()
        assertEquals(2, reads)
        assertNull(controller.state.value.goalPage)
        assertEquals(complete, controller.state.value.goalUi().visibleGoal())
        currentRead.complete(Unit); runCurrent()
        assertEquals(complete, controller.state.value.goalPage?.goal)
        assertEquals(emptyList<String>(), controller.state.value.goalPage?.actions)
        assertFalse(controller.state.value.goalBusy)

        api.page = GoalPage("one", "removed", canCreate = true)
        controller.refreshGoal(); runCurrent()
        assertEquals(complete, controller.state.value.activity?.goal)
        assertFalse(controller.state.value.goalUi().hasGoalTray())
    }

    @Test fun preDispatchGoalCapabilityRefusalPreservesDraftAndExposesItsReason() = runTest {
        val api = GoalApi().apply {
            page = GoalPage("one", "empty", canCreate = true)
            beforeWrite = { throw ApiFailure(409, "Goal tools are disabled in this chat.", code = "goal_tools_disabled") }
        }
        val store = GoalStore()
        val controller = MobileController({ api }, store, backgroundScope)
        runCurrent(); controller.beginGoalComposer(); runCurrent(); controller.send(); runCurrent()
        assertEquals("goal_tools_disabled", controller.state.value.goalUi().goalErrorCode)
        assertEquals("Keep my message", controller.state.value.goalEditor?.text)
        assertEquals("Keep my message", controller.state.value.draft)
        assertTrue(store.value.pendingGoals.isEmpty())
    }
    @Test fun goalComposerSurvivesRestartAndRequiresReviewOfAChangedGoal() = runTest {
        val api = GoalApi(); val store = GoalStore(); val c = MobileController({ api }, store, backgroundScope)
        runCurrent(); c.refreshGoal(); runCurrent(); c.beginGoalComposer(edit = true); runCurrent()
        assertEquals("Synthetic objective", c.state.value.goalEditor!!.text)
        c.draft("Keep this goal edit"); advanceTimeBy(121); runCurrent()
        val restored = MobileController({ api }, store, backgroundScope); runCurrent()
        assertEquals("Keep this goal edit", restored.state.value.goalEditor!!.text)
        assertFalse(restored.state.value.goalComposerCanSubmit)
        api.page = api.page.copy(revision = "changed-on-desktop", goal = api.page.goal!!.copy(objective = "Newer objective"))
        restored.refreshGoal(); runCurrent(); restored.send(); runCurrent()
        assertTrue(api.writes.isEmpty()); assertEquals("v1", restored.state.value.goalEditor!!.expectedRevision)
        restored.reviewGoalComposer(); runCurrent(); restored.send(); runCurrent()
        assertEquals("changed-on-desktop", api.writes.single().expectedRevision)
        assertEquals("Keep this goal edit", api.writes.single().objective)
        assertNull(restored.state.value.goalEditor); assertEquals("Keep my message", restored.state.value.draft)
    }
    @Test fun goalComposerCancellationAndLateDictationCannotAlterTheIndependentDraft() = runTest {
        val api = GoalApi(); val store = GoalStore(); val c = MobileController({ api }, store, backgroundScope)
        runCurrent(); c.beginGoalComposer(); runCurrent()
        c.dictating(true); c.appendDictation("Dictated goal"); runCurrent()
        assertEquals("Keep my message Dictated goal", c.state.value.goalEditor!!.text)
        assertEquals("Keep my message", c.state.value.draft)
        c.dictating(true); c.cancelGoalComposer(); runCurrent(); c.appendDictation("Late recording"); runCurrent()
        assertNull(c.state.value.goalEditor); assertEquals("Keep my message", c.state.value.draft)
        assertTrue(api.writes.isEmpty())
        assertTrue(store.value.goalDrafts.isEmpty())
    }
    @Test fun uncertainGoalCanLeaveComposerWithoutLosingItsReceiptOrRetainedObjective() = runTest {
        val api = GoalApi(); val store = GoalStore(); val c = MobileController({ api }, store, backgroundScope)
        runCurrent(); c.refreshGoal(); runCurrent(); c.beginGoalComposer(edit = true); runCurrent()
        c.draft("Uncertain objective"); runCurrent()
        api.beforeWrite = { throw ApiFailure(504, "Unknown goal outcome", code = "command_outcome_unknown") }
        c.send(); runCurrent(); val pending = store.value.pendingGoals.getValue("one")
        c.cancelGoalComposer(); runCurrent(); advanceTimeBy(121); runCurrent()
        assertNull(c.state.value.goalEditor); assertTrue(c.state.value.goalPending)
        assertEquals(pending, store.value.pendingGoals["one"])
        assertEquals("Uncertain objective", store.value.goalDrafts["one"]!!.text)
        assertFalse(store.value.goalDrafts["one"]!!.active)
        val restored = MobileController({ api }, store, backgroundScope); runCurrent()
        assertNull(restored.state.value.goalEditor); assertTrue(restored.state.value.goalPending)
        assertEquals("Keep my message", restored.state.value.draft)
    }
    @Test fun productionEmptyGoalCreatesOncePreservesDraftAndRejectsConcurrentReplacement() = runTest {
        val resource = requireNotNull(javaClass.classLoader!!.getResourceAsStream("goal-compatibility.json"))
        val pages = resource.bufferedReader().use { WireJson.decodeFromString<Map<String, GoalPage>>(it.readText()) }
        val api = GoalApi(); val store = GoalStore(); val c = MobileController({ api }, store, backgroundScope)
        api.page = pages.getValue("desktopEmpty").copy(threadId = "one")
        runCurrent(); c.openGoal(); runCurrent()
        assertTrue(c.state.value.goalVisible)
        c.mutateGoal("create", "New synthetic objective", c.state.value.goalPage!!.revision); runCurrent()
        assertTrue(api.writes.isEmpty())
        api.page = pages.getValue("empty").copy(threadId = "one"); c.refreshGoal(); runCurrent()
        val emptyRevision = c.state.value.goalPage!!.revision
        api.page = pages.getValue("create").copy(threadId = "one"); c.refreshGoal(); runCurrent()
        c.mutateGoal("create", "Must not replace existing goal", emptyRevision); runCurrent()
        assertTrue(api.writes.isEmpty()); assertNotNull(c.state.value.goalError)
        api.page = pages.getValue("empty").copy(threadId = "one"); c.refreshGoal(); runCurrent()
        val gate = CompletableDeferred<Unit>()
        api.beforeWrite = { assertEquals(api.writes.last(), store.value.pendingGoals["one"]); gate.await() }
        c.mutateGoal("create", "  New synthetic objective  ", emptyRevision); runCurrent()
        c.mutateGoal("create", "Duplicate", emptyRevision); runCurrent()
        assertEquals(1, api.writes.size); gate.complete(Unit); runCurrent()
        assertEquals("New synthetic objective", c.state.value.goalPage!!.goal!!.objective)
        assertEquals("Keep my message", c.state.value.draft); assertTrue(store.value.pendingGoals.isEmpty())
        c.select("two"); runCurrent(); assertFalse(c.state.value.goalVisible)
    }
    @Test fun staleEditorPreservesDraftAndCannotOverwriteUpdatedGoalOrSendChatMessage() = runTest {
        val api = GoalApi(); val store = GoalStore(); val c = MobileController({ api }, store, backgroundScope)
        runCurrent(); c.refreshGoal(); runCurrent()
        api.page = api.page.copy(revision = "changed-on-pc")
        c.refreshGoal(); runCurrent()
        c.mutateGoal("edit", "My changed goal", "v1"); runCurrent()
        assertTrue(api.writes.isEmpty()); assertTrue(c.state.value.goalError!!.contains("draft is preserved"))
        c.mutateGoal("edit", "My changed goal", "changed-on-pc"); runCurrent()
        assertEquals("My changed goal", api.writes.single().objective)
        assertEquals("Keep my message", c.state.value.draft)
        assertTrue(store.value.pendingGoals.isEmpty())
    }
    @Test fun uncertainOperationSurvivesRestartAndExplicitRetryUsesSameIdWithoutAutomaticResend() = runTest {
        val api = GoalApi(); val store = GoalStore(); val c = MobileController({ api }, store, backgroundScope)
        runCurrent(); c.refreshGoal(); runCurrent()
        api.beforeWrite = { throw ApiFailure(504, "Unknown outcome", code = "command_outcome_unknown") }
        c.mutateGoal("remove"); runCurrent()
        val pending = store.value.pendingGoals["one"]!!
        assertTrue(c.state.value.goalPending)
        c.mutateGoal("resume"); runCurrent(); assertEquals(1, api.writes.size)
        val restored = MobileController({ api }, store, backgroundScope); runCurrent()
        assertTrue(restored.state.value.goalPending); assertEquals(1, api.writes.size)
        restored.retryGoal(); runCurrent()
        assertEquals(listOf(pending.operationId, pending.operationId), api.writes.map { it.operationId })
        restored.reviewedGoal(); runCurrent(); assertTrue(restored.state.value.goalPending)
        api.page = api.page.copy(goal = null, actions = emptyList())
        restored.refreshGoal(); runCurrent(); restored.reviewedGoal(); advanceTimeBy(121); runCurrent()
        assertFalse(restored.state.value.goalPending); assertTrue(store.value.pendingGoals.isEmpty())
    }
    @Test fun delayedGoalResponseNeverOverwritesAnotherChatAndUnavailableActionsNeverWrite() = runTest {
        val api = GoalApi(); val c = MobileController({ api }, GoalStore(), backgroundScope)
        runCurrent(); val gate = CompletableDeferred<Unit>(); api.beforeRead = { gate.await() }
        c.refreshGoal(); runCurrent(); c.select("two"); runCurrent(); gate.complete(Unit); runCurrent()
        assertEquals("two", c.state.value.selectedId); assertNull(c.state.value.goalPage)
        api.page = api.page.copy(actions = emptyList(), unavailableReason = "Unsupported")
        c.refreshGoal(); runCurrent(); c.mutateGoal("remove"); runCurrent()
        assertTrue(api.writes.isEmpty())
    }
    @Test fun operationIdIsDurablySavedBeforeDispatchAndDoubleTapDoesNotDispatchTwice() = runTest {
        val api = GoalApi(); val store = GoalStore(); val c = MobileController({ api }, store, backgroundScope)
        runCurrent(); c.refreshGoal(); runCurrent(); val gate = CompletableDeferred<Unit>()
        api.beforeWrite = { assertEquals(api.writes.last(), store.value.pendingGoals["one"]); gate.await() }
        c.mutateGoal("resume"); runCurrent(); c.mutateGoal("remove"); runCurrent()
        assertEquals(1, api.writes.size); gate.complete(Unit); runCurrent()
        assertFalse(c.state.value.goalPending); assertEquals("active", c.state.value.goalPage!!.goal!!.status)
    }

    @Test fun retiredGoalWriteCannotSettleTheNextOwnersSameChatOperation() = runTest {
        val oldGate = CompletableDeferred<Unit>()
        val newGate = CompletableDeferred<Unit>()
        val old = GoalApi().apply { beforeWrite = { withContext(NonCancellable) { oldGate.await() } } }
        val fresh = GoalApi().apply { beforeWrite = { newGate.await() } }
        var api = old
        val storage = PrivateStateRepository(GoalStore(), { 1 })
        val sessions = object : AuthorizedSession {
            override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T) = block(api, "synthetic")
        }
        var view = GoalView()
        val owner = GoalCoordinator(sessions, storage, backgroundScope,
            context = { GoalContext("one", 0, true, false, false, false) },
            canSubmit = { false }, persistLatest = storage::persist, scheduleSave = {},
            resetDictation = {}, activityChanged = {}, changed = { view = it })
        try {
            owner.refreshGoal(); runCurrent(); owner.mutateGoal("resume"); runCurrent()
            assertEquals(1, old.writes.size)
            owner.clear(null)
            storage.value = SavedState()
            api = fresh
            owner.select("one"); owner.refreshGoal(); runCurrent(); owner.mutateGoal("remove"); runCurrent()
            assertEquals(1, fresh.writes.size)
            oldGate.complete(Unit); runCurrent()
            assertEquals(fresh.writes.single(), storage.pendingGoal("one"))
            assertTrue(view.goalBusy)
            assertTrue(view.goalPending)
            newGate.complete(Unit); runCurrent()
            assertNull(storage.pendingGoal("one"))
            assertFalse(view.goalBusy)
            assertFalse(view.goalPending)
        } finally {
            oldGate.complete(Unit)
            newGate.complete(Unit)
            owner.clear(null)
        }
    }
}
