package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import kotlinx.coroutines.flow.StateFlow

@Composable internal fun DesktopApplicationSettingsRoute(states: StateFlow<DesktopApplicationUiState>, actions: DesktopApplicationUiActions) {
    val state by states.collectAsStateWithLifecycle()
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle, actions) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_START) actions.refresh()
            if (event == Lifecycle.Event.ON_STOP) actions.stop()
        }
        lifecycle.addObserver(observer)
        if (lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) actions.refresh()
        onDispose { lifecycle.removeObserver(observer); actions.stop() }
    }
    DesktopApplicationSettings(state, actions)
}

@Composable internal fun DesktopApplicationSettings(state: DesktopApplicationUiState, actions: DesktopApplicationUiActions) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(stringResource(R.string.desktop_application_title), style = MaterialTheme.typography.titleMedium)
        val message = when {
            state.uncertain -> R.string.desktop_application_uncertain
            state.error -> R.string.desktop_application_unavailable
            state.status?.supported == false -> R.string.desktop_application_unsupported
            state.status?.running == true -> R.string.desktop_application_running
            state.requested -> R.string.desktop_application_requested
            state.status?.running == false -> R.string.desktop_application_stopped
            state.busy -> R.string.desktop_application_checking
            else -> R.string.desktop_application_unavailable
        }
        Text(stringResource(message), style = MaterialTheme.typography.bodyMedium, modifier = Modifier.testTag("desktop-status"))
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = actions::refresh, enabled = !state.busy, modifier = Modifier.testTag("desktop-refresh")) { Text(stringResource(R.string.ui_refresh)) }
            if (state.status?.supported == true) Button(onClick = actions::start,
                enabled = !state.busy && !state.error && !state.uncertain && state.status.canStart, modifier = Modifier.testTag("desktop-start")) { Text(stringResource(R.string.desktop_application_start)) }
        }
    }
}
