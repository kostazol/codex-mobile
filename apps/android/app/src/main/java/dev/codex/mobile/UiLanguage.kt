package dev.codex.mobile

import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource

/** Keep controller observation sentinels stable; localize only their presentation. */
@Composable internal fun localizedFreshness(value: String): String = when (value) {
    "Offline · saved view" -> stringResource(R.string.ui_offline_saved)
    "Up to date" -> stringResource(R.string.ui_up_to_date)
    "Saved snapshot" -> stringResource(R.string.ui_saved_snapshot)
    "Connecting…" -> stringResource(R.string.ui_connecting)
    "Updating…" -> stringResource(R.string.ui_updating)
    else -> value
}
