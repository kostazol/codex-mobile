package dev.codex.mobile

import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp

@Composable internal fun ProjectSearchField(query: String, change: (String) -> Unit) {
    TextField(query, change, singleLine = true,
        placeholder = { Text(stringResource(R.string.ui_search_projects)) },
        leadingIcon = { ChatIcon(ChatGlyph.Search) },
        trailingIcon = {
            if (query.isNotEmpty()) IconButton(onClick = { change("") },
                modifier = Modifier.testTag("clear-project-search")) {
                ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_clear_project_search))
            }
        }, shape = RoundedCornerShape(28.dp),
        colors = TextFieldDefaults.colors(focusedIndicatorColor = Color.Transparent, unfocusedIndicatorColor = Color.Transparent,
            focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer, unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer),
        modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp)
            .testTag("project-search"))
}

@Composable internal fun projectPinLabel(project: Project, pinned: Boolean): String =
    stringResource(if (pinned) R.string.overview_unpin_project else R.string.overview_pin_project, project.name)
