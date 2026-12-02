package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class ApplicationBoundaryStateTest {
    @Test fun answerReceiptDoesNotCloseAQuestionWithTheSameIdInAnotherTurn() = runTest {
        val reply = CompletableDeferred<Unit>()
        val refresh = CompletableDeferred<Unit>()
        var turn = "first-turn"
        var holdRefresh = false
        val api = object : WriteBoundaryApi(writeSession("owner").copy(capabilities = writeCapabilities.copy(questions = true))) {
            override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
                if (holdRefresh) refresh.await()
                return Reply(QuestionPage(1, id, listOf(Question("q", turn, "Synthetic question", emptyList())),
                    revision = turn, observedAt = 1000, canAnswer = true))
            }
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
                reply.await()
                return CommandResult(body.operationId, "accepted", "answer")
            }
        }
        val disk = WriteBoundaryStore(SavedState(serverUrl = "https://owner.example.invalid", session = api.session, selectedId = "shared-chat"))
        val c = MobileController({ api }, disk, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent()
            c.answerQuestion("q", "Answer for the first turn"); runCurrent()
            assertTrue(c.state.value.answering)
            turn = "second-turn"
            c.refreshQuestions(); runCurrent()
            assertEquals(turn, c.state.value.questions?.questions?.single()?.turnId)
            holdRefresh = true
            reply.complete(Unit); runCurrent()
            assertEquals("first-turn", c.state.value.questionAnswerReceipts.single().turnId)
            assertNull(c.state.value.questions!!.questions.single().answer)
        } finally {
            reply.complete(Unit)
            refresh.complete(Unit)
            c.background()
            runCurrent()
        }
    }

    @Test fun activeAnswerHasNoRecoveryWarningButFailedAnswerKeepsItsExactRetry() = runTest {
        val release = CompletableDeferred<Unit>(); val answers = mutableListOf<AnswerRequest>()
        val api = object : WriteBoundaryApi(writeSession("owner").copy(capabilities = writeCapabilities.copy(questions = true))) {
            override suspend fun questions(token: String, id: String, revision: String?) = Reply(QuestionPage(1, id,
                listOf(Question("q", "turn", "Synthetic question", emptyList())), revision = "questions", observedAt = 1000, canAnswer = true))
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
                answers += body
                if (answers.size == 1) { release.await(); throw ApiFailure(0, "Synthetic connection loss", true) }
                return CommandResult(body.operationId, "accepted", "answer")
            }
        }
        val disk = WriteBoundaryStore(SavedState(serverUrl = "https://owner.example.invalid", session = api.session, selectedId = "shared-chat"))
        val c = MobileController({ api }, disk, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.draft("Independent main draft")
            c.answerQuestion("q", "Keep this exact answer"); runCurrent(); assertTrue(c.state.value.answering)
            c.select("other"); runCurrent(); c.select("shared-chat"); runCurrent()
            assertTrue(c.state.value.answering); assertTrue(c.state.value.pendingAnswer)
            assertNull("An active current answer is not a delivery-recovery state", c.state.value.answerError)
            release.complete(Unit); runCurrent()
            assertFalse(c.state.value.answering); assertTrue(c.state.value.pendingAnswer); assertNotNull(c.state.value.answerError)
            c.select("other"); runCurrent(); c.select("shared-chat"); runCurrent()
            assertFalse(c.state.value.answering); assertNotNull(c.state.value.answerError); assertEquals(1, answers.size)
            c.retryAnswer(); runCurrent()
            assertEquals(2, answers.size); assertEquals(answers[0], answers[1])
            assertFalse(c.state.value.pendingAnswer); assertNull(c.state.value.answerError)
            assertEquals("Independent main draft", c.state.value.draft)
        } finally { release.complete(Unit); c.background(); runCurrent() }
    }

    @Test fun retiredAnswerCleanupCannotReleaseTheNewConnectionsSameChatAnswer() = runTest {
        val oldRelease = CompletableDeferred<Unit>(); val freshRelease = CompletableDeferred<Unit>()
        open class Peer(name: String) : WriteBoundaryApi(writeSession(name).copy(capabilities = writeCapabilities.copy(questions = true))) {
            val answers = mutableListOf<AnswerRequest>()
            override suspend fun questions(token: String, id: String, revision: String?) = Reply(QuestionPage(1, id,
                listOf(Question("q", "turn", "Synthetic question", listOf("First", "Second"))), revision = "questions", observedAt = 1000, canAnswer = true))
        }
        val old = object : Peer("old") {
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
                answers += body; withContext(NonCancellable) { oldRelease.await() }
                return CommandResult(body.operationId, "accepted", "answer")
            }
        }
        val fresh = object : Peer("fresh") {
            override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
                answers += body; freshRelease.await(); return CommandResult(body.operationId, "accepted", "answer")
            }
        }
        val disk = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "shared-chat"))
        val c = MobileController({ if (it.contains("fresh")) fresh else old }, disk, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.answerQuestion("q", "Old answer"); runCurrent(); assertEquals(1, old.answers.size)
            c.logout(); runCurrent(); c.pair("https://fresh.example.invalid", "synthetic-enrollment"); runCurrent(); c.select("shared-chat"); runCurrent()
            c.draft("Independent new draft"); c.answerQuestion("q", "New answer"); runCurrent(); assertEquals(1, fresh.answers.size)
            oldRelease.complete(Unit); runCurrent(); c.retryAnswer(); runCurrent()
            assertEquals("Retired answer cleanup must not admit a second current request", 1, fresh.answers.size)
            assertTrue(c.state.value.answering); assertTrue(c.state.value.pendingAnswer)
            assertEquals("New answer", c.state.value.questionDrafts["q"]); assertEquals("Independent new draft", c.state.value.draft)
        } finally { oldRelease.complete(Unit); freshRelease.complete(Unit); c.background(); runCurrent() }
    }
}
