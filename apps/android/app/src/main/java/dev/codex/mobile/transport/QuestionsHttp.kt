package dev.codex.mobile

internal suspend fun BridgeTransport.questions(token: String, id: String, revision: String?): Reply<QuestionPage> {
    val result = request(threadRoute(id) + "/questions", token, revision = revision)
    return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<QuestionPage>(result.text).also {
        require(it.schemaVersion == 1 && it.threadId == id && it.questions.size <= 12 && it.questions.all { question -> question.options.size <= 12 })
        require(it.pendingNativeTurnId?.matches(Regex("[a-zA-Z0-9_-]{1,128}")) != false)
        require(it.questions.filter { question -> question.choicesOnly }.all { question ->
            question.options.isNotEmpty() && question.options.all { option -> option.isNotBlank() && option.length <= 4000 } &&
                question.options.distinct().size == question.options.size
        })
    })
}

internal suspend fun BridgeTransport.observeQuestions(token: String, id: String, turnId: String) {
    require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
    val result = request(threadRoute(id) + "/questions/observe", token, body = mapOf("turnId" to turnId),
        budget = HttpBudget.Command, responseBytes = 4096)
    if (result.status != 204) throw ApiFailure(502, "The PC server did not confirm question observation.")
}

internal suspend fun BridgeTransport.answer(token: String, id: String, body: AnswerRequest): CommandResult =
    WireJson.decodeFromString(request(threadRoute(id) + "/questions/respond", token, jsonBody = WireJson.encodeToString(body), budget = HttpBudget.Command).text)
