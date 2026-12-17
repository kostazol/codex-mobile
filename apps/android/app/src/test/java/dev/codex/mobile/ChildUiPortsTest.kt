package dev.codex.mobile

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class ChildUiPortsTest {
    @Test fun aRetainedDictationPortReadsTheCurrentConnectionAndEditorWithoutRecomposition() = runTest {
        val first = VoiceBoundaryApi("first"); val second = VoiceBoundaryApi("second")
        val disk = WriteBoundaryStore(SavedState(serverUrl = "https://first.example.invalid", session = first.session, selectedId = "shared-chat"))
        val c = MobileController({ if (it.contains("second")) second else first }, disk, backgroundScope,
            captureFactory = { ReadyVoiceCapture() }) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent()
            val actions = c.dictationUiActions; val old = actions.currentDictationUi()
            c.beginQueueEdit("queued-row"); runCurrent()
            val edit = actions.currentDictationUi().queueEdit!!
            actions.startMainDictation(); runCurrent()
            assertEquals(DictationTarget("shared-chat", queueItemId = edit.itemId, queueEditContextId = edit.contextId), actions.currentDictationUi().recordedTarget)
            actions.finishRecordedDictation(); runCurrent()
            assertEquals("Queued request Reviewed words", c.state.value.queueEdit?.text)
            assertTrue(first.sends.isEmpty()); assertTrue(first.changes.isEmpty())
            c.logout(); runCurrent(); c.pair("https://second.example.invalid", "synthetic-enrollment"); runCurrent(); c.select("shared-chat"); runCurrent()
            assertSame(actions, c.dictationUiActions)
            val fresh = actions.currentDictationUi()
            assertNotEquals(old.connection, fresh.connection); assertEquals("first-account", old.connection.accountEpoch)
            assertEquals("second-account", fresh.connection.accountEpoch); assertNull(fresh.queueEdit); assertNull(fresh.recordedTarget)
            c.draft("New main draft"); actions.startMainDictation(); runCurrent(); actions.finishRecordedDictation(); runCurrent()
            assertEquals("New main draft Reviewed words", c.state.value.draft); assertTrue(second.sends.isEmpty())
        } finally { c.background(); runCurrent() }
    }

    @Test fun narrowDictationErrorsKeepTheExactQuestionAndQueueTarget() = runTest {
        val api = object : WriteBoundaryApi(voiceSession("owner").copy(capabilities = voiceSession("owner").capabilities.copy(questions = true))) {
            override suspend fun questions(token: String, id: String, revision: String?) = Reply(QuestionPage(1, id,
                listOf(Question("question", "turn", "Synthetic question", emptyList())), revision = "questions", observedAt = 1000, canAnswer = true))
        }
        val c = MobileController({ api }, WriteBoundaryStore(SavedState(serverUrl = "https://owner.example.invalid", session = api.session, selectedId = "shared-chat")), backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.draft("Independent main draft")
            c.dictationUiActions.recordedDictationError("Synthetic microphone refusal", "question", "turn")
            assertEquals(DictationTarget("shared-chat", "question", "turn"), c.state.value.recordedDictation?.target)
            c.dictationUiActions.cancelRecordedDictation(); c.beginQueueEdit("queued-row"); runCurrent()
            val edit = c.state.value.queueEdit!!
            c.dictationUiActions.recordedDictationError("Synthetic queue microphone refusal", queueItemId = edit.itemId, queueEditContextId = edit.contextId)
            assertEquals(DictationTarget("shared-chat", queueItemId = edit.itemId, queueEditContextId = edit.contextId), c.state.value.recordedDictation?.target)
            assertEquals("Independent main draft", c.state.value.draft); assertTrue(api.sends.isEmpty()); assertTrue(api.changes.isEmpty())
        } finally { c.background(); runCurrent() }
    }

    @Test fun mediaProjectionResolvesOnlyTheSelectedPreviewAndRetainsItsExactBody() {
        val attachment = MessageAttachment("file", "native-item", "note.txt", "file", "text/plain", true)
        val target = MessageMediaTarget("chat", "turn", "message", "file")
        val body = MessageMediaBody("Synthetic file".toByteArray(), "text/plain")
        val entries = mapOf(target to MessageMediaState(body = body))
        val state = ScreenState(serverUrl = "https://owner.example.invalid", session = writeSession("owner"), selectedId = "chat", theme = "light",
            history = HistoryPage(1, "chat", listOf(Turn("turn", "completed", messages = listOf(Message("message", "user", "Read", attachments = listOf(attachment))))), revision = "history", observedAt = 1000),
            messageMedia = entries, mediaPreview = target, mediaActive = true)
        assertNull(state.messageMediaUi().previewAttachment)
        val projection = state.messageMediaUi(includePreview = true)
        assertEquals(attachment, projection.previewAttachment); assertSame(entries, projection.messageMedia); assertSame(body, projection.messageMedia[target]?.body)
        assertEquals(target, projection.mediaPreview); assertTrue(projection.mediaActive); assertEquals("light", projection.theme)
        assertNull(state.copy(selectedId = "other").messageMediaUi(includePreview = true).previewAttachment)
        assertEquals("owner-account", projection.owner.connection.accountEpoch)
    }

    @Test fun mediaPortRoutesReadPreviewReleaseAndNavigationWithoutACommand() = runTest {
        val attachment = MessageAttachment("image", "native-item", "image.png", "image", "image/png", true)
        val reads = mutableListOf<List<String>>()
        val api = object : WriteBoundaryApi(writeSession("owner").copy(capabilities = writeCapabilities.copy(historicalAttachments = true))) {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id,
                listOf(Turn("turn", "completed", messages = listOf(Message("message", "user", "Read", attachments = listOf(attachment))))), revision = "history", observedAt = 1000))
            override suspend fun messageMedia(token: String, id: String, turnId: String, attachment: MessageAttachment,
                requireActive: () -> Unit): MessageMediaState {
                reads += listOf(id, turnId, attachment.itemId, attachment.id)
                return MessageMediaState(body = MessageMediaBody(byteArrayOf(1, 2), "image/png"))
            }
        }
        val c = MobileController({ api }, WriteBoundaryStore(SavedState(serverUrl = "https://owner.example.invalid", session = api.session, selectedId = "shared-chat")), backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.draft("Keep main draft")
            val actions = c.messageMediaUiActions; val before = actions.currentMessageMediaOwner()
            actions.requestMessageMedia("turn", "message", "image"); runCurrent()
            assertEquals(listOf(listOf("shared-chat", "turn", "native-item", "image")), reads)
            actions.previewMessageAttachment("turn", "message", "image"); runCurrent()
            assertEquals(MessageMediaTarget("shared-chat", "turn", "message", "image"), actions.currentMessageMediaOwner().preview)
            assertEquals(1, reads.size); actions.closeMessagePreview(); actions.releaseMessageMedia("turn", "message", "image"); runCurrent()
            val retained = c.state.value.messageMedia.values.single().body
            assertArrayEquals(byteArrayOf(1, 2), retained?.bytes); assertNull(actions.currentMessageMediaOwner().preview)
            actions.requestMessageMedia("turn", "message", "image"); runCurrent()
            assertEquals("Releasing a completed tile must keep its bounded cache", 1, reads.size)
            actions.retryMessageMedia("turn", "message", "image"); runCurrent()
            assertEquals(2, reads.size); assertTrue(reads.all { it == listOf("shared-chat", "turn", "native-item", "image") })
            c.select("other"); runCurrent(); assertSame(actions, c.messageMediaUiActions)
            assertEquals("shared-chat", before.selectedId); assertEquals("other", actions.currentMessageMediaOwner().selectedId)
            c.select("shared-chat"); runCurrent(); assertEquals("Keep main draft", c.state.value.draft)
            assertTrue(api.sends.isEmpty()); assertTrue(api.changes.isEmpty())
        } finally { c.background(); runCurrent() }
    }
}
