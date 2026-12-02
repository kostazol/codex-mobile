package dev.codex.mobile

import androidx.annotation.PluralsRes
import androidx.annotation.StringRes
import androidx.compose.runtime.Composable
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource

/** Translate owned presentation only; source state and unknown values stay intact. */
@Composable internal fun disclosureDescription(expanded: Boolean): String =
    stringResource(if (expanded) R.string.semantic_expanded else R.string.semantic_collapsed)

@Composable internal fun editorLayoutDescription(expanded: Boolean): String =
    stringResource(if (expanded) R.string.semantic_expanded else R.string.semantic_compact)

@Composable internal fun observedDescription(current: Boolean, @StringRes saved: Int = R.string.semantic_saved): String =
    stringResource(if (current) R.string.semantic_current else saved)

@Composable internal fun semanticCount(@PluralsRes resource: Int, count: Int): String =
    pluralStringResource(resource, count, count)

@Composable internal fun protocolStateDescription(value: String?): String = when (value) {
    "running" -> stringResource(R.string.semantic_running)
    "waiting" -> stringResource(R.string.semantic_waiting)
    "idle" -> stringResource(R.string.semantic_idle)
    "completed" -> stringResource(R.string.semantic_completed)
    "failed" -> stringResource(R.string.semantic_failed)
    "queued" -> stringResource(R.string.semantic_queued)
    "dispatching" -> stringResource(R.string.semantic_dispatching)
    "uncertain" -> stringResource(R.string.semantic_uncertain)
    "unknown" -> stringResource(R.string.semantic_unknown)
    "started" -> stringResource(R.string.semantic_started)
    "updated" -> stringResource(R.string.semantic_updated)
    "interrupted" -> stringResource(R.string.semantic_interrupted)
    "message" -> stringResource(R.string.semantic_message)
    "activity" -> stringResource(R.string.semantic_activity)
    "reasoning" -> stringResource(R.string.semantic_reasoning)
    "plan" -> stringResource(R.string.semantic_plan)
    "tool" -> stringResource(R.string.semantic_tool)
    null -> stringResource(R.string.semantic_unknown)
    else -> value
}

@Composable internal fun historyFreshnessDescription(value: String): String = when (value) {
    "Up to date" -> stringResource(R.string.ui_up_to_date)
    "Saved snapshot" -> stringResource(R.string.ui_saved_snapshot)
    "Offline · saved view" -> stringResource(R.string.ui_offline_saved)
    "Unavailable · saved view" -> stringResource(R.string.semantic_unavailable_saved)
    else -> value
}
