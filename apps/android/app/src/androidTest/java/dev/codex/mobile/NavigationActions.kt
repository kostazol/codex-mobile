package dev.codex.mobile

import android.content.res.Resources
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.AndroidComposeTestRule
import androidx.compose.ui.test.junit4.ComposeTestRule

/** The overview only previews recent conversations. Open History for the full, paged catalog. */
internal fun ComposeTestRule.openOverviewHistory() {
    onNodeWithTag("navigation-drawer").assertIsDisplayed()
    onNodeWithTag("drawer-chats").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
    onNodeWithTag("chat-list").assertIsDisplayed()
}

internal fun AndroidComposeTestRule<*, MainActivity>.leaveSettingsForChat(resources: Resources = activity.resources) {
    onNodeWithContentDescription(resources.getString(R.string.ui_back_chats))
        .assertIsDisplayed().assertIsEnabled().performClick()
    closeOverview(resources)
}

internal fun ComposeTestRule.closeOverview(resources: Resources) {
    onNodeWithTag("navigation-drawer").assertIsDisplayed()
    onNodeWithContentDescription(resources.getString(R.string.ui_close_chats))
        .assertIsDisplayed().assertIsEnabled().performClick()
    onNodeWithTag("draft-input").assertIsDisplayed()
}
