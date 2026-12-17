package dev.codex.mobile

import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ComposerPredictionScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun tappingPredictionInsertsEditableDraftWithoutSending() {
        val reference = ComposerReferenceApi()
        val capabilities = reference.session.capabilities.copy(composerPredictions = true)
        val session = reference.session.copy(capabilities = capabilities)
        val suggestion = "Check the final result."
        val requests = mutableListOf<Pair<String, String>>()
        val api = object : MobileApi by reference {
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
            override suspend fun activity(token: String, id: String, revision: String?) =
                Reply(ActivityPage(1, id, "source-turn", "idle", emptyList(), revision = "activity", observedAt = 1))
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) =
                Reply(HistoryPage(1, id, listOf(Turn("source-turn", "completed",
                    messages = listOf(Message("result", "assistant", "Synthetic result")))),
                    revision = "history", observedAt = 1))
            override suspend fun composerPrediction(token: String, id: String, turnId: String): ComposerPrediction {
                requests += id to turnId
                return ComposerPrediction(turnId, suggestion)
            }
        }
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://reference.invalid", session = session, selectedId = "reference-chat")
            override suspend fun load() = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(state, controller) }
            }
            compose.waitUntil(5000) { controller.state.value.activityCurrent && controller.state.value.history != null }
            compose.runOnIdle { assertTrue(requests.isEmpty()) }
            compose.openRetainedChat()

            val proposal = compose.onNodeWithTag("composer-prediction", useUnmergedTree = true)
            compose.waitUntil(5000) {
                compose.onAllNodesWithTag("composer-prediction", useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty()
            }
            proposal.assertIsDisplayed().assertTextEquals(suggestion).assertHasClickAction().assertIsEnabled()
                .performTouchInput { click() }
            compose.onNodeWithTag("draft-input").assertTextEquals(suggestion).performTextReplacement("Review my edited request.")
            proposal.assertDoesNotExist()
            compose.waitUntil(5000) { store.value.drafts["reference-chat"] == "Review my edited request." }
            compose.runOnIdle {
                assertEquals(listOf("reference-chat" to "source-turn"), requests)
                assertTrue(reference.sent.isEmpty())
            }
        } finally {
            compose.runOnIdle { controller.background(); scope.cancel() }
        }
    }
}
