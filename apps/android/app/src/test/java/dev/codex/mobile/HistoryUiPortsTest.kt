package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class HistoryUiPortsTest {
    private val session = observationSession.copy(capabilities = observationCapabilities.copy(messageBranching = true))
    private val question = MessageQuestion("q", "A source question")
    private val message = Message("assistant", "assistant", "Source result", questions = listOf(question), branchable = true)

    @Test fun sentMessageEditRequiresMarkedTerminalUserInputInTheCurrentIdleChat() {
        val source = Message("first", "user", "Original", editableStart = true)
        val turn = Turn("old", "completed", messages = listOf(source))
        val history = HistoryPage(1, "chat", listOf(turn), revision = "h1", observedAt = 1)
        val activity = ActivityPage(1, "chat", "latest", "idle", emptyList(), revision = "a1", observedAt = 1, canEditMessages = true)
        val state = ScreenState(session = session, selectedId = "chat", history = history,
            activity = activity, activityCurrent = true, draft = "Independent draft")
        for (status in listOf("completed", "failed", "interrupted")) {
            val terminal = state.copy(history = history.copy(turns = listOf(turn.copy(status = status))))
            assertTrue(terminal.historyMessageUi(turn.id, source).canEdit)
        }
        assertFalse(state.copy(activityCurrent = false).historyMessageUi(turn.id, source).canEdit)
        assertTrue(state.copy(activity = activity.copy(phase = "unknown")).historyMessageUi(turn.id, source).canEdit)
        assertFalse(state.copy(activity = activity.copy(phase = "unknown", canEditMessages = false)).historyMessageUi(turn.id, source).canEdit)
        assertFalse(state.copy(activity = activity.copy(phase = "running")).historyMessageUi(turn.id, source).canEdit)
        assertFalse(state.copy(isSubagent = true).historyMessageUi(turn.id, source).canEdit)
        assertFalse(state.historyMessageUi(turn.id, source.copy(editableStart = false)).canEdit)
        assertFalse(state.historyMessageUi(turn.id, source.copy(role = "assistant")).canEdit)
        assertFalse(state.historyMessageUi(turn.id, source.copy(truncated = true)).canEdit)
        assertFalse(state.historyMessageUi("another-turn", source).canEdit)
        assertEquals("Independent draft", state.draft)
    }

    @Test fun continuationRequiresACurrentIdleTurnAndLeavesIndependentDraftsAvailable() {
        val activity = ActivityPage(1, "chat", "stopped", "idle", emptyList(), revision = "r1", observedAt = 1, canContinue = true)
        val state = ScreenState(session = session.copy(capabilities = session.capabilities.copy(commands = true)),
            selectedId = activity.threadId, activity = activity, activityCurrent = true)
        val continuation = checkNotNull(state.composerUi().continueAction)
        assertEquals("stopped", continuation.turnId)
        assertEquals(state.historyThreadOwner(), continuation.owner)
        assertTrue(continuation.enabled)
        assertNull(state.copy(activityCurrent = false).composerUi().continueAction)
        assertNull(state.copy(selectedId = "other").composerUi().continueAction)
        assertNull(state.copy(isSubagent = true).composerUi().continueAction)
        assertNull(state.copy(activity = activity.copy(phase = "running")).composerUi().continueAction)
        assertTrue(state.copy(activity = activity.copy(phase = "unknown")).composerUi().continueAction!!.enabled)
        assertNull(state.copy(activity = activity.copy(phase = "unknown", canContinue = false)).composerUi().continueAction)
        assertNull(state.copy(activity = activity.copy(turnId = null)).composerUi().continueAction)
        assertNull(state.copy(activity = activity.copy(canContinue = false)).composerUi().continueAction)
        assertNull(state.copy(pendingStop = true).composerUi().continueAction)
        assertFalse(state.copy(pendingQueueMutation = true).composerUi().continueAction!!.enabled)

        val draft = state.copy(draft = "Independent draft").composerUi()
        assertNull(draft.continueAction)
        assertEquals("Independent draft", draft.draft)
        assertNull(state.copy(attachments = listOf(DraftAttachment("file", "Draft attachment", "text/plain"))).composerUi().continueAction)
    }

    @Test fun continuationReceiptOnlyLocksItsExactTurn() {
        val activity = ActivityPage(1, "chat", "stopped", "idle", emptyList(), revision = "r1", observedAt = 1, canContinue = true)
        val attempt = TurnRetryState("chat", "stopped", busy = true, continuingInterrupted = true)
        val state = ScreenState(session = session.copy(capabilities = session.capabilities.copy(commands = true)),
            selectedId = activity.threadId, activity = activity, activityCurrent = true, turnRetry = attempt)
        val busy = state.composerUi()
        assertTrue(busy.continuingInterruptedTurn)
        assertFalse(busy.continueAction!!.enabled)

        val uncertain = state.copy(turnRetry = attempt.copy(busy = false, locked = true, uncertain = true))
        val action = checkNotNull(uncertain.composerUi().continueAction)
        assertTrue(action.attempt!!.uncertain)
        assertFalse(action.enabled)
        assertTrue(uncertain.copy(activity = activity.copy(turnId = "later")).composerUi().continueAction!!.enabled)
    }

    @Test fun usageLimitContinuationAcceptsOnlyTheExactLatestTerminalTurnAndKeepsTheDraft() {
        val failure = TurnFailure("exhausted", "usage_limit")
        val activity = ActivityPage(1, "chat", failure.turnId, "unknown", emptyList(), revision = "a", observedAt = 1,
            failure = failure, canContinue = true)
        val state = ScreenState(session = session.copy(capabilities = session.capabilities.copy(commands = true,
            usageLimitContinuation = true, usageLimitAutoSettings = true)), selectedId = activity.threadId,
            activity = activity, activityCurrent = true)
        assertTrue(checkNotNull(state.composerUi().continueAction).afterUsageLimit)
        assertNull(state.usageLimitContinuationTarget())
        assertNull(state.copy(activityCurrent = false).composerUi().continueAction)
        assertNull(state.copy(activity = activity.copy(turnId = "advanced")).composerUi().continueAction)
        assertNull(state.copy(activity = activity.copy(phase = "running")).composerUi().continueAction)
        assertNull(state.copy(activity = activity.copy(canContinue = false)).composerUi().continueAction)
        val legacySession = checkNotNull(state.session).let { it.copy(capabilities = it.capabilities.copy(usageLimitAutoSettings = false)) }
        assertNull(state.copy(session = legacySession).composerUi().continueAction)
        val typed = state.copy(draft = "Keep typing").composerUi()
        assertNull(typed.continueAction)
        assertEquals("Keep typing", typed.draft)
    }

    @OptIn(ExperimentalCoroutinesApi::class)
    @Test fun usageLimitContinuationReadsAndChangesOnlyTheCurrentFailedTurn() = runTest {
        val failure = TurnFailure("exhausted", "usage_limit")
        val activity = ActivityPage(1, "chat", failure.turnId, "idle", emptyList(), revision = "a", observedAt = 1, failure = failure)
        val initial = ScreenState(session = session.copy(capabilities = session.capabilities.copy(usageLimitContinuation = true)),
            selectedId = activity.threadId, activity = activity, activityCurrent = true, draft = "Keep typing")
        val state = MutableStateFlow(initial)
        val target = checkNotNull(initial.usageLimitContinuationTarget())
        assertNull(initial.copy(activityCurrent = false).usageLimitContinuationTarget())
        assertNull(initial.copy(isSubagent = true).usageLimitContinuationTarget())
        assertNull(initial.copy(activity = activity.copy(turnId = "advanced")).usageLimitContinuationTarget())
        assertNull(initial.copy(activity = activity.copy(failure = failure.copy(kind = "capacity"))).usageLimitContinuationTarget())

        var stored: UsageLimitContinuation? = UsageLimitContinuation("chat", "previous", "resumed")
        val actions = mutableListOf<Triple<String, String, Boolean>>()
        val api = object : WriteBoundaryApi(checkNotNull(initial.session)) {
            override suspend fun usageLimitContinuation(token: String, id: String) = UsageLimitContinuationResponse(stored)
            override suspend fun setUsageLimitContinuation(token: String, id: String, turnId: String, enabled: Boolean): UsageLimitContinuationResponse {
                actions += Triple(id, turnId, enabled)
                stored = if (enabled) UsageLimitContinuation(id, turnId, "waiting", resetAt = 5000) else null
                if (!enabled) throw ApiFailure(0, "Connection closed after cancellation")
                return UsageLimitContinuationResponse(stored)
            }
        }
        val authorized = object : AuthorizedSession {
            override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T = block(api, "test-token")
        }
        val coordinator = UsageLimitContinuationCoordinator(authorized, state, backgroundScope, { 1 to 1 }, { true }) {}
        coordinator.change(target, enabled = true)
        runCurrent()
        assertTrue(actions.isEmpty())
        coordinator.refresh(target)
        runCurrent()
        assertTrue(checkNotNull(state.value.usageLimitContinuationUi()).canSchedule)
        coordinator.change(target.copy(turnId = "wrong"), enabled = true)
        coordinator.change(target, enabled = true)
        coordinator.change(target, enabled = true)
        runCurrent()
        assertEquals(listOf(Triple("chat", failure.turnId, true)), actions)
        val waiting = checkNotNull(state.value.usageLimitContinuationUi())
        assertTrue(waiting.canCancel)
        assertEquals(5000L, waiting.continuation?.resetAt)

        coordinator.change(target, enabled = false)
        runCurrent()
        assertEquals(UsageLimitContinuationReadiness.UpdateUnconfirmed, state.value.usageLimitContinuationUi()?.readiness)
        coordinator.change(target, enabled = false)
        runCurrent()
        assertEquals(listOf(Triple("chat", failure.turnId, true), Triple("chat", failure.turnId, false)), actions)
        coordinator.refresh(target)
        runCurrent()
        assertTrue(checkNotNull(state.value.usageLimitContinuationUi()).canSchedule)
        assertEquals("Keep typing", state.value.draft)
        assertTrue(api.sends.isEmpty())
    }

    @OptIn(ExperimentalCoroutinesApi::class)
    @Test fun threadLinksRejectStaleOwnersAndKeepTheSourceWhenTheTargetIsUnavailable() = runTest {
        val target = "019a0000-0000-7000-8000-000000000001"
        val read = CompletableDeferred<HistoryPage>()
        var targetReads = 0
        val api = object : WriteBoundaryApi(writeSession("history-links")) {
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                val page = checkNotNull(super.chats(token, cursor, revision).body)
                return Reply(page.copy(recent = page.recent + Chat(target, "Cached target", 1, "idle")))
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                if (id != target) return super.history(token, id, cursor, revision)
                targetReads++
                if (targetReads == 1) throw ApiFailure(404, "Synthetic target unavailable")
                return Reply(read.await())
            }
        }
        val store = WriteBoundaryStore(SavedState(serverUrl = "https://history-links.invalid", session = api.session,
            selectedId = "shared-chat", drafts = mapOf("shared-chat" to "Keep this source draft")))
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        try {
            runCurrent()
            controller.foreground()
            runCurrent()
            val owner = controller.state.value.historyThreadOwner()
            val actions = controller.historyMessageUiActions
            assertFalse(actions.openHistoryThread(owner.copy(serverGeneration = owner.serverGeneration + 1), target))
            assertEquals(0, targetReads)
            assertFalse(actions.openHistoryThread(owner, target))
            assertEquals("shared-chat", controller.state.value.selectedId)
            assertEquals("Keep this source draft", controller.state.value.draft)

            val pending = async { actions.openHistoryThread(owner, target) }
            runCurrent()
            assertEquals(2, targetReads)
            controller.select("another-chat")
            read.complete(HistoryPage(1, target, emptyList(), revision = "linked-history", observedAt = 1000))
            assertFalse(pending.await())
            assertEquals("another-chat", controller.state.value.selectedId)
            assertTrue(api.sends.isEmpty() && api.changes.isEmpty())
        } finally { controller.background(); runCurrent() }
    }

    @Test fun messageProjectionPreservesAnswerAuthorityPendingCardsAndAllTerminalBranchSources() {
        val reply = Message("source-answer", "user", "Exact source answer", questionReplies = listOf(QuestionReply("q", question.question, "Exact source answer")))
        val turn = Turn("turn", "completed", messages = listOf(message, reply))
        val history = HistoryPage(1, "chat", listOf(turn), revision = "source", observedAt = 1)
        val base = ScreenState(session = session, selectedId = "chat", history = history,
            questions = QuestionPage(1, "chat", listOf(Question("q", "turn", question.question, emptyList(), answer = "Live answer")), revision = "live", observedAt = 1),
            questionAnswerReceipts = listOf(AcknowledgedAnswer("q", "turn", "Receipt answer")))
        val view = base.historyMessageUi("turn", message)
        assertSame(message, view.message); assertEquals("Exact source answer", view.questions.single().answer)
        assertFalse(view.questions.single().pending); assertTrue(view.questions.single().canOpen); assertTrue(view.canBranch)
        val withoutReply = base.copy(history = history.copy(turns = listOf(turn.copy(messages = listOf(message)))))
        assertEquals("Receipt answer", withoutReply.historyMessageUi("turn", message).questions.single().answer)
        val pending = withoutReply.copy(questionAnswerReceipts = emptyList(), questions = base.questions!!.copy(questions = listOf(Question("q", "turn", question.question, emptyList()))))
        assertTrue(pending.historyMessageUi("turn", message).questions.single().pending)
        assertFalse(pending.copy(recordedDictation = RecordedDictationState(DictationTarget("chat"), "recording")).historyMessageUi("turn", message).questions.single().canOpen)
        for (status in listOf("completed", "interrupted", "failed"))
            assertTrue(base.copy(history = history.copy(turns = listOf(turn.copy(status = status)))).historyMessageUi("turn", message).canBranch)
        assertFalse(base.copy(history = history.copy(turns = listOf(turn.copy(status = "inProgress")))).historyMessageUi("turn", message).canBranch)
        assertFalse(base.copy(isSubagent = true).historyMessageUi("turn", message).canBranch)
        assertFalse(base.copy(session = session.copy(capabilities = session.capabilities.copy(messageBranching = false))).historyMessageUi("turn", message).canBranch)
        assertFalse(base.historyMessageUi("turn", message.copy(branchable = false)).canBranch)
    }

    @Test fun rowProjectionKeepsDisclosureContinuationAndCurrentEventScopedToTheirOwnWindow() {
        val api = OwnedHistoryApi(); val group = api.group("old", 0); val other = api.group("old", 1)
        val turn = Turn("old-turn", "inProgress", messages = listOf(Message("user", "user", "Source request"), message))
        val outline = api.outline("old")
        val base = ScreenState(session = session, selectedId = "old", history = HistoryPage(1, "old", listOf(turn), revision = "root", observedAt = 1),
            timelines = mapOf(turn.id to TimelineWindow(outline, outline, current = true)),
            historyGroups = mapOf(other.id to TimelineWindow(busy = true, error = "Unrelated error")))
        val row = ConversationRow(group.key, turn, remoteGroup = group)
        val closed = base.historyRowUi(row)
        assertFalse(closed.group.hasPage); assertFalse(closed.group.busy); assertNull(closed.group.error)
        assertTrue(closed.messages.isEmpty()); assertNull(closed.message); assertEquals(true, closed.turnCurrent)
        val event = TimelineEvent("source-command", "activity", activity = ActivityItem("source-command", "tool", "Terminal", "Exact source command", "failed"))
        val page = TimelinePage(1, "old", turn.id, listOf(event), olderCursor = "older", revision = "body", observedAt = 1, grouped = true, groupId = group.id)
        val loaded = base.copy(historyGroups = base.historyGroups + (group.id to TimelineWindow(page, page, olderBusy = true, current = true, error = "Exact older failure", failedOlder = true)))
        val opened = loaded.historyRowUi(row.copy(expanded = true))
        assertTrue(opened.group.hasPage); assertTrue(opened.group.hasOlder); assertTrue(opened.group.olderBusy)
        assertTrue(opened.group.failedOlder); assertEquals("Exact older failure", opened.group.error)
        assertTrue(loaded.historyRowUi(ConversationRow("event", turn, event)).eventCurrent)
        val controls = loaded.historyRowUi(ConversationRow("control", turn, remoteControl = group))
        assertTrue(controls.control.hasOlder); assertFalse(controls.group.hasPage); assertTrue(controls.messages.isEmpty())
        assertEquals(turn.messages.map { it.id }, base.historyRowUi(ConversationRow("fallback", turn)).messages.map { it.message.id })
    }

    @Test fun pagingRecoveryAndProgressKeepTheSameReadingBoundaryAndFreshSourcePrecedence() {
        val turn = Turn("turn", "completed", messages = listOf(message))
        val catalog = ChatPage(1, emptyList(), listOf(Chat("chat", "Current", 1, "idle")), revision = "catalog", observedAt = 1, activityCoverage = "complete")
        val activity = ActivityPage(1, "chat", "turn", "running", listOf(ActivityItem("active", "tool", "Terminal", "A current command", "running")),
            revision = "activity", observedAt = 1, progress = ActivityProgress("progress", "Last observed step"))
        val base = ScreenState(session = session, selectedId = "chat",
            history = HistoryPage(1, "chat", listOf(turn), nextCursor = "older", revision = "history", observedAt = 1), retainedHistory = true, olderBusy = true,
            historyError = "Network  lost", listError = "Network lost", activityError = "Network lost", readRecoveryPending = true,
            catalog = catalog, catalogCurrent = true, projectChats = catalog.copy(recent = listOf(Chat("chat", "Project", 1, "waiting"))), projectChatsCurrent = true,
            activity = activity, activityCurrent = false, selectedChatSummary = Chat("chat", "Saved", 1, "running"))
        val paging = base.historyPagingUi()
        assertTrue(paging.canLoadEarlier); assertTrue(paging.busy); assertNull(paging.timelineRetry)
        assertEquals(listOf("Network lost"), base.conversationProblemsUi().messages); assertTrue(base.conversationProblemsUi().readRecoveryPending)
        assertEquals("idle", base.activityProgressUi().phase); assertSame(activity.progress, base.activityProgressUi().progress)
        assertEquals("waiting", base.copy(catalogCurrent = false).activityProgressUi().phase)
        assertNull(base.copy(catalogCurrent = false, projectChatsCurrent = false).activityProgressUi().phase)
        assertEquals("running", base.copy(activityCurrent = true).activityProgressUi().phase)
        assertEquals("active", base.copy(activityCurrent = true).activityProgressUi().currentItem?.id)
        assertNull(base.copy(activityCurrent = true, activity = activity.copy(threadId = "other")).activityProgressUi().phase)
    }

    @Test fun onlyAnActualSavedUngroupedPageUsesTheOfflineReadingLayout() {
        val olderSession = session.copy(capabilities = session.capabilities.copy(timeline = false))
        val savedTurn = Turn("turn", "completed", messages = listOf(message))
        val savedPage = HistoryPage(1, "chat", listOf(savedTurn), nextCursor = "cached-cursor", revision = "saved", observedAt = 1)
        val base = ScreenState(session = olderSession, selectedId = "chat", history = savedPage, retainedHistory = true)
        assertTrue(base.displaysSavedUngroupedHistory())
        assertTrue(base.copy(session = session).displaysSavedUngroupedHistory())
        assertEquals(EarlierHistory(refreshLatest = true), historySlice(base).earlier)
        assertFalse(base.copy(retainedHistory = false).displaysSavedUngroupedHistory())
        assertFalse(base.copy(history = null, historyBusy = true).displaysSavedUngroupedHistory())
        assertFalse(base.copy(history = savedPage.copy(turns = emptyList())).displaysSavedUngroupedHistory())

        val outline = TimelinePage(1, "chat", savedTurn.id, emptyList(), revision = "outline", observedAt = 2, grouped = true)
        val grouped = base.copy(history = savedPage.copy(turns = listOf(savedTurn.copy(outline = outline))), historyBusy = true)
        assertFalse(grouped.displaysSavedUngroupedHistory())
        assertFalse(base.copy(timelines = mapOf(savedTurn.id to TimelineWindow(page = outline))).displaysSavedUngroupedHistory())
        assertEquals(EarlierHistory(cursor = "cached-cursor"), historySlice(grouped.copy(timelines = mapOf(savedTurn.id to TimelineWindow(page = outline)))).earlier)
    }

    @Test fun mixedSavedHistoryKeepsTheFullFlatTurnAndTheGroupedEventsBeyondItsSummary() {
        val flatMessages = listOf(Message("old-user", "user", "Old request"), Message("old-answer", "assistant", "Old result"))
        val flat = Turn("old", "completed", messages = flatMessages)
        val recentMessages = (1..5).map { Message("recent-$it", "assistant", "Saved update $it") }
        val events = recentMessages.map { TimelineEvent(it.id, "message", message = it) }
        val outline = TimelinePage(1, "chat", "recent", events.take(4), revision = "outline", observedAt = 1, grouped = true)
        val recent = Turn("recent", "completed", messages = recentMessages.take(4), outline = outline)
        val cachedPage = outline.copy(events = events, olderCursor = "older-events", revision = "cached")
        val saved = ScreenState(session = session, selectedId = "chat", retainedHistory = true,
            history = HistoryPage(1, "chat", listOf(flat, recent), nextCursor = "old-root", revision = "saved", observedAt = 1),
            timelines = mapOf(recent.id to TimelineWindow(page = cachedPage)))

        val rows = conversationRows(saved)
        val first = rows.first()
        assertTrue(first.savedUngrouped)
        assertEquals(flatMessages, saved.historyRowUi(first).messages.map { it.message })
        assertEquals(events, rows.drop(1).map { it.event })
        assertTrue(rows.last().serverProjected)
        assertTrue(saved.historyPagingUi().canLoadEarlier)
        assertEquals(EarlierHistory(refreshLatest = true), historySlice(saved).earlier)
    }
}
