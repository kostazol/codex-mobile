package dev.codex.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp

@Composable internal fun ComposerPermissionControl(state: ComposerSettingsUiState, controller: ComposerSettingsUiActions, editable: Boolean) {
    var permissionMenuOpen by rememberSaveable(state.selectedId, state.queueEdit?.contextId) { mutableStateOf(false) }
    val observed = state.composer?.permissions
    val queued = state.queueEdit?.item?.message
    val selected = if (queued != null) queued.permission ?: observed?.current else state.selectedPermission ?: observed?.current
    val current = observed?.current
    val known = observed?.known == true
    val choices = observed?.available.orEmpty().filter { it in PERMISSION_PRESETS }.distinct()
    val canPick = editable && known && observed?.canSelect == true
    val label = if (state.newDraft && state.selectedPermission == null)
        stringResource(R.string.composer_permission_keep_current) else permissionLabel(selected)
    val scroll = rememberScrollState()
    BackHandler(permissionMenuOpen) { permissionMenuOpen = false }
    Box {
        IconButton(onClick = { permissionMenuOpen = true; if (state.sessionConnect) controller.connectComposer() }, enabled = editable || queued != null,
            modifier = Modifier.testTag("permission-picker").semantics { stateDescription = label }) {
            ComposerIcon(ChatGlyph.Shield, stringResource(R.string.composer_permissions) + ": " + label,
                tint = if (selected == "full-access") MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (permissionMenuOpen) ComposerSettingsPopup(onDismiss = { permissionMenuOpen = false }, scroll = scroll, tag = "permission-settings-menu", alignEnd = false) {
            if (queued != null) Text(stringResource(R.string.composer_permission_queued), style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(16.dp))
            else if (!known || observed?.canSelect != true) Text(observed?.unavailableReason?.let { userErrorText(it) } ?: stringResource(R.string.composer_permission_unavailable),
                style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(16.dp))
            val rows = (listOfNotNull(current?.takeIf { it !in choices }, selected?.takeIf { it != current && it !in choices }) + choices).distinct()
            rows.forEach { value ->
                // Restoring the source choice clears local intent without writing
                // an opaque custom profile back to the execution owner.
                val restoreCurrent = value == current && state.selectedPermission != null && known
                DropdownMenuItem(text = { Column {
                    Text(permissionLabel(value), style = MaterialTheme.typography.bodyLarge)
                    Text(permissionDescription(value), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                } }, contentPadding = PaddingValues(horizontal = 24.dp, vertical = 10.dp),
                    onClick = { controller.permission(if (value == current) null else value); permissionMenuOpen = false },
                    enabled = queued == null && (canPick && value in choices || editable && restoreCurrent),
                    trailingIcon = if (value == selected) ({ ChatIcon(ChatGlyph.Check, stringResource(R.string.ui_selected)) }) else null,
                    modifier = Modifier.testTag("permission-$value"))
            }
            if (state.selectedPermission != null && (!known || state.newDraft) && queued == null) DropdownMenuItem(text = { Text(stringResource(R.string.composer_permission_keep_current)) },
                onClick = { controller.permission(null); permissionMenuOpen = false }, enabled = editable, modifier = Modifier.testTag("permission-inherit"))
            if (queued == null && (!known || observed?.canSelect != true)) DropdownMenuItem(text = { Text(stringResource(R.string.composer_settings_refresh)) },
                onClick = controller::connectComposer, enabled = !state.composerBusy, modifier = Modifier.testTag("permission-refresh"))
        }
    }
}

@Composable internal fun permissionLabel(value: String?): String = stringResource(when (value) {
    "default" -> R.string.composer_permission_default
    "auto-review" -> R.string.composer_permission_auto_review
    "read-only" -> R.string.composer_permission_read_only
    "full-access" -> R.string.composer_permission_full_access
    "custom" -> R.string.composer_permission_custom
    else -> R.string.composer_permission_unknown
})

@Composable private fun permissionDescription(value: String): String = stringResource(when (value) {
    "default" -> R.string.composer_permission_default_description
    "auto-review" -> R.string.composer_permission_auto_review_description
    "read-only" -> R.string.composer_permission_read_only_description
    "full-access" -> R.string.composer_permission_full_access_description
    else -> R.string.composer_permission_custom_description
})
