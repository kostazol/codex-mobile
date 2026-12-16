package dev.codex.mobile

import android.content.res.Configuration
import androidx.compose.material3.Surface
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import java.util.Locale
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class MessageEditScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun russianEditConfirmationReplacesHistoryAndPreservesTheComposerDraft() {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val configuration = Configuration(base.resources.configuration).apply { setLocale(Locale.forLanguageTag("ru-RU")) }
        val resources = base.createConfigurationContext(configuration).resources
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val id = "reference-chat"
        fun turn(turnId: String, vararg messages: Message) = Turn(turnId, "completed", messages = messages.toList(),
            outline = TimelinePage(1, id, turnId, messages.map { TimelineEvent(it.id, "message", message = it) },
                revision = "outline-$turnId", observedAt = 1, grouped = true))
        val original = Message("user-old", "user", "Original prompt", editableStart = true)
        val older = turn("turn-old", original, Message("answer-old", "assistant", "Original answer"))
        val later = turn("turn-later", Message("later-answer", "assistant", "Later answer"))
        val replacement = turn("turn-replacement", Message("user-new", "user", "Corrected prompt", editableStart = true))
        val requested = CompletableDeferred<MessageEditRequest>()
        val acknowledge = CompletableDeferred<Unit>()
        val delegate = ComposerReferenceApi()
        val store = object : PrivateStore {
            var value = SavedState(serverUrl = "https://edit.example.invalid", session = delegate.session,
                selectedId = id, drafts = mapOf(id to "Independent composer draft"))
            override suspend fun load(): SavedState = value
            override suspend fun save(value: SavedState) { this.value = value }
        }
        var turns = listOf(older, later)
        var historyRevision = "history-before-edit"
        val api = object : MobileApi by delegate {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> =
                Reply(HistoryPage(1, id, turns, revision = historyRevision, observedAt = 1))
            override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> =
                Reply(ActivityPage(1, id, turns.last().id, "unknown", emptyList(), revision = "cold-edit-${turns.last().id}",
                    observedAt = 1, canEditMessages = true))
            override suspend fun messageEditPreview(token: String, id: String, turnId: String, messageId: String): MessageEditPreview {
                assertEquals("reference-chat", id)
                assertEquals(older.id, turnId)
                assertEquals(original.id, messageId)
                return MessageEditPreview("native-edit-revision", 1)
            }
            override suspend fun editMessage(token: String, id: String, body: MessageEditRequest): CommandResult {
                assertEquals("reference-chat", id)
                assertEquals(SavedMessageEdit(older.id, original.id, "Corrected prompt", "uncertain"), store.value.messageEdits[id])
                check(requested.complete(body))
                acknowledge.await()
                turns = listOf(replacement)
                historyRevision = "history-after-edit"
                return CommandResult(body.operationId, "accepted", "edit_message")
            }
        }
        val controller = MobileController({ api }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.runOnIdle { controller.foreground() }
            compose.waitUntil(5000) { controller.state.value.history?.revision == "history-before-edit" && controller.state.value.activityCurrent }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                CompositionLocalProvider(LocalResources provides resources, LocalConfiguration provides configuration) {
                    ChatTheme("dark") {
                        Surface {
                            key(state.historyResetGeneration) { HistoryScreen(state, controller, 0.dp) }
                            state.messageEdit?.takeIf { it.visible }?.let {
                                MessageEditDialog(it, controller, controller.canSaveMessageEdit(it.contextId))
                            }
                        }
                    }
                }
            }
            val pencil = "history-edit-${original.id}"
            compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag(pencil))
            compose.onNodeWithTag(pencil).assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.messageEdit?.preview != null }
            compose.onNodeWithText("Редактировать отправленное сообщение").assertIsDisplayed()
            compose.onNodeWithText("Из чата будет удалён 1 последующий ход.").assertIsDisplayed()
            compose.onNodeWithText("Сообщение будет заменено, и Codex заново ответит на него. Изменения, уже внесённые в файлы, сохранятся.").assertIsDisplayed()
            compose.onNodeWithTag("edit-message-text").performTextReplacement("Corrected prompt")
            compose.onNodeWithTag("edit-message-save").assertTextEquals("Сохранить и запустить снова").assertIsEnabled().performClick()
            compose.waitUntil(5000) { requested.isCompleted }
            compose.runOnIdle {
                assertEquals(listOf(older, later), controller.state.value.history!!.turns)
                assertEquals("Independent composer draft", controller.state.value.draft)
                acknowledge.complete(Unit)
            }
            compose.waitUntil(5000) { controller.state.value.history?.turns == listOf(replacement) }
            compose.onNodeWithTag("edit-message-dialog").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent composer draft")
            compose.onNodeWithText("Later answer").assertDoesNotExist()
            val body = runBlocking { requested.await() }
            assertEquals(older.id, body.turnId)
            assertEquals(original.id, body.messageId)
            assertEquals("native-edit-revision", body.revision)
            assertEquals("Corrected prompt", body.text)
            assertTrue(delegate.sent.isEmpty())
        } finally {
            controller.background()
            scope.cancel()
        }
    }
}
