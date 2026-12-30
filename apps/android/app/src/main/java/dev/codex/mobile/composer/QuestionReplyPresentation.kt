package dev.codex.mobile

internal data class DisplayedQuestionAnswer(val questionId: String, val question: String, val answer: String)

/** Only cards in the actual display plan can replace a separate reply bubble. */
internal fun displayedQuestionAnswers(state: ScreenState, messages: List<Pair<String, Message>>, source: HistorySourceIndex? = null): Set<DisplayedQuestionAnswer> {
    if (state.selectedId == null || state.history?.threadId != state.selectedId) return emptySet()
    return messages.flatMap { (turnId, message) ->
        if (message.role != "assistant") emptyList() else message.questions.mapNotNull { question ->
            if (question.truncated) null else historyQuestionAnswer(state, turnId, question.id, source)?.let { answer ->
                DisplayedQuestionAnswer(question.id, question.question, answer)
            }
        }
    }.toSet()
}

/** Display-only coalescing: a source packet and its attachments are never edited. */
internal fun questionReplyDisplay(source: Message, displayed: Set<DisplayedQuestionAnswer>): Message? {
    val message = questionHistoryMessage(source)
    if (message.role != "user" || message.questionReplies.isEmpty() || message.truncated || message.attachmentsTruncated) return message
    if (message.text != message.questionReplies.joinToString("\n\n") { it.answer }) return message
    val remaining = message.questionReplies.filter { reply ->
        reply.truncated || DisplayedQuestionAnswer(reply.questionId, reply.question, reply.answer) !in displayed
    }
    if (remaining.size == message.questionReplies.size) return message
    if (remaining.isEmpty() && message.attachments.isEmpty()) return null
    return message.copy(text = remaining.joinToString("\n\n") { it.answer })
}

/** Resolve after disclosure, so a reply stays readable when its source card is closed or absent. */
internal fun questionReplyRows(state: ScreenState, rows: List<ConversationRow>, source: HistorySourceIndex? = null): List<ConversationRow> {
    val displayed = displayedQuestionAnswers(state, buildList {
        for (row in rows) {
            if (row.savedUngrouped) row.turn.messages.forEach { add(row.turn.id to it) }
            else row.event?.message?.let { add(row.turn.id to it) }
        }
    }, source)
    if (displayed.isEmpty() && rows.none { it.savedUngrouped }) return rows
    val removedEnds = mutableSetOf<String>()
    val result = rows.mapNotNull { row ->
        if (row.savedUngrouped) return@mapNotNull row.copy(turn = row.turn.copy(messages = row.turn.messages.mapNotNull { questionReplyDisplay(it, displayed) }))
        val event = row.event ?: return@mapNotNull row
        val message = event.message ?: return@mapNotNull row
        val display = if (displayed.isEmpty()) message else questionReplyDisplay(message, displayed)
        if (display == null) {
            if (row.lastInTurn) removedEnds += row.turn.id
            null
        } else if (display == message) row else row.copy(event = event.copy(message = display))
    }
    val last = result.withIndex().associate { it.value.turn.id to it.index }
    return result.mapIndexed { index, row ->
        if (row.turn.id in removedEnds && last[row.turn.id] == index) row.copy(lastInTurn = true) else row
    }
}
