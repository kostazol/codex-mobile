package dev.codex.mobile

import androidx.activity.compose.setContent
import androidx.compose.runtime.Composable
import androidx.compose.ui.test.junit4.AndroidComposeTestRule
import androidx.compose.ui.test.junit4.ComposeContentTestRule

/** Render synthetic state in the production Activity, without shipping a test host. */
internal fun ComposeContentTestRule.setFixtureContent(content: @Composable () -> Unit) {
    val host = (this as AndroidComposeTestRule<*, *>).activity
    runOnUiThread { host.setContent(content = content) }
    waitForIdle()
}
