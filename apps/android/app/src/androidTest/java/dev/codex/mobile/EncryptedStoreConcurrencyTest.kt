package dev.codex.mobile

import android.content.ContextWrapper
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Test

/** Exercise real private-file replacement and Keystore across store instances. */
class EncryptedStoreConcurrencyTest {
    @Test fun failedFinalRenameCannotAdmitAQueueMutationAndPriorSnapshotSurvives() = runBlocking {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val directory = java.nio.file.Files.createTempDirectory(base.noBackupFilesDir.toPath(), "rename-refusal-").toFile()
        val isolated = object : ContextWrapper(base) { override fun getNoBackupFilesDir(): File = directory }
        try {
            val store = EncryptedStore(isolated)
            val prior = SavedState(drafts = mapOf("chat" to "Original draft"))
            store.save(prior)
            val destination = File(directory, "private-state-v1.bin")
            val original = File(directory, "preserved-snapshot")
            assertTrue(destination.renameTo(original))
            assertTrue(destination.mkdir())
            val obstruction = File(destination, "obstruction").apply { writeText("Keep this file") }
            val repository = PrivateStateRepository(store, System::currentTimeMillis)
            repository.value = prior
            val pending = PendingQueueMutation(QueueMutation("operation", "revision", "edit", "row", "Edited text"))
            val admission = runCatching { repository.reserveQueueMutation("chat", pending) }
            assertTrue(admission.exceptionOrNull() is java.io.IOException)
            assertEquals(pending, repository.pendingQueueMutation("chat"))
            assertEquals("Keep this file", obstruction.readText())
            assertFalse(File(directory, "private-state-v1.bin.new").exists())
            assertTrue(obstruction.delete())
            assertTrue(destination.delete())
            assertTrue(original.renameTo(destination))
            assertEquals(prior.drafts, store.load().drafts)
            assertTrue(store.load().pendingQueueMutations.isEmpty())
            assertTrue(repository.reserveQueueMutation("chat", pending))
            assertEquals(pending, store.load().pendingQueueMutations["chat"])
        } finally { directory.deleteRecursively() }
    }

    @Test fun atomicBackupSurvivesAndCorruptedCiphertextIsPreserved() = runBlocking {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val directory = File(base.noBackupFilesDir, "encrypted-recovery-regression").apply { mkdirs() }
        val isolated = object : ContextWrapper(base) { override fun getNoBackupFilesDir(): File = directory }
        val store = EncryptedStore(isolated)
        val expected = SavedState(drafts = mapOf("storage-test" to "Keep this draft"))
        store.save(expected)
        val data = File(directory, "private-state-v1.bin")
        val backup = File(directory, "private-state-v1.bin.bak")
        assertTrue(data.renameTo(backup))
        assertEquals(expected.drafts, store.load().drafts)
        val damaged = data.readBytes().apply { this[lastIndex] = (this[lastIndex].toInt() xor 1).toByte() }
        data.writeBytes(damaged)
        val error = runCatching { store.load() }.exceptionOrNull() as PrivateStateReadException
        assertEquals(PrivateStateRestoreFailure.Unreadable, error.failure)
        assertArrayEquals(damaged, data.readBytes())
    }

    @Test fun independentReadersCannotDiscardAnAcknowledgedEncryptedWrite() = runBlocking {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) {
            override fun getNoBackupFilesDir(): File = File(base.noBackupFilesDir, "concurrent-store-regression").apply { mkdirs() }
        }
        val writer = EncryptedStore(isolated)
        fun value(n: Int) = SavedState(drafts = mapOf("storage-test" to "snapshot-$n:" + "x".repeat(15000)))
        writer.save(value(0))
        withTimeout(60000) {
            coroutineScope {
                val readers = List(6) {
                    launch(Dispatchers.Default) {
                        repeat(50) {
                            val read = EncryptedStore(isolated).load()
                            assertTrue("An established encrypted snapshot must remain readable", read.drafts["storage-test"]?.startsWith("snapshot-") == true)
                            yield()
                        }
                    }
                }
                repeat(40) { n ->
                    val expected = value(n + 1)
                    writer.save(expected)
                    assertEquals("A successful write must survive concurrent readers", expected.drafts, EncryptedStore(isolated).load().drafts)
                    yield()
                }
                readers.joinAll()
            }
        }
        assertEquals(value(40).drafts, EncryptedStore(isolated).load().drafts)
    }
}
