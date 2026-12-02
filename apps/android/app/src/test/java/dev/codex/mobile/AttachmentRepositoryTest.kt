package dev.codex.mobile

import java.io.IOException
import kotlinx.coroutines.*
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class AttachmentRepositoryTest {
    @Test fun refusedMetadataStaysUnpublishedAndExactRetryCannotDuplicateOrReplaceIt() = runTest {
        var refusing = true; var written = SavedState()
        val disk = object : PrivateStore {
            override suspend fun load() = written
            override suspend fun save(value: SavedState) { if (refusing) throw IOException("Synthetic metadata refusal"); written = value }
        }
        val storage = PrivateStateRepository(disk, { 1000 })
        storage.value = SavedState(drafts = mapOf("chat" to "Independent draft"), theme = "light")
        val attachment = Attachment("completed", "original.bin", "application/octet-stream", 3000000, Long.MAX_VALUE)
        try { storage.commitAttachment("chat", attachment) {}; fail("Refused metadata was accepted") } catch (_: IOException) {}
        assertTrue(storage.attachments("chat").isEmpty()); refusing = false
        storage.commitAttachment("chat", attachment) {}; storage.commitAttachment("chat", attachment) {}
        assertEquals(listOf(attachment), storage.attachments("chat")); assertEquals(listOf(attachment), written.attachments["chat"])
        try { storage.commitAttachment("chat", attachment.copy(name = "different.bin")) {}; fail("Mismatched metadata replaced a completed file") } catch (_: IllegalArgumentException) {}
        assertEquals(listOf(attachment), storage.attachments("chat")); assertEquals("Independent draft", written.drafts["chat"]); assertEquals("light", written.theme)
    }

    @Test fun committingMetadataAlsoCommitsInterveningDraftPreferencesAndUnrelatedFiles() = runTest {
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>(); var written = SavedState(); var writes = 0
        val disk = object : PrivateStore {
            override suspend fun load() = written
            override suspend fun save(value: SavedState) { if (++writes == 1) { entered.complete(Unit); release.await() }; written = value }
        }
        val storage = PrivateStateRepository(disk, { 1000 })
        val attachment = Attachment("completed", "one.bin", "application/octet-stream", 3, Long.MAX_VALUE)
        val other = attachment.copy(id = "other", name = "other.bin")
        val task = backgroundScope.launch { storage.commitAttachment("chat", attachment) {} }
        runCurrent(); assertTrue(entered.isCompleted); assertTrue(storage.attachments("chat").isEmpty())
        storage.value = storage.value.copy(drafts = mapOf("chat" to "Latest draft"), theme = "light", attachments = mapOf("chat" to listOf(other)))
        release.complete(Unit); runCurrent()
        assertTrue(task.isCompleted); assertEquals(2, writes); assertEquals(storage.value, written)
        assertEquals(setOf(attachment, other), written.attachments["chat"]?.toSet()); assertEquals("Latest draft", written.drafts["chat"]); assertEquals("light", written.theme)
    }
}
