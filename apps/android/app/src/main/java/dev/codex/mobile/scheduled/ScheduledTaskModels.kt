package dev.codex.mobile

import kotlinx.serialization.Serializable

@Serializable data class ScheduledTask(
    val id: String, val name: String, val kind: String, val status: String, val rrule: String, val revision: String,
    val projectId: String? = null, val model: String? = null, val reasoningEffort: String? = null,
    val nextRunAt: Long? = null, val lastRunAt: Long? = null, val runCount: Int = 0,
    val canEdit: Boolean = false, val canRun: Boolean = false
)

@Serializable data class ScheduledTaskList(val tasks: List<ScheduledTask>, val timeZone: String, val canCreate: Boolean)
@Serializable data class ScheduledRun(val chat: Chat, val status: String, val createdAt: Long, val manual: Boolean = false)
@Serializable data class ScheduledTaskDetailPage(
    val task: ScheduledTask, val prompt: String, val runs: List<ScheduledRun>, val timeZone: String, val nextCursor: String? = null
)

@Serializable data class ScheduledTaskRequest(
    val operationId: String, val action: String, val taskId: String? = null, val revision: String? = null,
    val name: String? = null, val prompt: String? = null, val rrule: String? = null, val projectId: String? = null,
    val model: String? = null, val reasoningEffort: String? = null, val status: String? = null
)

internal fun scheduledTasksUnavailable(): Nothing = throw ApiFailure(501, "Scheduled tasks require an updated PC backend.")
internal fun validScheduledId(id: String) = id.matches(Regex("[a-zA-Z0-9_-]{1,128}"))
