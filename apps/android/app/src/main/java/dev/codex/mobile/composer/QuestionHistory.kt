package dev.codex.mobile

import kotlinx.serialization.json.*

/** Display-only migration for old offline snapshots; never changes the saved source. */
internal fun questionHistoryMessage(message: Message): Message {
    if (message.role != "user" || message.questionReplies.isNotEmpty()) return message
    val text = message.text.substringAfterLast("\n## My request:\n").trim()
    val opening = "<send_user_message_question_reply>"
    val closing = "</send_user_message_question_reply>"
    if (text.toByteArray().size > 65536 || !text.startsWith(opening) || !text.endsWith(closing)) return message
    return runCatching {
        val decoded = WireJson.parseToJsonElement(text.removePrefix(opening).removeSuffix(closing))
        val rows = if (decoded is JsonArray) decoded else JsonArray(listOf(decoded))
        require(rows.size in 1..12)
        val replies = rows.map { element ->
            val row = element.jsonObject
            fun string(name: String): String = row.getValue(name).jsonPrimitive.let { require(it.isString); it.content }
            val id = string("questionItemId"); require(id.length <= 512)
            val identity = WireJson.parseToJsonElement(id).jsonArray
            require(identity.size == 3 && identity[0].jsonPrimitive.content == "request_user_input_async" && identity[1].jsonPrimitive.isString && identity[1].jsonPrimitive.content.isNotEmpty() && (identity[2].jsonPrimitive.intOrNull ?: -1) >= 0)
            val question = string("question"); val answer = string("answer")
            QuestionReply(id, question.take(2048), answer.take(16000), question.length > 2048 || answer.length > 16000)
        }
        if (replies.any { it.truncated }) message else message.copy(text = replies.joinToString("\n\n") { it.answer }, questionReplies = replies)
    }.getOrDefault(message)
}

internal fun historyQuestionAnswer(state: ScreenState, turnId: String, questionId: String): String? {
    val messages = state.history?.turns.orEmpty().flatMap { it.messages } + (state.timelines.values + state.historyGroups.values).flatMap { window -> window.page?.events.orEmpty().mapNotNull { it.message } }
    val sourceAnswer = messages.flatMap { questionHistoryMessage(it).questionReplies }.lastOrNull { it.questionId == questionId }?.answer
    return sourceAnswer
        ?: state.questionAnswerReceipts.lastOrNull { it.turnId == turnId && it.questionId == questionId }?.answer
        ?: state.questions?.takeIf { it.threadId == state.selectedId }?.questions?.find { it.turnId == turnId && it.id == questionId }?.answer
}
