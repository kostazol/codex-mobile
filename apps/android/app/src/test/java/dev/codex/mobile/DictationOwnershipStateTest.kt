package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

internal fun voiceSession(name: String) = writeSession(name).copy(capabilities = writeCapabilities.copy(dictation = true))
internal open class VoiceBoundaryApi(name: String) : WriteBoundaryApi(voiceSession(name)) {
    val transcriptions = mutableListOf<String>()
    override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
        transcriptions += operationId; return DictationResult(operationId, "Reviewed words")
    }
}
internal class ReadyVoiceCapture(private val pcm: PcmRecording = PcmRecording.memory(ByteArray(16000))) : PcmCapture {
    override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording { onProgress(pcm.durationMs, .25f); return pcm }
    override fun finish() {}
    override fun cancel() {}
}

@OptIn(ExperimentalCoroutinesApi::class)
class DictationOwnershipStateTest {
    @Test fun aNewHostWaitsForTheActualMicrophoneReleaseAndKeepsItsOwnAudio() = runTest {
        val release = CompletableDeferred<Unit>(); val oldAudio = PcmRecording.memory(ByteArray(16000)); val freshAudio = PcmRecording.memory(ByteArray(18000)); var factories = 0
        val held = object : PcmCapture {
            override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording {
                onProgress(300, .2f)
                try { return withContext(NonCancellable) { release.await(); oldAudio } } catch (failure: Throwable) { oldAudio.close(); throw failure }
            }
            override fun finish() {}; override fun cancel() {}
        }
        val old = VoiceBoundaryApi("old"); val fresh = VoiceBoundaryApi("new")
        val disk = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "shared-chat"))
        val c = MobileController({ if (it.contains("new")) fresh else old }, disk, backgroundScope,
            captureFactory = { factories++; if (factories == 1) held else ReadyVoiceCapture(freshAudio) }) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent()
            c.logout(); runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent(); c.select("shared-chat"); runCurrent()
            c.draft("Independent new draft"); c.startMainDictation(); runCurrent(); assertEquals(1, factories)
            release.complete(Unit); runCurrent(); assertEquals(2, factories); assertEquals("recorded", c.state.value.recordedDictation?.phase)
            assertTrue(runCatching { oldAudio.wavPart(0) }.isFailure); assertTrue(freshAudio.wavPart(0).isNotEmpty())
            c.finishRecordedDictation(); runCurrent()
            assertEquals("Independent new draft Reviewed words", c.state.value.draft); assertTrue(old.transcriptions.isEmpty()); assertEquals(1, fresh.transcriptions.size)
            assertTrue(fresh.sends.isEmpty()); assertTrue(runCatching { freshAudio.wavPart(0) }.isFailure)
        } finally { release.complete(Unit); c.background(); runCurrent(); oldAudio.close(); freshAudio.close() }
    }

    @Test fun retiredTranscriptionCannotRevokeOrFinishTheNewHostsRecording() = runTest {
        val oldReply = CompletableDeferred<Unit>(); val freshReply = CompletableDeferred<Unit>()
        val oldAudio = PcmRecording.memory(ByteArray(16000)); val freshAudio = PcmRecording.memory(ByteArray(18000)); var factories = 0
        val old = object : VoiceBoundaryApi("old") {
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                transcriptions += operationId; withContext(NonCancellable) { oldReply.await() }; throw ApiFailure(401, "Synthetic retired revocation", code = "device_revoked")
            }
        }
        val fresh = object : VoiceBoundaryApi("new") {
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                transcriptions += operationId; freshReply.await(); return DictationResult(operationId, "Fresh reviewed words")
            }
        }
        val disk = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "shared-chat"))
        val c = MobileController({ if (it.contains("new")) fresh else old }, disk, backgroundScope,
            captureFactory = { ReadyVoiceCapture(if (++factories == 1) oldAudio else freshAudio) }) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.startMainDictation(); runCurrent(); c.sendRecordedDictation(); runCurrent(); assertEquals(1, old.transcriptions.size)
            c.logout(); runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent(); c.select("shared-chat"); runCurrent()
            c.draft("New draft"); c.startMainDictation(); runCurrent(); c.finishRecordedDictation(); runCurrent(); assertEquals(1, fresh.transcriptions.size)
            oldReply.complete(Unit); runCurrent()
            assertEquals(fresh.session, c.state.value.session); assertEquals("transcribing", c.state.value.recordedDictation?.phase)
            assertEquals("New draft", c.state.value.draft); assertTrue(freshAudio.wavPart(0).isNotEmpty()); assertTrue(runCatching { oldAudio.wavPart(0) }.isFailure)
            freshReply.complete(Unit); runCurrent()
            assertEquals("New draft Fresh reviewed words", c.state.value.draft); assertTrue(fresh.sends.isEmpty()); assertNull(c.state.value.recordedDictation)
        } finally { oldReply.complete(Unit); freshReply.complete(Unit); c.background(); runCurrent(); oldAudio.close(); freshAudio.close() }
    }

    @Test fun currentTranscriptionRevocationCompletesSuspendingPrivateCleanup() = runTest {
        val audio = PcmRecording.memory(ByteArray(16000))
        val api = object : VoiceBoundaryApi("old") {
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult = throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked")
        }
        val stored = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = api.session, selectedId = "shared-chat"))
        val disk = object : PrivateStore {
            override suspend fun load() = stored.value
            override suspend fun save(value: SavedState) { delay(1); stored.value = value }
        }
        val c = MobileController({ api }, disk, backgroundScope, captureFactory = { ReadyVoiceCapture(audio) }) { 1000 }
        try {
            runCurrent(); c.foreground(); advanceTimeBy(20); runCurrent(); c.startMainDictation(); runCurrent(); c.finishRecordedDictation(); runCurrent()
            advanceTimeBy(2); runCurrent(); assertNull(c.state.value.session); assertNull(stored.value.session); assertTrue(runCatching { audio.wavPart(0) }.isFailure)
        } finally { c.background(); runCurrent(); audio.close() }
    }
}
