package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringArrayResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import java.time.DayOfWeek
import java.time.format.TextStyle
import java.util.UUID
import kotlinx.coroutines.CancellationException

private val week = listOf("MO", "TU", "WE", "TH", "FR", "SA", "SU")
internal enum class TaskFrequency { Weekly, Hourly, Original }

// Match the PC validator's UTF-16 limits, including supplementary characters.
internal fun validScheduledTaskName(value: String) =
    value.isNotBlank() && value.length <= 120 && value.none(Char::isISOControl)

internal fun validScheduledTaskPrompt(value: String) =
    value.isNotBlank() && value.length <= 10_000 && '\u0000' !in value

private fun String.number(range: IntRange): Int? =
    takeIf { length in 1..2 && all { it in '0'..'9' } }?.toIntOrNull()?.takeIf { it in range }

/** Preserve the exact Desktop rule until the user actually changes its timing. */
internal data class TaskScheduleForm(
    val frequency: TaskFrequency = TaskFrequency.Weekly,
    val days: Set<String> = week.toSet(),
    val hour: String = "09",
    val minute: String = "00",
    val interval: String = "1"
) {
    private fun standardRule(): String? {
        return when (frequency) {
            TaskFrequency.Original -> null
            TaskFrequency.Hourly -> "FREQ=HOURLY;INTERVAL=${interval.number(1..24) ?: return null}"
            TaskFrequency.Weekly -> {
                if (days.isEmpty() || !week.containsAll(days)) return null
                val selected = week.filter { it in days }.joinToString(",")
                "FREQ=WEEKLY;BYDAY=$selected;BYHOUR=${hour.number(0..23) ?: return null};BYMINUTE=${minute.number(0..59) ?: return null}"
            }
        }
    }

    fun rule(original: String?): String? {
        if (frequency == TaskFrequency.Original) return original
        val candidate = standardRule() ?: return null
        return if (original != null && parse(original).standardRule() == candidate) original else candidate
    }

    companion object {
        fun parse(rule: String): TaskScheduleForm {
            val custom = TaskScheduleForm(TaskFrequency.Original)
            val fields = mutableMapOf<String, String>()
            for (part in rule.removePrefix("RRULE:").split(';')) {
                val key = part.substringBefore('=')
                val value = part.substringAfter('=', "")
                if (value.isEmpty() || fields.put(key, value) != null) return custom
            }
            val frequency = fields.remove("FREQ")
            val interval = (fields.remove("INTERVAL") ?: "1").number(1..24) ?: return custom
            if (frequency == "HOURLY" && fields.isEmpty()) return TaskScheduleForm(TaskFrequency.Hourly, interval = interval.toString())
            if (frequency != "WEEKLY" || interval != 1) return custom
            val days = fields.remove("BYDAY")?.split(',') ?: return custom
            val hour = fields.remove("BYHOUR")?.number(0..23) ?: return custom
            val minute = fields.remove("BYMINUTE")?.number(0..59) ?: return custom
            if (fields.isNotEmpty() || !week.containsAll(days) || days.distinct().size != days.size) return custom
            return TaskScheduleForm(days = days.toSet(), hour = hour.toString().padStart(2, '0'), minute = minute.toString().padStart(2, '0'))
        }
    }
}

@Composable internal fun scheduledTaskScheduleLabel(rule: String): String {
    val form = remember(rule) { TaskScheduleForm.parse(rule) }
    return when (form.frequency) {
        TaskFrequency.Original -> stringResource(R.string.task_custom_schedule)
        TaskFrequency.Hourly -> {
            val hours = form.interval.toInt()
            if (hours == 1) stringResource(R.string.task_every_hour)
            else pluralStringResource(R.plurals.task_interval_hours, hours, hours)
        }
        TaskFrequency.Weekly -> {
            val names = stringArrayResource(R.array.task_weekdays)
            val days = when (form.days) {
                week.toSet() -> stringResource(R.string.task_daily)
                week.take(5).toSet() -> stringResource(R.string.task_weekdays_only)
                else -> week.mapIndexedNotNull { i, day -> names[i].takeIf { day in form.days } }.joinToString(", ")
            }
            stringResource(R.string.task_weekly_at, days, form.hour, form.minute)
        }
    }
}

@Composable private fun ScheduleNumber(value: String, label: Int, tag: String, range: IntRange,
    modifier: Modifier, change: (String) -> Unit) {
    OutlinedTextField(value, { if (it.length <= 2 && it.all { c -> c in '0'..'9' }) change(it) },
        modifier.testTag(tag), label = { Text(stringResource(label)) }, singleLine = true,
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
        isError = value.number(range) == null, shape = RoundedCornerShape(16.dp))
}

@Composable private fun SchedulePicker(form: TaskScheduleForm, original: String?, change: (TaskScheduleForm) -> Unit) {
    val custom = original != null && TaskScheduleForm.parse(original).frequency == TaskFrequency.Original
    if (form.frequency == TaskFrequency.Original) {
        Text(stringResource(R.string.task_preserve_schedule), style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        OutlinedButton(onClick = { change(TaskScheduleForm()) }, modifier = Modifier.testTag("task-replace-schedule")) {
            Text(stringResource(R.string.task_replace_schedule))
        }
        return
    }
    val colors = MaterialTheme.colorScheme
    val weekly = form.frequency == TaskFrequency.Weekly
    Surface(shape = RoundedCornerShape(22.dp), color = colors.surfaceContainerLow) {
        Row(Modifier.fillMaxWidth().padding(4.dp).selectableGroup()) {
            for (type in listOf(TaskFrequency.Weekly, TaskFrequency.Hourly)) {
                val byDay = type == TaskFrequency.Weekly
                val selected = form.frequency == type
                Surface(shape = RoundedCornerShape(18.dp), color = if (selected) colors.surfaceContainerHighest else colors.surfaceContainerLow,
                    modifier = Modifier.weight(1f).clip(RoundedCornerShape(18.dp))
                        .selectable(selected, role = Role.RadioButton) { change(form.copy(frequency = type)) }
                        .testTag(if (byDay) "task-weekly" else "task-hourly")) {
                    Box(Modifier.heightIn(min = 44.dp).padding(horizontal = 8.dp), contentAlignment = Alignment.Center) {
                        Text(stringResource(if (byDay) R.string.task_by_day else R.string.task_by_hour), style = MaterialTheme.typography.labelLarge)
                    }
                }
            }
        }
    }
    if (weekly) {
        val names = stringArrayResource(R.array.task_weekdays)
        val locale = LocalConfiguration.current.locales[0]
        Row(Modifier.fillMaxWidth()) {
            week.forEachIndexed { index, day ->
                val selected = day in form.days
                val name = DayOfWeek.of(index + 1).getDisplayName(TextStyle.FULL_STANDALONE, locale)
                Box(Modifier.weight(1f).heightIn(min = 48.dp).clip(CircleShape)
                    .toggleable(selected, role = Role.Checkbox) {
                        change(form.copy(days = if (it) form.days + day else form.days - day))
                    }.semantics { contentDescription = name }.testTag("task-day-$day"), contentAlignment = Alignment.Center) {
                    Surface(shape = CircleShape, color = if (selected) colors.primary else colors.surfaceContainerLow,
                        contentColor = if (selected) colors.onPrimary else colors.onSurfaceVariant) {
                        Box(Modifier.sizeIn(minWidth = 38.dp, minHeight = 38.dp), contentAlignment = Alignment.Center) {
                            Text(names[index], style = MaterialTheme.typography.labelLarge)
                        }
                    }
                }
            }
        }
        if (form.days.isEmpty()) Text(stringResource(R.string.task_choose_days), color = colors.error, style = MaterialTheme.typography.bodyMedium)
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            ScheduleNumber(form.hour, R.string.task_hour, "task-hour", 0..23, Modifier.weight(1f)) { change(form.copy(hour = it)) }
            ScheduleNumber(form.minute, R.string.task_minute, "task-minute", 0..59, Modifier.weight(1f)) { change(form.copy(minute = it)) }
        }
    } else {
        ScheduleNumber(form.interval, R.string.task_every_hours, "task-interval", 1..24, Modifier.fillMaxWidth()) {
            change(form.copy(interval = it))
        }
    }
    if (custom) TextButton(onClick = { change(TaskScheduleForm(TaskFrequency.Original)) }, modifier = Modifier.testTag("task-keep-schedule")) {
        Text(stringResource(R.string.task_keep_schedule))
    }
}

@Composable private fun TaskProjects(origin: String, controller: MobileController, dismiss: () -> Unit, select: (Project?) -> Unit) {
    var page by remember { mutableStateOf<ProjectPage?>(null) }
    var cursor by remember { mutableStateOf<String?>(null) }
    var generation by remember { mutableIntStateOf(0) }
    var loading by remember { mutableStateOf(true) }
    var failed by remember { mutableStateOf(false) }
    LaunchedEffect(origin, generation) {
        try {
            val next = controller.quickServerProjects(origin, cursor)
            page = if (cursor == null) next else next.copy(projects = (page?.projects.orEmpty() + next.projects).distinctBy { it.id })
        } catch (error: CancellationException) {
            throw error
        } catch (_: Exception) {
            failed = true
        } finally { loading = false }
    }
    AlertDialog(onDismissRequest = dismiss, title = { Text(stringResource(R.string.ui_project)) }, text = {
        LazyColumn(Modifier.fillMaxWidth().heightIn(max = 420.dp).testTag("task-projects")) {
            item {
                TextButton(onClick = { select(null) }, modifier = Modifier.fillMaxWidth().testTag("task-project-none")) {
                    Text(stringResource(R.string.ui_no_project), Modifier.weight(1f))
                }
            }
            items(page?.projects.orEmpty(), key = { it.id }) { row ->
                Text(row.name, modifier = Modifier.fillMaxWidth().clickable { select(row) }.testTag("task-project-${row.id}")
                    .heightIn(min = 48.dp).padding(horizontal = 12.dp, vertical = 12.dp))
            }
            if (loading) item { LinearProgressIndicator(Modifier.fillMaxWidth()) }
            else if (failed) item {
                Text(stringResource(R.string.task_projects_error), color = MaterialTheme.colorScheme.error)
                TextButton(onClick = { cursor = null; failed = false; loading = true; generation++ }, modifier = Modifier.testTag("task-projects-retry")) {
                    Text(stringResource(R.string.ui_retry_loading))
                }
            } else page?.nextCursor?.let { next ->
                item {
                    TextButton(onClick = { cursor = next; loading = true; generation++ }, modifier = Modifier.testTag("task-projects-more")) {
                        Text(stringResource(R.string.ui_more_projects))
                    }
                }
            }
        }
    }, confirmButton = { TextButton(onClick = dismiss) { Text(stringResource(R.string.ui_cancel)) } })
}

@Composable internal fun ScheduledTaskEditor(origin: String, pc: String, controller: MobileController, page: ScheduledTaskDetailPage?,
    busy: Boolean, review: (ScheduledTaskRequest, String?) -> Unit) {
    val task = page?.task
    // Instructions stay in this composition. Do not copy them into the saved instance state.
    var name by remember { mutableStateOf(task?.name.orEmpty()) }
    var prompt by remember { mutableStateOf(page?.prompt.orEmpty()) }
    var form by remember { mutableStateOf(task?.rrule?.let { TaskScheduleForm.parse(it) } ?: TaskScheduleForm()) }
    var active by remember { mutableStateOf(true) }
    var project by remember { mutableStateOf<Project?>(null) }
    var projectsOpen by remember { mutableStateOf(false) }
    if (projectsOpen) TaskProjects(origin, controller, { projectsOpen = false }) { project = it; projectsOpen = false }

    val rule = form.rule(task?.rrule)
    val cleanName = if (task?.name == name) name else name.trim()
    val nameValid = validScheduledTaskName(cleanName)
    val promptValid = validScheduledTaskPrompt(prompt)
    val changed = task == null || cleanName != task.name || page?.prompt != prompt || task.rrule != rule
    val valid = changed && nameValid && promptValid && rule != null
    val colors = MaterialTheme.colorScheme
    val focus = LocalFocusManager.current
    Column(Modifier.fillMaxSize().imePadding().testTag("task-editor")) {
        Column(Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 18.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                ChatIcon(ChatGlyph.Monitor, modifier = Modifier.size(18.dp), tint = colors.secondary)
                Text(pc, style = MaterialTheme.typography.bodyMedium, color = colors.secondary, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            OutlinedTextField(name, { name = it }, modifier = Modifier.fillMaxWidth().testTag("task-name"),
                enabled = !busy, singleLine = true, label = { Text(stringResource(R.string.task_name)) },
                shape = RoundedCornerShape(16.dp), isError = cleanName.isNotEmpty() && !nameValid)
            if (cleanName.isNotEmpty() && !nameValid) Text(
                stringResource(if (cleanName.length > 120) R.string.task_name_limit else R.string.chat_name_invalid),
                style = MaterialTheme.typography.bodyMedium, color = colors.error)
            OutlinedTextField(prompt, { prompt = it }, modifier = Modifier.fillMaxWidth().testTag("task-prompt"),
                enabled = !busy, minLines = 3, maxLines = 9, label = { Text(stringResource(R.string.task_instructions)) },
                shape = RoundedCornerShape(16.dp), isError = prompt.isNotEmpty() && !promptValid)
            if (prompt.length > 10_000) Text(stringResource(R.string.task_prompt_limit), style = MaterialTheme.typography.bodyMedium, color = colors.error)
            Text(stringResource(R.string.task_schedule), modifier = Modifier.padding(top = 6.dp), style = MaterialTheme.typography.titleMedium)
            SchedulePicker(form, task?.rrule) { if (!busy) form = it }
            val preview = rule?.let { scheduledTaskScheduleLabel(it) }
            Text(listOfNotNull(preview, stringResource(R.string.task_pc_time)).joinToString(" · "),
                color = colors.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium)
            if (task == null) {
                HorizontalDivider(color = colors.outlineVariant)
                Row(Modifier.fillMaxWidth().clickable(enabled = !busy) { focus.clearFocus(); projectsOpen = true }
                    .heightIn(min = 48.dp).testTag("task-project"), verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    ChatIcon(ChatGlyph.Folder)
                    Column(Modifier.weight(1f)) {
                        Text(stringResource(R.string.ui_project), color = colors.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
                        Text(project?.name ?: stringResource(R.string.ui_no_project), maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                    ChatIcon(ChatGlyph.ChevronRight, modifier = Modifier.size(16.dp))
                }
                Row(Modifier.fillMaxWidth().toggleable(active, enabled = !busy, role = Role.Switch) { active = it }
                    .testTag("task-enabled"), verticalAlignment = Alignment.CenterVertically) {
                    Text(stringResource(R.string.task_enable), Modifier.weight(1f))
                    Switch(checked = active, onCheckedChange = null, enabled = !busy)
                }
            }
        }
        Button(onClick = {
            if (valid && !busy) {
                focus.clearFocus()
                val operation = UUID.randomUUID().toString()
                val request = if (task == null) ScheduledTaskRequest(operation, "create", name = cleanName, prompt = prompt,
                    rrule = rule, projectId = project?.id, status = if (active) "ACTIVE" else "PAUSED")
                else ScheduledTaskRequest(operation, "update", task.id, task.revision, name = cleanName, prompt = prompt, rrule = rule)
                review(request, project?.name)
            }
        }, enabled = valid && !busy, modifier = Modifier.padding(horizontal = 18.dp, vertical = 12.dp)
            .fillMaxWidth().heightIn(min = 50.dp).testTag("task-save")) {
            Text(stringResource(if (task == null) R.string.task_create else R.string.task_save))
        }
    }
}
