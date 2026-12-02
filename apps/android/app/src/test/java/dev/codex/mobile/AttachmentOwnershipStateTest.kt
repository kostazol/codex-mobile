package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.advanceTimeBy
import org.junit.Assert.*
import org.junit.Test

internal fun attachmentSession(name: String) = writeSession(name).copy(capabilities = writeCapabilities.copy(attachments = true))
internal fun syntheticAttachmentSource(name: String = "original.bin") = AttachmentSource(name, "application/octet-stream", 3 * 1024 * 1024L) { error("The feature must delegate streaming to its API") }
internal open class AttachmentBoundaryApi(name: String) : WriteBoundaryApi(attachmentSession(name)) {
    val uploads = mutableListOf<String>()
    val cancellations = mutableListOf<String>()
    override suspend fun composer(token: String, id: String) = super.composer(token, id).copy(fileUpload = FileUploadPolicy("chunks-v1", 65536))
    override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
        uploads += operationId; progress(3 * 1024 * 1024L)
        return Attachment(operationId, source.name, source.mimeType, 3 * 1024 * 1024L, Long.MAX_VALUE)
    }
    override suspend fun cancelUpload(token: String, operationId: String) { cancellations += operationId }
}

@OptIn(ExperimentalCoroutinesApi::class)
class AttachmentOwnershipStateTest {
    @Test fun catalogSnapshotRefusalIsVisibleUntilRepairWithoutClearingARealSourceError() = runTest {
        for (networkFailure in listOf(true, false)) {
            val release = CompletableDeferred<Unit>(); var refusing = false
            val api = object : AttachmentBoundaryApi("old") {
                override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                    release.await()
                    if (networkFailure) throw ApiFailure(0, "Synthetic catalog connection failure", retryable = true)
                    if (revision != null) return Reply(null, notModified = true)
                    return super.chats(token, cursor, revision)
                }
            }
            val stored = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = api.session))
            val disk = object : PrivateStore {
                override suspend fun load() = stored.value
                override suspend fun save(value: SavedState) { if (refusing) throw java.io.IOException("Synthetic catalog snapshot refusal"); stored.value = value }
            }
            val c = MobileController({ api }, disk, backgroundScope) { 1000 }
            try {
                runCurrent(); c.foreground(); runCurrent(); refusing = true; release.complete(Unit); runCurrent()
                assertEquals(if (networkFailure) "Synthetic catalog connection failure" else "Could not save local state.", c.state.value.listError)
                assertEquals(!networkFailure, c.state.value.catalogCurrent)
                refusing = false; c.retry(); runCurrent()
                if (networkFailure) assertEquals("Synthetic catalog connection failure", c.state.value.listError)
                else { assertNull(c.state.value.listError); assertNull(c.state.value.historyError); assertNotNull(stored.value.catalog) }
                c.theme("light"); advanceTimeBy(400); runCurrent()
                if (networkFailure) assertEquals("A successful local save is not source recovery", "Synthetic catalog connection failure", c.state.value.listError)
                assertEquals("light", stored.value.theme); assertTrue(api.sends.isEmpty()); assertTrue(api.changes.isEmpty())
            } finally { refusing = false; release.complete(Unit); c.background(); runCurrent() }
        }
    }

    @Test fun repairedSnapshotSaveClearsOnlyStorageRecoveryWhileRealNetworkFailureRemains() = runTest {
        for (networkFailure in listOf(true, false)) {
            val release = CompletableDeferred<Unit>(); var refusing = false
            val api = object : AttachmentBoundaryApi("old") {
                override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                    release.await()
                    if (networkFailure) throw ApiFailure(0, "Synthetic history connection failure", retryable = true)
                    return super.history(token, id, cursor, revision)
                }
                override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                    val result = super.uploadSource(token, source, operationId, progress)
                    refusing = true; return result
                }
            }
            val stored = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = api.session,
                selectedId = "shared-chat", drafts = mapOf("shared-chat" to "Independent draft")))
            val disk = object : PrivateStore {
                override suspend fun load() = stored.value
                override suspend fun save(value: SavedState) { if (refusing) throw java.io.IOException("Synthetic snapshot save refusal"); stored.value = value }
            }
            val c = MobileController({ api }, disk, backgroundScope) { 1000 }
            try {
                runCurrent(); c.foreground(); runCurrent(); c.attach(syntheticAttachmentSource()); runCurrent()
                val id = c.state.value.attachments.single().id; assertNotNull(c.state.value.attachments.single().error)
                release.complete(Unit); runCurrent()
                c.draft("Independent draft"); advanceTimeBy(400); runCurrent()
                assertEquals("Could not save local state.", c.state.value.historyError)
                refusing = false; c.retryAttachment(id); runCurrent()
                assertNull(c.state.value.historyError); assertNull(c.state.value.attachments.single().error)
                assertEquals(1, api.uploads.size); assertEquals(id, stored.value.attachments["shared-chat"]?.single()?.id)
                assertEquals("Independent draft", stored.value.drafts["shared-chat"])
                if (networkFailure) assertTrue("A storage commit is not proof of source reconnection", conversationReadFailures(c.state.value).isNotEmpty())
                else assertTrue("A repaired snapshot save cannot leave a false offline Retry", conversationReadFailures(c.state.value).isEmpty())
                assertTrue(api.sends.isEmpty()); assertTrue(api.changes.isEmpty())
            } finally { refusing = false; release.complete(Unit); c.background(); runCurrent() }
        }
    }

    @Test fun successfulAttachmentCommitClearsAnEarlierSharedSaveFailure() = runTest {
        var refusing = false
        val api = object : AttachmentBoundaryApi("old") {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                val result = super.uploadSource(token, source, operationId, progress)
                refusing = true; return result
            }
        }
        val stored = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = api.session, selectedId = "shared-chat"))
        val disk = object : PrivateStore {
            override suspend fun load() = stored.value
            override suspend fun save(value: SavedState) { if (refusing) throw java.io.IOException("Synthetic private save refusal"); stored.value = value }
        }
        val c = MobileController({ api }, disk, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.attach(syntheticAttachmentSource()); runCurrent()
            val pending = c.state.value.attachments.single(); assertNotNull(pending.error)
            c.draft("Latest independent draft"); advanceTimeBy(400); runCurrent()
            assertEquals("Could not save local state.", c.state.value.historyError)
            refusing = false; c.retryAttachment(pending.id); runCurrent()
            assertNull("A durable full-state commit must clear the prior shared save failure", c.state.value.historyError)
            assertEquals(1, api.uploads.size); assertEquals("Latest independent draft", stored.value.drafts["shared-chat"])
        } finally { refusing = false; c.background(); runCurrent() }
    }

    @Test fun removingAnOldUploadCannotCancelATransferOnTheNewlyPairedHost() = runTest {
        val release = CompletableDeferred<Unit>()
        val old = object : AttachmentBoundaryApi("old") {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                uploads += operationId; withContext(NonCancellable) { release.await() }
                return Attachment(operationId, source.name, source.mimeType, 3, Long.MAX_VALUE)
            }
        }
        val fresh = AttachmentBoundaryApi("new")
        val disk = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "shared-chat"))
        val c = MobileController({ if (it.contains("new")) fresh else old }, disk, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.attach(syntheticAttachmentSource()); runCurrent()
            assertEquals(1, old.uploads.size)
            c.removeAttachment(c.state.value.attachments.single().id); runCurrent()
            c.logout(); runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent(); c.select("shared-chat"); runCurrent()
            c.draft("New independent draft"); release.complete(Unit); runCurrent()
            assertTrue("A retired removal must not use the next host's credentials", fresh.cancellations.isEmpty())
            assertEquals("New independent draft", c.state.value.draft); assertTrue(c.state.value.attachments.isEmpty())
        } finally { release.complete(Unit); c.background(); runCurrent() }
    }

    @Test fun twoRetiredTransfersCannotConsumeTheNewHostsUploadSlots() = runTest {
        val release = CompletableDeferred<Unit>()
        val old = object : AttachmentBoundaryApi("old") {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                uploads += operationId; withContext(NonCancellable) { release.await() }
                return Attachment(operationId, source.name, source.mimeType, 3, Long.MAX_VALUE)
            }
        }
        val fresh = AttachmentBoundaryApi("new")
        val disk = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = old.session, selectedId = "shared-chat"))
        val c = MobileController({ if (it.contains("new")) fresh else old }, disk, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent()
            c.attach(syntheticAttachmentSource("old-one.bin")); c.attach(syntheticAttachmentSource("old-two.bin")); runCurrent(); assertEquals(2, old.uploads.size)
            c.logout(); runCurrent(); c.pair("https://new.example.invalid", "synthetic-enrollment"); runCurrent(); c.select("shared-chat"); runCurrent()
            c.draft("New independent draft"); c.attach(syntheticAttachmentSource("new.bin")); runCurrent()
            assertEquals("Retired noncancellable I/O must not block the new owner", 1, fresh.uploads.size)
            release.complete(Unit); runCurrent()
            assertEquals(listOf("new.bin"), c.state.value.attachments.map { it.name }); assertEquals("New independent draft", c.state.value.draft)
            assertEquals(fresh.session, disk.value.session)
        } finally { release.complete(Unit); c.background(); runCurrent() }
    }

    @Test fun failedMetadataCommitRetainsTheCompletedUploadForExplicitSaveRetry() = runTest {
        var refusing = false
        val api = object : AttachmentBoundaryApi("old") {
            override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
                val result = super.uploadSource(token, source, operationId, progress)
                refusing = true; return result
            }
        }
        val stored = WriteBoundaryStore(SavedState(serverUrl = "https://old.example.invalid", session = api.session, selectedId = "shared-chat", drafts = mapOf("shared-chat" to "Independent draft")))
        val disk = object : PrivateStore {
            override suspend fun load() = stored.value
            override suspend fun save(value: SavedState) { if (refusing) throw java.io.IOException("Synthetic metadata refusal"); stored.value = value }
        }
        val c = MobileController({ api }, disk, backgroundScope) { 1000 }
        try {
            runCurrent(); c.foreground(); runCurrent(); c.attach(syntheticAttachmentSource()); runCurrent()
            val pending = c.state.value.attachments.single()
            assertNotNull("A completed transfer must not appear ready before its metadata is durable", pending.error)
            assertTrue(stored.value.attachments["shared-chat"].isNullOrEmpty()); assertEquals(1, api.uploads.size)
            refusing = false; c.retryAttachment(pending.id); runCurrent()
            assertEquals("Save retry must not re-upload a known completed transfer", 1, api.uploads.size)
            assertNull(c.state.value.attachments.single().error)
            assertEquals(api.uploads.single(), stored.value.attachments["shared-chat"]?.single()?.id)
            assertEquals("Independent draft", c.state.value.draft)
        } finally { refusing = false; c.background(); runCurrent() }
    }
}
