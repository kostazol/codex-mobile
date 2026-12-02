package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class UploadHarness(var api: MobileApi, private val scope: CoroutineScope, disk: PrivateStore? = null) {
    var selected = "shared-chat"
    var fileUpload: FileUploadPolicy? = FileUploadPolicy("chunks-v1", 65536)
    var revocations = 0
    var onRevoke: suspend () -> Unit = {}
    val initial = SavedState(session = attachmentSession("test"), drafts = mapOf(selected to "Independent draft"))
    val storage = PrivateStateRepository(disk ?: WriteBoundaryStore(initial), { 1000 }).also { it.value = initial }
    private val sessions = object : AuthorizedSession {
        override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T { val captured = api; return block(captured, "synthetic-access") }
    }
    val uploads = AttachmentCoordinator(sessions, storage, scope, { 1000 }, {
        AttachmentContext(selected, false, false, false, ComposerOptions(fileUpload = fileUpload), attachmentSession("test").capabilities)
    }, { scope.launch { storage.persist() } }, {}, { revocations++; onRevoke() }, {})
    fun select(id: String) { selected = id; uploads.select() }
}

@OptIn(ExperimentalCoroutinesApi::class)
class AttachmentCoordinatorTest {
    @Test fun explicitTransferRetryKeepsSourceIdentityProgressAndStreamingPolicy() = runTest {
        val api = object : AttachmentBoundaryApi("test") {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                assertEquals(3 * 1024 * 1024L, source.size); uploads += operationId; progress(65536)
                if (uploads.size == 1) throw ApiFailure(503, "Synthetic interrupted transfer", true)
                return Attachment("completed-file", source.name, source.mimeType, source.size!!, Long.MAX_VALUE)
            }
        }
        val h = UploadHarness(api, backgroundScope)
        val currentPolicy = h.fileUpload
        h.fileUpload = null
        h.uploads.attach(syntheticAttachmentSource()); runCurrent()
        assertTrue(api.uploads.isEmpty()); assertTrue(h.uploads.visible(h.selected).isEmpty())
        h.fileUpload = currentPolicy
        h.uploads.attach(syntheticAttachmentSource()); runCurrent()
        val failed = h.uploads.visible(h.selected).single(); assertNotNull(failed.error); assertEquals(65536L, failed.uploadedBytes)
        h.uploads.retry(failed.id); runCurrent()
        assertEquals(2, api.uploads.size); assertEquals(api.uploads[0], api.uploads[1])
        assertEquals("completed-file", h.uploads.visible(h.selected).single().id); assertNull(h.uploads.visible(h.selected).single().error)
        assertEquals("Independent draft", h.storage.value.drafts[h.selected]); h.uploads.clear()
    }

    @Test fun removingANoncancellableTransferKeepsItsSlotUntilTheActualJobFinishes() = runTest {
        val gates = List(3) { CompletableDeferred<Unit>() }; var active = 0; var maximumActive = 0
        val api = object : AttachmentBoundaryApi("test") {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                val index = uploads.size; uploads += operationId; active++; maximumActive = maxOf(maximumActive, active)
                try { withContext(NonCancellable) { gates[index].await() }; return Attachment(operationId, source.name, source.mimeType, 3, Long.MAX_VALUE) }
                finally { active-- }
            }
        }
        val h = UploadHarness(api, backgroundScope)
        try {
            repeat(3) { h.uploads.attach(syntheticAttachmentSource("file-$it.bin")) }; runCurrent()
            assertEquals(2, api.uploads.size)
            h.uploads.remove(api.uploads.first()); runCurrent(); assertEquals(2, api.uploads.size); assertEquals(2, active)
            gates[0].complete(Unit); runCurrent()
            assertEquals(3, api.uploads.size); assertEquals(2, maximumActive)
            gates[1].complete(Unit); gates[2].complete(Unit); runCurrent()
            assertEquals(setOf("file-1.bin", "file-2.bin"), h.uploads.visible(h.selected).map { it.name }.toSet())
        } finally { gates.forEach { it.complete(Unit) }; h.uploads.clear(); runCurrent() }
    }

    @Test fun removalCapturesItsApiBeforeWaitingForTheCancelledTransfer() = runTest {
        val release = CompletableDeferred<Unit>()
        val old = object : AttachmentBoundaryApi("old") {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                uploads += operationId; withContext(NonCancellable) { release.await() }; return Attachment(operationId, source.name, source.mimeType, 3, Long.MAX_VALUE)
            }
        }
        val fresh = AttachmentBoundaryApi("new"); val h = UploadHarness(old, backgroundScope)
        try {
            h.uploads.attach(syntheticAttachmentSource()); runCurrent(); val operation = old.uploads.single()
            h.uploads.remove(operation); runCurrent(); h.api = fresh; h.select("another-chat")
            release.complete(Unit); runCurrent()
            assertEquals(listOf(operation), old.cancellations); assertTrue(fresh.cancellations.isEmpty()); assertTrue(h.uploads.visible(h.selected).isEmpty())
        } finally { release.complete(Unit); h.uploads.clear(); runCurrent() }
    }

    @Test fun oldProgressAndRevocationCannotAlterTheNewOwnersCompletedAttachment() = runTest {
        val release = CompletableDeferred<Unit>(); var report: ((Long) -> Unit)? = null
        val old = object : AttachmentBoundaryApi("old") {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                report = progress; withContext(NonCancellable) { release.await() }; throw ApiFailure(401, "Synthetic old revocation", code = "device_revoked")
            }
        }
        val fresh = AttachmentBoundaryApi("new"); val h = UploadHarness(old, backgroundScope)
        try {
            h.uploads.attach(syntheticAttachmentSource("old.bin")); runCurrent(); h.uploads.clear(); h.api = fresh
            h.uploads.attach(syntheticAttachmentSource("new.bin")); runCurrent(); report!!(123456); release.complete(Unit); runCurrent()
            assertEquals(0, h.revocations); assertEquals(listOf("new.bin"), h.uploads.visible(h.selected).map { it.name })
            assertEquals(listOf("new.bin"), h.storage.attachments(h.selected).map { it.name })
        } finally { release.complete(Unit); h.uploads.clear(); runCurrent() }
    }

    @Test fun currentUploadRevocationCanFinishSuspendingPrivateCleanup() = runTest {
        val api = object : AttachmentBoundaryApi("test") {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment = throw ApiFailure(401, "Synthetic revocation", code = "device_revoked")
        }
        val h = UploadHarness(api, backgroundScope); var completed = false
        h.onRevoke = { h.uploads.clear(currentCoroutineContext()[Job]); h.storage.value = SavedState(); delay(1); h.storage.persist(); completed = true }
        h.uploads.attach(syntheticAttachmentSource()); runCurrent(); advanceTimeBy(2); runCurrent()
        assertTrue(completed); assertEquals(1, h.revocations); assertNull(h.storage.value.session); assertTrue(h.uploads.visible(h.selected).isEmpty()); h.uploads.clear()
    }

    @Test fun removalDuringMetadataCommitCannotRestoreTheRemovedFile() = runTest {
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>(); var written = SavedState()
        val disk = object : PrivateStore {
            override suspend fun load() = written
            override suspend fun save(value: SavedState) {
                if (value.attachments.values.any { it.isNotEmpty() }) { entered.complete(Unit); withContext(NonCancellable) { release.await() } }
                written = value
            }
        }
        val api = AttachmentBoundaryApi("test"); val h = UploadHarness(api, backgroundScope, disk)
        try {
            h.uploads.attach(syntheticAttachmentSource()); runCurrent(); assertTrue(entered.isCompleted)
            val operation = h.uploads.visible(h.selected).single().id
            assertTrue(h.storage.attachments(h.selected).isEmpty()); h.uploads.remove(operation); runCurrent()
            release.complete(Unit); runCurrent()
            assertTrue(h.uploads.visible(h.selected).isEmpty()); assertTrue(h.storage.attachments(h.selected).isEmpty())
            assertTrue(written.attachments[h.selected].isNullOrEmpty()); assertEquals(listOf(operation), api.cancellations)
            assertEquals("Independent draft", written.drafts[h.selected])
        } finally { release.complete(Unit); h.uploads.clear(); runCurrent() }
    }
}
