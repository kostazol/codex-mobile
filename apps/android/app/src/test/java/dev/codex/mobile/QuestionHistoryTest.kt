package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class QuestionHistoryTest {
    private val id = "[\"request_user_input_async\",\"call-fixture\",0]"
    private val reply = "<send_user_message_question_reply>\n" + WireJson.encodeToString(listOf(mapOf("questionItemId" to id, "question" to "Which check?", "answer" to "Smoke test"))) + "\n</send_user_message_question_reply>"

    @Test fun savedOldReplyIsReadableWithoutMutatingItsWireSource() {
        val source = Message("reply", "user", reply)
        val display = questionHistoryMessage(source)
        assertEquals("Smoke test", display.text)
        assertEquals(id, display.questionReplies.single().questionId)
        assertEquals(reply, source.text)
        assertEquals("Smoke test", questionHistoryMessage(display).text)
    }
    @Test fun malformedAndQuotedReceiptsStayLiteral() {
        for (text in listOf("```\n$reply\n```", "Example: $reply", "<send_user_message_question_reply>no JSON</send_user_message_question_reply>")) {
            assertEquals(text, questionHistoryMessage(Message("literal", "user", text)).text)
        }
        assertEquals(reply, questionHistoryMessage(Message("agent", "assistant", reply)).text)
    }
    @Test fun acceptedAnswerSurvivesSourcePersistenceLagAndIsScopedToTheQuestionTurn() {
        val state = ScreenState(selectedId = "chat", questionAnswerReceipts = listOf(AcknowledgedAnswer(id, "turn", "Smoke test")))
        assertEquals("Smoke test", historyQuestionAnswer(state, "turn", id))
        assertNull(historyQuestionAnswer(state, "other-turn", id))
        assertNull(historyQuestionAnswer(state, "turn", "other-question"))
    }
    @Test fun answeredOldQuestionResolvesAReceiptFromALaterHistoryTurn() {
        val turn = Turn("later", "completed", messages = listOf(Message("reply", "user", reply)))
        val state = ScreenState(selectedId = "chat", history = HistoryPage(1, "chat", listOf(turn), revision = "r", observedAt = 0))
        assertEquals("Smoke test", historyQuestionAnswer(state, "earlier", id))
    }
    @Test fun questionRemainsVisibleWhenOtherCompletedWorkIsCollapsed() {
        val question = Message("form", "assistant", "", questions = listOf(MessageQuestion(id, "Which check?")))
        val turn = Turn("turn", "completed", messages = emptyList())
        val events = listOf(TimelineEvent("initial", "message", message = Message("initial", "user", "Start")), TimelineEvent("form", "message", message = question), TimelineEvent("result", "message", message = Message("result", "assistant", "Finished")))
        val state = ScreenState(selectedId = "chat", history = HistoryPage(1, "chat", listOf(turn), revision = "r", observedAt = 0), timelines = mapOf("turn" to TimelineWindow(TimelinePage(1, "chat", "turn", events, revision = "r", observedAt = 0))))
        assertTrue(conversationRows(state).any { it.event?.message?.questions?.singleOrNull()?.id == id })
    }
    @Test fun crossPlatformFixtureDecodesStructuredQuestionFields() {
        val page = WireJson.decodeFromString<HistoryPage>(javaClass.getResource("/history.json")!!.readText())
        val question = page.turns.flatMap { it.messages }.flatMap { it.questions }.single()
        assertEquals("Which verification should run next?", question.question)
        assertEquals(listOf("Smoke test", "Full tests", "Review only"), question.options)
    }
    @Test fun anAnsweredVisibleQuestionDoesNotRepeatItsReplyAsAnotherUserMessage() {
        val source = Message("form", "assistant", "", questions = listOf(MessageQuestion(id, "Which check?")))
        val answer = Message("reply", "user", reply)
        val page = HistoryPage(1, "chat", listOf(Turn("question-turn", "completed", messages = listOf(source)), Turn("answer-turn", "inProgress", messages = listOf(answer))), revision = "r", observedAt = 0)
        val windows = page.turns.associate { turn -> turn.id to TimelineWindow(TimelinePage(1, "chat", turn.id, turn.messages.map { TimelineEvent(it.id, "message", message = it) }, revision = "r", observedAt = 0)) }
        val state = ScreenState(selectedId = "chat", history = page, timelines = windows)
        val rows = conversationRows(state)
        assertTrue("The source question must be in the readable display interval", rows.any { it.event?.message?.questions?.any { question -> question.id == id } == true })
        val gap = state.copy(timelines = windows - "question-turn")
        assertTrue("A question beyond an unread history gap cannot hide its answer", conversationRows(gap).any { it.event?.message?.id == "reply" })
        assertEquals("The answer belongs in the source question card once", emptyList<String>(), rows.mapNotNull { it.event?.message }.filter { it.role == "user" }.map { it.id })
        assertEquals("Smoke test", historyQuestionAnswer(state, "question-turn", id))
        assertEquals(reply, state.history!!.turns.last().messages.single().text)
    }

    private fun displayState(messages: List<Message>): ScreenState {
        val turn = Turn("turn", "inProgress", messages = messages)
        val page = TimelinePage(1, "chat", "turn", messages.map { TimelineEvent(it.id, "message", message = it) }, revision = "r", observedAt = 0)
        return ScreenState(selectedId = "chat", history = HistoryPage(1, "chat", listOf(turn), revision = "r", observedAt = 0), timelines = mapOf("turn" to TimelineWindow(page)))
    }
    private fun sourceQuestion() = Message("form", "assistant", "", questions = listOf(MessageQuestion(id, "Which check?")))

    @Test fun ordinaryTextUnrelatedRepliesAndUncertainPacketsRemainVisible() {
        val linked = QuestionReply(id, "Which check?", "Smoke test")
        val other = "[\"request_user_input_async\",\"other-call\",0]"
        val examples = listOf(
            Message("ordinary", "user", "Smoke test"),
            Message("quoted", "user", "Example: $reply"),
            Message("unrelated", "user", "Smoke test", questionReplies = listOf(linked.copy(questionId = other))),
            Message("changed-question", "user", "Smoke test", questionReplies = listOf(linked.copy(question = "Changed question"))),
            Message("independent-prose", "user", "Additional text\n\nSmoke test", questionReplies = listOf(linked)),
            Message("partial", "user", "Smoke test", truncated = true, questionReplies = listOf(linked)),
            Message("partial-reply", "user", "Smoke test", questionReplies = listOf(linked.copy(truncated = true)))
        )
        for (message in examples) {
            val rows = conversationRows(displayState(listOf(sourceQuestion(), message)))
            assertTrue(message.id, rows.any { it.event?.message?.id == message.id })
        }
        val state = displayState(listOf(sourceQuestion(), Message("reply", "user", reply)))
        assertTrue(conversationRows(state.copy(selectedId = "another-chat")).any { it.event?.message?.id == "reply" })
    }
    @Test fun partialBatchRetainsUnmatchedAnswersAndOriginalSource() {
        val replies = listOf(QuestionReply(id, "Which check?", "Smoke test"), QuestionReply("[\"request_user_input_async\",\"other-call\",0]", "Other question", "Keep this answer"))
        val packet = Message("batch", "user", "Smoke test\n\nKeep this answer", questionReplies = replies)
        val state = displayState(listOf(sourceQuestion(), packet))
        val visible = conversationRows(state).mapNotNull { it.event?.message }.single { it.id == packet.id }
        assertEquals("Keep this answer", visible.text)
        assertEquals(replies, visible.questionReplies)
        assertEquals(packet, state.history!!.turns.single().messages.last())
        val other = Message("other-form", "assistant", "", questions = listOf(MessageQuestion(replies[1].questionId, "Other question")))
        assertFalse(conversationRows(displayState(listOf(sourceQuestion(), other, packet))).any { it.event?.message?.id == packet.id })
    }
    @Test fun matchingAnswerKeepsItsAttachmentsAndTurnEndAnchor() {
        val attachment = MessageAttachment("file", "reply", "evidence.txt", "file", canOpen = true)
        val packet = Message("reply", "user", "Smoke test", attachments = listOf(attachment), questionReplies = listOf(QuestionReply(id, "Which check?", "Smoke test")))
        val rows = conversationRows(displayState(listOf(sourceQuestion(), packet)))
        val visible = rows.single { it.event?.message?.id == packet.id }
        assertEquals("", visible.event!!.message!!.text)
        assertEquals(listOf(attachment), visible.event.message!!.attachments)
        assertTrue(visible.lastInTurn)
        val pure = conversationRows(displayState(listOf(sourceQuestion(), Message("reply", "user", reply))))
        assertTrue(pure.single().lastInTurn)
    }
    @Test fun aReplyRemainsReadableUntilItsClosedSourceGroupIsActuallyExpanded() {
        val group = HistoryGroup("a".repeat(64), "work:turn:question", "actions", 1)
        val packet = Message("reply", "user", reply)
        val turn = Turn("turn", "inProgress", messages = listOf(packet))
        val page = TimelinePage(1, "chat", "turn", listOf(TimelineEvent(group.id, "group", group = group), TimelineEvent("reply", "message", message = packet)), revision = "r", observedAt = 0, grouped = true)
        val body = TimelinePage(1, "chat", "turn", listOf(TimelineEvent("form", "message", message = sourceQuestion())), revision = "body", observedAt = 0)
        val state = ScreenState(selectedId = "chat", history = HistoryPage(1, "chat", listOf(turn), revision = "r", observedAt = 0), timelines = mapOf("turn" to TimelineWindow(page)), historyGroups = mapOf(group.id to TimelineWindow(body)))
        assertTrue(conversationRows(state).any { it.event?.message?.id == "reply" })
        val expanded = conversationRows(state, setOf(group.key))
        assertTrue(expanded.any { it.event?.message?.questions?.any { question -> question.id == id } == true })
        assertFalse(expanded.any { it.event?.message?.id == "reply" })
        assertTrue(conversationRows(state).any { it.event?.message?.id == "reply" })
    }
    @Test fun aDifferentOlderAnswerIsNotHiddenByTheLatestQuestionAnswer() {
        val old = Message("old", "user", "Old answer", questionReplies = listOf(QuestionReply(id, "Which check?", "Old answer")))
        val latest = Message("latest", "user", "New answer", questionReplies = listOf(QuestionReply(id, "Which check?", "New answer")))
        val state = displayState(listOf(sourceQuestion(), old, latest))
        val rows = conversationRows(state)
        assertEquals("New answer", historyQuestionAnswer(state, "turn", id))
        assertTrue(rows.any { it.event?.message?.id == old.id })
        assertFalse(rows.any { it.event?.message?.id == latest.id })
    }}
