package dev.codex.mobile

import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

/** Exercises the actual Android keystore and encrypted atomic file on the owned emulator. */
class PrivateStateDurabilityScenarioTest {
    @Test fun twentyOneDraftsAndOldChatAttachmentCommitSurviveEncryptedStoreRecreation() = runBlocking {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val store = EncryptedStore(context, Dispatchers.IO)
        val original = store.load()
        try {
            val drafts = (1..21).associate { "durable-chat-$it" to "Unsent draft $it" }.toMutableMap()
            drafts["durable-chat-1"] = "Edited oldest draft"
            val first = Attachment("original", "one.txt", "text/plain", 3, Long.MAX_VALUE)
            val attachments = drafts.keys.associateWith { listOf(first.copy(id = "file-$it")) }
            val repository = PrivateStateRepository(store, { System.currentTimeMillis() })
            repository.value = original.copy(selectedId = "durable-chat-1", drafts = drafts, attachments = attachments)
            repository.commitAttachment("durable-chat-1", first) {}
            val restored = EncryptedStore(context, Dispatchers.IO).load()
            assertEquals(drafts, restored.drafts)
            assertEquals(attachments["durable-chat-1"]!! + first, restored.attachments["durable-chat-1"])
            assertEquals(original.session, restored.session)
            val file = File(context.noBackupFilesDir, "private-state-v1.bin")
            val before = file.readBytes()
            try {
                store.save(restored.copy(drafts = (1..80).associate { "full-$it" to "\u0000".repeat(16000) }))
                fail("An over-capacity save was acknowledged")
            } catch (_: PrivateStateCapacityException) {}
            assertArrayEquals(before, file.readBytes())
            assertEquals(drafts, EncryptedStore(context, Dispatchers.IO).load().drafts)
        } finally { store.save(original) }
    }
}
