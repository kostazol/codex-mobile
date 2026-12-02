package dev.codex.mobile

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class EditorUiPortsTest {
    @Test fun composedEditorKeepsQueuedTextOriginalSettingsAndMainDraftSeparate() = runTest {
        val api = WriteBoundaryApi(writeSession("owner"))
        val c = MobileController({ api }, WriteBoundaryStore(SavedState(serverUrl = "https://owner.example.invalid", session = api.session, selectedId = "shared-chat")), backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent()
            val actions = c.composerUiActions
            actions.draft("Independent main draft"); actions.queueActions.beginQueueEdit("queued-row"); runCurrent()
            actions.queueActions.queueEditText("Edited queued text")
            val ui = c.state.value.composerUi()
            assertEquals("Independent main draft", ui.draft); assertEquals("Edited queued text", ui.queueUi.queueEdit?.text)
            assertSame(ui.settings.queueEdit, ui.queueUi.queueEdit); assertSame(ui.goal, ui.queueUi.goal)
            assertEquals("model-a", ui.settings.queueEdit?.item?.message?.model)
            assertSame(c.state.value.queue, ui.queueUi.queue); assertTrue(ui.queueUi.queueEditCanSave)
            val recording = RecordedDictationState(DictationTarget("shared-chat"), "recording")
            assertTrue(c.state.value.copy(recordedDictation = recording).composerUi().settings.recording)
            actions.composerError("Synthetic recoverable display error"); assertNotNull(c.state.value.composerUi().settings.composerError)
            actions.composerError(null); assertNull(c.state.value.composerUi().settings.composerError)
            actions.queueActions.cancelQueueEdit(); runCurrent()
            assertEquals("Independent main draft", c.state.value.draft); assertNull(c.state.value.composerUi().queueUi.queueEdit)
            assertTrue(api.sends.isEmpty()); assertTrue(api.changes.isEmpty())
        } finally { c.background(); runCurrent() }
    }

    @Test fun goalPortKeepsCreateEditAndExplicitControlsOutOfTheMessageQueue() = runTest {
        var page = GoalPage("shared-chat", "revision-1", canCreate = true)
        val writes = mutableListOf<GoalMutation>()
        val api = object : WriteBoundaryApi(writeSession("owner")) {
            override suspend fun goal(token: String, id: String) = page.copy(threadId = id)
            override suspend fun mutateGoal(token: String, id: String, body: GoalMutation): CommandResult {
                writes += body
                val goal = when (body.action) {
                    "create" -> ThreadGoal(body.objective!!, status = "active")
                    "remove" -> null
                    else -> page.goal!!.copy(objective = body.objective ?: page.goal!!.objective,
                        status = when (body.action) { "pause" -> "paused"; "resume" -> "active"; else -> page.goal!!.status })
                }
                page = GoalPage(id, "revision-${writes.size + 1}", goal, if (goal == null) emptyList() else listOf("edit", "pause", "resume", "remove"), canCreate = goal == null)
                return CommandResult(body.operationId, "accepted", "settings")
            }
        }
        val c = MobileController({ api }, WriteBoundaryStore(SavedState(serverUrl = "https://owner.example.invalid", session = api.session, selectedId = "shared-chat")), backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.composerUiActions.draft("Keep the ordinary message")
            val actions = c.composerUiActions.goalActions
            actions.beginGoalComposer(); runCurrent(); c.composerUiActions.draft("First synthetic goal")
            assertTrue(c.state.value.composerUi().goal.goalComposerCanSubmit)
            c.composerUiActions.send(); runCurrent()
            assertEquals("create", writes.single().action); assertEquals("revision-1", writes.single().expectedRevision)
            actions.beginGoalComposer(edit = true); runCurrent(); c.composerUiActions.draft("Edited synthetic goal")
            actions.submitGoalComposer(); runCurrent()
            assertEquals("Edited synthetic goal", c.state.value.goalPage?.goal?.objective)
            actions.mutateGoal("pause"); runCurrent(); assertEquals("paused", c.state.value.goalUi().goalPage?.goal?.status)
            actions.mutateGoal("resume"); runCurrent(); assertEquals("active", c.state.value.goalUi().goalPage?.goal?.status)
            val revision = c.state.value.goalPage!!.revision
            actions.mutateGoal("remove", expectedRevision = revision); runCurrent()
            assertEquals(listOf("create", "edit", "pause", "resume", "remove"), writes.map { it.action })
            assertEquals(revision, writes.last().expectedRevision); assertNull(c.state.value.goalPage?.goal)
            assertEquals("Keep the ordinary message", c.state.value.draft); assertTrue(api.sends.isEmpty()); assertTrue(api.changes.isEmpty())
        } finally { c.background(); runCurrent() }
    }

    @Test fun questionPortKeepsTheExactAnswerAndIndependentMainDraft() = runTest {
        val answers = mutableListOf<AnswerRequest>()
        val api = object : WriteBoundaryApi(writeSession("owner").copy(capabilities = writeCapabilities.copy(questions = true))) {
            override suspend fun questions(token: String, id: String, revision: String?) = Reply(QuestionPage(1, id,
                listOf(Question("question", "turn", "Synthetic question", emptyList())), revision = "questions", observedAt = 1000, canAnswer = true))
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
                answers += body; return CommandResult(body.operationId, "accepted", "answer")
            }
        }
        val c = MobileController({ api }, WriteBoundaryStore(SavedState(serverUrl = "https://owner.example.invalid", session = api.session, selectedId = "shared-chat")), backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.composerUiActions.draft("Keep main text")
            val actions = c.questionsUiActions
            actions.openHistoryQuestion("question", "turn"); actions.questionDraft("question", "Exact answer text")
            val ui = c.state.value.questionsUi()
            assertEquals("question", ui.requestedQuestionId); assertEquals("Exact answer text", ui.questionDrafts["question"])
            assertTrue(ui.questionsCurrent); assertEquals("shared-chat", ui.dictation.selectedId)
            actions.answerQuestion("question", "Exact answer text"); runCurrent()
            assertEquals("Exact answer text", answers.single().answer); assertEquals("question", answers.single().questionId)
            assertEquals("Keep main text", c.state.value.draft); assertFalse(c.state.value.answering); assertFalse(c.state.value.pendingAnswer)
            assertTrue(api.sends.isEmpty()); assertTrue(api.changes.isEmpty())
        } finally { c.background(); runCurrent() }
    }

    @Test fun queuedActionPhaseIgnoresStaleAndUnrelatedSources() {
        val selected = Chat("selected", "Synthetic", 1, "running")
        val catalog = ChatPage(1, emptyList(), listOf(selected), revision = "catalog", observedAt = 1, activityCoverage = "complete")
        val project = catalog.copy(recent = listOf(selected.copy(phase = "waiting")))
        val otherActivity = ActivityPage(1, "other", phase = "running", items = emptyList(), revision = "activity", observedAt = 1)
        val state = ScreenState(selectedId = "selected", catalog = catalog, catalogCurrent = false,
            projectChats = project, projectChatsCurrent = true, activity = otherActivity, activityCurrent = true)
        assertTrue(state.queueUi().working)
        assertFalse(state.copy(projectChatsCurrent = false).queueUi().working)
        assertFalse(state.copy(activity = otherActivity.copy(threadId = "selected", phase = "idle")).queueUi().working)
        assertTrue(state.copy(catalogCurrent = true, projectChatsCurrent = false).queueUi().working)
    }

    @Test fun navigationAndPushProjectionRetainFreshnessAndPermanentDeviceIdentity() {
        val session = writeSession("owner").copy(capabilities = writeCapabilities.copy(push = true, createThreads = true, subagents = true))
        val chat = Chat("selected", "Synthetic", 1, "idle", projectId = "project")
        val page = SessionStatusPage(threadId = chat.id, context = ContextUsage(1, 10, 9, 10.0), observedAt = 1000)
        val state = ScreenState(serverUrl = "https://owner.example.invalid", session = session, selectedId = chat.id,
            selectedChatSummary = chat, sessionStatus = page, sessionStatusReceivedNanos = 123456,
            activityCurrent = false, subagentsCurrent = false)
        val menu = state.chatMenuUi()
        assertTrue(menu.canCreateThreads); assertFalse(menu.creating); assertEquals("project", menu.selectedChat?.projectId)
        assertSame(page, menu.status.sessionStatus); assertEquals(123456L, menu.status.sessionStatusReceivedNanos)
        assertTrue(state.subagentsUi().supported); assertFalse(state.subagentsUi().subagentsCurrent)
        val binding = state.pushUiBinding()!!
        val rotated = state.copy(session = session.copy(accountEpoch = "new-account", accessToken = "new-access", refreshToken = "new-refresh"))
        assertEquals(binding, rotated.pushUiBinding())
        assertNotEquals(binding, state.copy(serverUrl = "https://other.example.invalid").pushUiBinding())
        assertFalse(state.copy(session = session.copy(capabilities = session.capabilities.copy(push = false))).pushUiBinding()!!.available)
    }
}
