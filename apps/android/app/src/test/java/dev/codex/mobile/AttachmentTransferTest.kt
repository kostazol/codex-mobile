package dev.codex.mobile

import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test
import java.io.ByteArrayInputStream
import java.security.MessageDigest

class AttachmentTransferTest {
    @Test fun largeUnknownLengthDocumentUsesBoundedReadsAndHashesConfirmedBytesOnResume() = runTest {
        val bytes = ByteArray(5 * 1024 * 1024 + 17) { (it % 251).toByte() }
        var closed = false; var reads = 0; var chunks = 0; var complete = false
        val source = AttachmentSource("large.bin", "application/octet-stream") {
            object : ByteArrayInputStream(bytes) {
                override fun read(b: ByteArray, off: Int, len: Int): Int { assertTrue(len <= 512 * 1024); reads++; return super.read(b, off, len) }
                override fun close() { closed = true; super.close() }
            }
        }
        var confirmed = 512 * 1024L + 113
        val result = transferAttachment(source, UploadOffset(confirmed), chunk = { offset, chunk ->
            assertEquals(confirmed, offset); assertTrue(chunk.size <= 512 * 1024)
            assertArrayEquals(bytes.copyOfRange(offset.toInt(), offset.toInt() + chunk.size), chunk)
            chunks++; confirmed += chunk.size; confirmed
        }, complete = { size, hash ->
            assertEquals(bytes.size.toLong(), size)
            assertEquals(MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }, hash)
            complete = true; Attachment("file", "large.bin", "application/octet-stream", size, 1000)
        }, progress = {})
        assertEquals(bytes.size.toLong(), result.size); assertTrue(closed && complete && chunks > 5 && reads > 5)
    }
    @Test fun truncatedChangedDocumentCannotBeCompletedAndClosesInput() = runTest {
        var closed = false; var completed = false
        val source = AttachmentSource("changed.bin", "application/octet-stream", 20) {
            object : ByteArrayInputStream(ByteArray(10)) { override fun close() { closed = true; super.close() } }
        }
        try {
            transferAttachment(source, UploadOffset(0), chunk = { offset, chunk -> offset + chunk.size }, complete = { _, _ -> completed = true; error("Must not complete") }, progress = {})
            fail("Changed length must fail")
        } catch (_: IllegalArgumentException) { assertTrue(closed); assertFalse(completed) }
    }
    @Test fun currentFilePolicyPreservesLargeSizesAndEightDraftFilesAcrossPersistence() {
        val policy = ComposerOptions(fileUpload = FileUploadPolicy("chunks-v1", 512 * 1024))
        assertNull(policy.attachmentMaximum); assertEquals(8, policy.attachmentCount)
        val item = Attachment("large", "large.bin", "application/octet-stream", 3_000_000_000, Long.MAX_VALUE)
        assertEquals(item, WireJson.decodeFromString<Attachment>(WireJson.encodeToString(Attachment.serializer(), item)))
        val state = boundSavedState(SavedState(attachments = mapOf("chat" to List(8) { item.copy(id = "$it") })), 1)
        assertEquals(8, state.attachments["chat"]!!.size)
    }
}
