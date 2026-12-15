package dev.codex.mobile

import android.content.res.Resources
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.AndroidComposeTestRule
import androidx.compose.ui.test.junit4.ComposeTestRule

/** A sole saved PC gives the feed its full history without another navigation layer. */
internal fun ComposeTestRule.openOverviewHistory() {
    onNodeWithTag("navigation-drawer").assertIsDisplayed()
    onNodeWithTag("chat-list").assertIsDisplayed()
}

internal fun ComposeTestRule.openRetainedChat() {
    waitUntil(20000) {
        onAllNodesWithTag("quick-chat-close").fetchSemanticsNodes().isNotEmpty() ||
            onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty()
    }
    if (onAllNodesWithTag("quick-chat-close").fetchSemanticsNodes().isNotEmpty()) {
        onNodeWithTag("quick-chat-close").assertIsDisplayed().assertIsEnabled().performClick()
    }
}

internal fun AndroidComposeTestRule<*, MainActivity>.leaveSettingsForChat(resources: Resources = activity.resources) {
    onNodeWithContentDescription(resources.getString(R.string.ui_back_chats))
        .assertIsDisplayed().assertIsEnabled().performClick()
    closeOverview(resources)
}

internal fun ComposeTestRule.closeOverview(@Suppress("UNUSED_PARAMETER") resources: Resources) {
    onNodeWithTag("navigation-drawer").assertIsDisplayed()
    openRetainedChat()
    onNodeWithTag("draft-input").assertIsDisplayed()
}
