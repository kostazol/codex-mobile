package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class VoiceHarness(var api: MobileApi, scope: CoroutineScope) {
    var reading = DictationContext("shared-chat", true, true, false, voiceSession("test").capabilities, false,
        "Before", null, null, null, null, false, emptyMap(), emptySet(), false)
    var factory: () -> PcmCapture = { ReadyVoiceCapture() }
    var startRecordingService: suspend (() -> Unit) -> AutoCloseable? = { null }
    var sends = 0; var revocations = 0; var onRevoke: suspend () -> Unit = {}
    val inserted = mutableListOf<Pair<DictationTarget, String>>()
    private val sessions = object : AuthorizedSession {
        override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T { val captured = api; return block(captured, "synthetic-access") }
    }
    val voice: DictationCoordinator = DictationCoordinator(sessions, scope, { factory() }, { reading }, ::insert,
        { sends++ }, {}, { revocations++; onRevoke() }, {}, { stop -> startRecordingService(stop) })
    private fun insert(target: DictationTarget, text: String) {
        assertNull("Insertion must release the recorded editor before handing off text", voice.state.value.recorded)
        inserted += target to text
        reading = when {
            target.questionId != null -> reading.copy(questionDrafts = reading.questionDrafts + (target.questionId to text))
            target.queueItemId != null -> reading.copy(queueEdit = reading.queueEdit!!.copy(text = text))
            reading.goalText != null -> reading.copy(goalText = text)
            else -> reading.copy(draft = text)
        }
    }
    fun question(text: String = "Second\n\nExisting") {
        reading = reading.copy(questions = QuestionPage(1, "shared-chat", listOf(Question("q", "turn", "Synthetic question", listOf("First", "Second"))), revision = "questions", observedAt = 1, canAnswer = true), questionsCurrent = true, questionDrafts = mapOf("q" to text))
    }
}

@OptIn(ExperimentalCoroutinesApi::class)
class DictationCoordinatorTest {
    @Test fun notificationStopIsScopedToTheRecordingAndWorksBeforeTheFirstMeterUpdate() = runTest {
        val api = VoiceBoundaryApi("test")
        val h = VoiceHarness(api, backgroundScope)
        val callbacks = mutableListOf<() -> Unit>()
        var released = 0
        h.startRecordingService = { stop ->
            callbacks += stop
            AutoCloseable { released++ }
        }
        h.factory = {
            val stopped = CompletableDeferred<Unit>()
            object : PcmCapture {
                override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording {
                    stopped.await()
                    return PcmRecording.memory(ByteArray(16000))
                }
                override fun finish() { stopped.complete(Unit) }
                override fun cancel() {}
            }
        }
        h.voice.startMain(); runCurrent(); h.voice.cancel(); runCurrent()
        h.voice.startMain(); runCurrent()
        h.reading = h.reading.copy(visible = false); h.voice.background()
        callbacks.first().invoke(); runCurrent()
        assertEquals("starting", h.voice.state.value.recorded?.phase)
        assertEquals(1, released)
        assertTrue(api.transcriptions.isEmpty())
        callbacks.last().invoke(); callbacks.last().invoke(); runCurrent()
        assertEquals(2, released)
        assertEquals(1, api.transcriptions.size)
        assertEquals("Before Reviewed words", h.reading.draft)
        assertEquals(0, h.sends)
        assertNull(h.voice.state.value.recorded)
    }

    @Test fun multipartRetryRetainsStablePartsWithoutPartialInsertionOrInheritedSend() = runTest {
        val calls = mutableListOf<String>(); val sizes = mutableListOf<Int>(); val unique = mutableListOf<String>(); var failing = true
        val api = object : VoiceBoundaryApi("test") {
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                calls += operationId; sizes += wav.size; if (operationId !in unique) unique += operationId
                val part = unique.indexOf(operationId)
                if (part == 1 && failing) throw ApiFailure(503, "Synthetic second-part refusal", true)
                return DictationResult(operationId, "Part${part + 1}")
            }
        }
        val h = VoiceHarness(api, backgroundScope); h.factory = { ReadyVoiceCapture(PcmRecording.memory(ByteArray(4_000_000))) }
        h.voice.startMain(); runCurrent(); h.voice.finish(true); runCurrent()
        assertTrue(h.inserted.isEmpty()); assertEquals(0, h.sends); assertEquals("Before", h.reading.draft); assertTrue(h.voice.state.value.recorded!!.canRetry)
        failing = false; h.voice.retry(); runCurrent()
        assertEquals(listOf(unique[0], unique[1], unique[1], unique[2]), calls); assertTrue(sizes.all { it in 8044..1920044 })
        assertEquals("Before Part1 Part2 Part3", h.reading.draft); assertEquals(0, h.sends); assertNull(h.voice.state.value.recorded); h.voice.clear()
    }

    @Test fun clearingAConnectionKeepsThePhysicalMicrophoneGateUntilActualRelease() = runTest {
        val release = CompletableDeferred<Unit>(); val old = PcmRecording.memory(ByteArray(16000)); var factories = 0
        val h = VoiceHarness(VoiceBoundaryApi("test"), backgroundScope)
        h.factory = {
            if (++factories == 1) object : PcmCapture {
                override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording {
                    onProgress(300, .2f)
                    try { return withContext(NonCancellable) { release.await(); old } } catch (failure: Throwable) { old.close(); throw failure }
                }
                override fun finish() {}; override fun cancel() {}
            } else ReadyVoiceCapture()
        }
        try {
            h.voice.startMain(); runCurrent(); h.voice.clear(); h.voice.startMain(); runCurrent()
            assertEquals(1, factories); assertEquals("starting", h.voice.state.value.recorded?.phase)
            release.complete(Unit); runCurrent()
            assertEquals(2, factories); assertEquals("recorded", h.voice.state.value.recorded?.phase); assertTrue(runCatching { old.wavPart(0) }.isFailure)
        } finally { release.complete(Unit); h.voice.clear(); runCurrent(); old.close() }
    }

    @Test fun lateSuccessfulTranscriptionCannotInsertSendOrCloseTheNextAttemptsAudio() = runTest {
        val oldReply = CompletableDeferred<Unit>(); val freshReply = CompletableDeferred<Unit>(); var oldJob: Job? = null
        val oldPcm = PcmRecording.memory(ByteArray(16000)); val freshPcm = PcmRecording.memory(ByteArray(18000)); var captures = 0
        val old = object : VoiceBoundaryApi("old") {
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                oldJob = currentCoroutineContext()[Job]; withContext(NonCancellable) { oldReply.await() }; return DictationResult(operationId, "Old words")
            }
        }
        val fresh = object : VoiceBoundaryApi("new") {
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult { freshReply.await(); return DictationResult(operationId, "Fresh words") }
        }
        val h = VoiceHarness(old, backgroundScope); h.factory = { ReadyVoiceCapture(if (++captures == 1) oldPcm else freshPcm) }
        try {
            h.voice.startMain(); runCurrent(); h.voice.finish(true); runCurrent(); h.voice.cancel(); h.api = fresh
            h.voice.startMain(); runCurrent(); h.voice.finish(); runCurrent(); oldReply.complete(Unit); runCurrent()
            assertTrue(oldJob!!.isCompleted); assertEquals("transcribing", h.voice.state.value.recorded?.phase); assertTrue(h.inserted.isEmpty()); assertEquals(0, h.sends)
            assertTrue(freshPcm.wavPart(0).isNotEmpty()); assertTrue(runCatching { oldPcm.wavPart(0) }.isFailure)
            freshReply.complete(Unit); runCurrent(); assertEquals("Before Fresh words", h.reading.draft); assertEquals(0, h.sends)
        } finally { oldReply.complete(Unit); freshReply.complete(Unit); h.voice.clear(); runCurrent(); oldPcm.close(); freshPcm.close() }
    }

    @Test fun questionQueueAndGoalTargetsRetainTheirOwnTextAndExplicitSendRules() = runTest {
        for (kind in listOf("question", "queue", "goal")) {
            val api = VoiceBoundaryApi("test"); val h = VoiceHarness(api, backgroundScope)
            val rich = producedRichQueuePage().items.single()
            when (kind) {
                "question" -> { h.question(); h.voice.startQuestion("q", "turn") }
                "queue" -> {
                    h.reading = h.reading.copy(queueEdit = QueueEditState("shared-chat", rich.id, "Queued", "revision", rich, "current-editor"))
                    h.voice.recordingError("Old permission callback", null, null, rich.id, "old-editor"); assertNull(h.voice.state.value.recorded); h.voice.startMain()
                }
                else -> { h.reading = h.reading.copy(goalText = "Goal"); h.voice.startMain() }
            }
            runCurrent(); h.voice.finish(true); runCurrent()
            if (kind != "goal") { assertTrue(api.transcriptions.isEmpty()); h.voice.finish(); runCurrent() }
            assertEquals(1, api.transcriptions.size); assertEquals(1, h.inserted.size)
            when (kind) {
                "question" -> assertEquals("Second\n\nExisting Reviewed words", h.reading.questionDrafts["q"])
                "queue" -> { assertEquals("Queued Reviewed words", h.reading.queueEdit?.text); assertEquals(rich.previewAttachments, h.reading.queueEdit?.item?.previewAttachments) }
                else -> assertEquals("Goal Reviewed words", h.reading.goalText)
            }
            assertEquals("Before", h.reading.draft); assertEquals(if (kind == "goal") 1 else 0, h.sends); h.voice.clear()
        }
    }

    @Test fun invalidIdentityUtf8ResponseAndSilenceNeverInsertOrSend() = runTest {
        for (kind in listOf("identity", "bytes", "blank")) {
            val pcm = PcmRecording.memory(ByteArray(16000))
            val api = object : VoiceBoundaryApi("test") {
                override suspend fun transcribe(token: String, operationId: String, wav: ByteArray) = DictationResult(if (kind == "identity") "other-operation" else operationId, if (kind == "bytes") "я".repeat(9000) else if (kind == "blank") "  " else "Words")
            }
            val h = VoiceHarness(api, backgroundScope); h.factory = { ReadyVoiceCapture(pcm) }
            h.voice.startMain(); runCurrent(); h.voice.finish(true); runCurrent()
            assertEquals("error", h.voice.state.value.recorded?.phase); assertFalse(h.voice.state.value.recorded!!.canRetry)
            assertTrue(h.inserted.isEmpty()); assertEquals(0, h.sends); assertEquals("Before", h.reading.draft)
            h.voice.clear(); assertTrue(runCatching { pcm.wavPart(0) }.isFailure)
        }
    }

    @Test fun capacityRetryUsesCachedTranscriptForDraftAnswerAndGoalUtf8Limits() = runTest {
        for (kind in listOf("draft", "answer", "goal")) {
            val api = VoiceBoundaryApi("test"); val h = VoiceHarness(api, backgroundScope)
            when (kind) {
                "answer" -> { h.question("Second\n\n" + "x".repeat(3990)); h.voice.startQuestion("q", "turn") }
                "goal" -> { h.reading = h.reading.copy(goalText = "🙂".repeat(3999)); h.voice.startMain() }
                else -> { h.reading = h.reading.copy(draft = "x".repeat(15998)); h.voice.startMain() }
            }
            runCurrent(); h.voice.finish(kind != "answer"); runCurrent()
            assertTrue(h.voice.state.value.recorded!!.canRetry); assertTrue(h.voice.state.value.recorded!!.canEditDraft); assertTrue(h.inserted.isEmpty())
            h.reading = if (kind == "answer") h.reading.copy(questionDrafts = mapOf("q" to "Second\n\nShort")) else if (kind == "goal") h.reading.copy(goalText = "Short") else h.reading.copy(draft = "Short")
            h.voice.retry(); runCurrent()
            assertEquals(1, api.transcriptions.size); assertEquals(1, h.inserted.size); assertEquals(0, h.sends)
            assertTrue(h.inserted.single().second.endsWith("Reviewed words")); assertNull(h.voice.state.value.recorded); h.voice.clear()
        }
    }

    @Test fun legacyPreviewsAndLateTextRetainIndependentMainAndQuestionTargets() = runTest {
        val h = VoiceHarness(VoiceBoundaryApi("test"), backgroundScope)
        h.voice.dictating(true); h.voice.preview("Provisional"); assertEquals("Before", h.reading.draft)
        h.reading = h.reading.copy(); h.voice.dictating(false); h.voice.append("Reviewed")
        assertEquals("Before Reviewed", h.reading.draft); h.question()
        h.voice.questionDictating("q", true); h.voice.questionPreview("q", "Provisional answer"); assertEquals("Second\n\nExisting", h.reading.questionDrafts["q"])
        h.voice.questionDictating("q", false); h.voice.appendQuestion("q", "Answer words"); assertEquals("Second\n\nExisting Answer words", h.reading.questionDrafts["q"])
        h.voice.questionDictating("q", true); h.reading = h.reading.copy(skippedQuestions = setOf("q")); h.voice.validateQuestion(); h.voice.appendQuestion("q", "Late words")
        assertNull(h.voice.state.value.questionId); assertEquals("Second\n\nExisting Answer words", h.reading.questionDrafts["q"])
        h.voice.dictating(true); h.voice.clear(); h.voice.append("Late main words"); assertEquals("Before Reviewed", h.reading.draft); assertEquals(0, h.sends)
    }

    @Test fun currentRevocationMayRetireTheFeatureAndFinishSuspendingCleanup() = runTest {
        val pcm = PcmRecording.memory(ByteArray(16000))
        val api = object : VoiceBoundaryApi("test") { override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult = throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked") }
        val h = VoiceHarness(api, backgroundScope); h.factory = { ReadyVoiceCapture(pcm) }; var finished = false
        h.onRevoke = { h.voice.clear(currentCoroutineContext()[Job]); delay(1); finished = true }
        h.voice.startMain(); runCurrent(); h.voice.finish(); runCurrent(); advanceTimeBy(2); runCurrent()
        assertTrue(finished); assertEquals(1, h.revocations); assertTrue(h.inserted.isEmpty()); assertNull(h.voice.state.value.recorded); assertTrue(runCatching { pcm.wavPart(0) }.isFailure); h.voice.clear()
    }
}
