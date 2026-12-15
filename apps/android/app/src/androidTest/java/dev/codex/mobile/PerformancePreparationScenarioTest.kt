package dev.codex.mobile

import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import kotlinx.coroutines.runBlocking
import org.junit.Before
import org.junit.Rule
import org.junit.Test

/** Real UI/disk preparation outside the separate Macrobenchmark measurements. */
class PerformancePreparationScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Before fun openSavedConversation() = compose.openRetainedChat()

    @Test fun preparedConversationPersistsTheLatestReadingPosition() {
        compose.waitUntil(15_000) {
            runCatching { compose.onNodeWithTag("history-list").fetchSemanticsNode().config[SemanticsProperties.StateDescription].endsWith("Up to date") }.getOrDefault(false)
        }
        if (compose.onAllNodesWithTag("scroll-to-latest").fetchSemanticsNodes().isNotEmpty()) {
            compose.onNodeWithTag("scroll-to-latest").assertIsEnabled().performClick()
        }
        compose.onNodeWithText("Result 35: the example change is ready for review.").assertIsDisplayed()
        compose.waitUntil(5_000) {
            val saved = runBlocking { EncryptedStore(compose.activity).load() }
            val position = saved.historyPositions["chat-01"]
            saved.selectedId == "chat-01" && position != null && position.followLatest && position.index == 0 && position.offset == 0
        }
    }
}
