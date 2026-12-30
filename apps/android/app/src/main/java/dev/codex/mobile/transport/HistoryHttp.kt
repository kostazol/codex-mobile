package dev.codex.mobile

import kotlinx.coroutines.withContext

internal suspend fun BridgeTransport.activity(token: String, id: String, revision: String?): Reply<ActivityPage> {
    val result = request(threadRoute(id) + "/activity?view=compact", token, revision = revision)
    return if (result.unchanged) Reply(notModified = true) else withContext(computationDispatcher) { Reply(WireJson.decodeFromString<ActivityPage>(result.text).also {
        require(it.schemaVersion == 1 && it.threadId == id && it.items.isEmpty() && !it.truncated && result.text.toByteArray(Charsets.UTF_8).size <= 64 * 1024) {
            "The PC returned an invalid compact activity page."
        }
        it.failure?.let { failure ->
            require(failure.turnId == it.turnId && failure.turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
        }
        require(it.participants.size <= 20 && it.participants.all { participant -> participant.agent.parentThreadId == id && participant.agent.id != id && participant.agent.readOnly })
    }) }
}

internal suspend fun BridgeTransport.timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
    require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
    val result = request(threadRoute(id) + "/turns/$turnId/events?view=desktop", token, cursor = cursor, revision = revision, responseBytes = HISTORY_RESPONSE_BYTES)
    return if (result.unchanged) Reply(notModified = true) else withContext(computationDispatcher) {
        Reply(WireJson.decodeFromString<TimelinePage>(result.text).also { validateTimeline(it, id, turnId); require(it.grouped && it.groupId == null) })
    }
}

internal suspend fun BridgeTransport.historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> {
    require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && groupId.matches(Regex("[a-f0-9]{64}")))
    val result = request(threadRoute(id) + "/turns/$turnId/groups/$groupId", token, cursor = cursor, responseBytes = HISTORY_RESPONSE_BYTES)
    return withContext(computationDispatcher) {
        Reply(WireJson.decodeFromString<TimelinePage>(result.text).also { validateTimeline(it, id, turnId); require(it.grouped && it.groupId == groupId) })
    }
}

internal suspend fun BridgeTransport.history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
    val result = request(threadRoute(id) + "/turns?view=desktop", token, cursor = cursor, revision = revision, responseBytes = HISTORY_RESPONSE_BYTES)
    return if (result.unchanged) Reply(notModified = true) else withContext(computationDispatcher) { Reply(WireJson.decodeFromString<HistoryPage>(result.text).also { page ->
        require(page.schemaVersion == 1 && page.threadId == id && page.turns.size <= 10)
        page.turns.forEach { turn ->
            val outline = requireNotNull(turn.outline) { "The PC returned a turn without its history outline." }
            require(outline.grouped && outline.groupId == null && turn.activity.isEmpty() && !turn.activityTruncated) {
                "The PC returned an invalid grouped history turn."
            }
            validateTimeline(outline, id, turn.id)
            turn.messages.forEach(::validateMessageAttachments)
        }
    }) }
}

internal suspend fun BridgeTransport.subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> {
    val result = request(threadRoute(id) + "/subagents", token, cursor = cursor, revision = revision)
    return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<SubagentPage>(result.text).also {
        require(it.schemaVersion == 1 && it.threadId == id && it.agents.size <= 20 && result.text.toByteArray(Charsets.UTF_8).size <= 64 * 1024)
        require(it.agents.all { agent -> agent.parentThreadId == id && agent.id != id && agent.readOnly })
    })
}

internal suspend fun BridgeTransport.activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> {
    val result = request(threadRoute(id) + "/activity/detail", token, revision = revision, turnId = turnId, itemId = itemId)
    return if (result.unchanged) Reply(notModified = true) else Reply(WireJson.decodeFromString<ActivityDetail>(result.text).also {
        require(it.schemaVersion == 1 && it.threadId == id && it.turnId == turnId && it.itemId == itemId && result.text.toByteArray(Charsets.UTF_8).size <= 64 * 1024)
    })
}
