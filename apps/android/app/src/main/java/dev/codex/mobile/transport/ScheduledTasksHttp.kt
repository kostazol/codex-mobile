package dev.codex.mobile

internal suspend fun BridgeTransport.scheduledTasks(token: String): ScheduledTaskList =
    WireJson.decodeFromString<ScheduledTaskList>(request("/v1/automations", token, responseBytes = 1024 * 1024).text).also { list ->
        require(list.tasks.size <= 256 && list.tasks.all { validScheduledId(it.id) } &&
            list.tasks.distinctBy { it.id }.size == list.tasks.size)
    }

internal suspend fun BridgeTransport.scheduledTask(token: String, id: String, cursor: String?): ScheduledTaskDetailPage {
    require(validScheduledId(id))
    val page = WireJson.decodeFromString<ScheduledTaskDetailPage>(
        request("/v1/automations/$id", token, cursor = cursor, responseBytes = 512 * 1024).text)
    require(page.task.id == id && page.runs.size <= 20 && page.runs.all {
        validScheduledId(it.chat.id) && it.chat.automationId == id
    })
    return page
}

internal suspend fun BridgeTransport.changeScheduledTask(token: String, request: ScheduledTaskRequest): CreateThreadResult {
    val response = this.request("/v1/automations", token, jsonBody = WireJson.encodeToString(request), budget = HttpBudget.Command)
    val result = WireJson.decodeFromString<CreateThreadResult>(response.text)
    val run = request.action == "run"
    require(result.operationId == request.operationId && result.status in setOf("accepted", "uncertain"))
    require(result.action == (if (run) "create" else "settings"))
    if (run && result.status == "accepted") require(result.thread?.let {
        validScheduledId(it.id) && it.automationId == request.taskId
    } == true)
    return result
}
