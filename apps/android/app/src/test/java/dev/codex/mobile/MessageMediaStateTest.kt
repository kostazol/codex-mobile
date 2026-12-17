package dev.codex.mobile

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import java.io.OutputStream
import org.junit.Assert.*
import org.junit.Test

private val mediaCaps = Capabilities(historicalAttachments = true)
private fun mediaSession(caps: Capabilities = mediaCaps) = Session(1, "test-server", "test-account", caps, "test-device", "access", "refresh", Long.MAX_VALUE, Long.MAX_VALUE)
private class MediaStore(var value: SavedState = SavedState(serverUrl = "https://example.com", session = mediaSession(), selectedId = "parent", drafts = mapOf("parent" to "Keep draft"))) : PrivateStore {
    override suspend fun load() = value
    override suspend fun save(value: SavedState) { this.value = value }
}
private open class MediaApi : MobileApi {
    var caps = mediaCaps
    var descriptors = (1..3).map { MessageAttachment("attachment-$it", "native:item-$it", "image-$it.png", "image", "image/png", true) }
    var payloadSize = 32
    var delayMs = 0L
    var uncancellable = false
    var failure: ApiFailure? = null
    val reads = mutableListOf<List<String>>()
    val downloadMetadataReads = mutableListOf<List<String>>()
    val downloads = mutableListOf<List<String>>()
    var concurrent = 0
    var peak = 0
    fun page(id: String) = HistoryPage(1, id, listOf(Turn("$id-turn", "completed", messages = listOf(Message("message", "user", "Look at this", attachments = descriptors)))), revision = "source-with-media", observedAt = 1)
    override suspend fun pair(secret: String, operationId: String) = mediaSession(caps)
    override suspend fun refresh(token: String, operationId: String) = mediaSession(caps)
    override suspend fun identity(token: String) = Identity(1, "test-server", "test-account", caps)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("parent", "Parent", 1, "idle"), Chat("other", "Other", 1, "idle")), revision = "list", observedAt = 1, activityCoverage = "observed"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(page(id))
    override suspend fun messageMedia(token: String, id: String, turnId: String, attachment: MessageAttachment,
        requireActive: () -> Unit): MessageMediaState {
        reads += listOf(token, id, turnId, attachment.itemId, attachment.id)
        concurrent++; peak = maxOf(peak, concurrent)
        try {
            if (uncancellable) withContext(NonCancellable) { delay(delayMs) } else delay(delayMs)
            failure?.let { throw it }
            return MessageMediaState(body = MessageMediaBody(ByteArray(payloadSize) { 1 }, "image/png"))
        } finally { concurrent-- }
    }
    override suspend fun messageDownloadMetadata(token: String, id: String, turnId: String, itemId: String,
        attachmentId: String): AttachmentDownloadMetadata {
        downloadMetadataReads += listOf(token, id, turnId, itemId, attachmentId)
        return AttachmentDownloadMetadata(descriptors.single { it.id == attachmentId }.name, payloadSize.toLong())
    }
    override suspend fun saveMessageDownload(token: String, id: String, turnId: String, itemId: String, attachmentId: String,
        metadata: AttachmentDownloadMetadata, requireActive: () -> Unit, openOutput: () -> OutputStream) {
        downloads += listOf(token, id, turnId, itemId, attachmentId)
        assertEquals(payloadSize.toLong(), metadata.sizeBytes)
        val bytes = ByteArray(64 * 1024)
        openOutput().use { output ->
            var remaining = payloadSize
            while (remaining > 0) {
                requireActive()
                val count = minOf(bytes.size, remaining)
                output.write(bytes, 0, count)
                remaining -= count
                if (uncancellable) withContext(NonCancellable) { delay(delayMs) } else delay(delayMs)
            }
            requireActive()
        }
    }
    override suspend fun logout(token: String) {}
}

@OptIn(ExperimentalCoroutinesApi::class)
class MessageMediaStateTest {
    @Test fun explicitDownloadResumesAfterThePickerWithoutCachingOrChangingTheSource() = runTest {
        val file = MessageAttachment("download", "native:release", "preview.apk", "file", null, true,
            linkTarget = "/work/preview.apk")
        val api = MediaApi().apply { descriptors = listOf(file); payloadSize = 16 * 1024 * 1024 + 21 }
        val store = MediaStore()
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        val owner = controller.messageMediaOwner()
        val target = MessageMediaTarget("parent", "parent-turn", "message", file.id)
        val metadata = controller.readMessageDownloadMetadata(owner, target)
        assertEquals(file.name, metadata.name)
        assertEquals(api.payloadSize.toLong(), metadata.sizeBytes)
        assertTrue(api.downloads.isEmpty())
        api.descriptors = emptyList()
        controller.background(); controller.foreground(); runCurrent()
        assertNull("The picker can leave the source history page outside the loaded window.",
            messageAttachment(controller.state.value, target))

        var written = 0
        var closed = false
        controller.saveMessageDownload(owner, target, metadata) {
            object : OutputStream() {
                override fun write(byte: Int) { fail("Transfer must write chunks") }
                override fun write(bytes: ByteArray, offset: Int, count: Int) { written += count }
                override fun close() { closed = true }
            }
        }
        val request = listOf("access", "parent", "parent-turn", file.itemId, file.id)
        assertEquals(api.payloadSize, written)
        assertTrue(closed)
        assertEquals(listOf(request), api.downloadMetadataReads)
        assertEquals(listOf(request), api.downloads)
        assertTrue(api.reads.isEmpty())
        assertTrue(controller.state.value.messageMedia.isEmpty())
        assertNull(controller.state.value.mediaPreview)
        val wrongDevice = runCatching { controller.readMessageDownloadMetadata(owner.copy(deviceId = "other-device"), target) }
        assertTrue(wrongDevice.exceptionOrNull() is CancellationException)
        val unknown = runCatching { controller.readMessageDownloadMetadata(owner, target.copy(attachmentId = "unknown")) }
        assertEquals(404, (unknown.exceptionOrNull() as ApiFailure).status)
        assertEquals(1, api.downloadMetadataReads.size)
        controller.background()
    }

    @Test fun obsoleteDownloadCannotReturnBytesAfterLeavingAndReopeningTheChat() = runTest {
        val api = MediaApi().apply { delayMs = 100; uncancellable = true; payloadSize = 128 * 1024 }
        val controller = MobileController({ api }, MediaStore(), backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        val owner = controller.messageMediaOwner()
        val target = MessageMediaTarget("parent", "parent-turn", "message", "attachment-1")
        val metadata = controller.readMessageDownloadMetadata(owner, target)
        var bytesWritten = 0
        var closed = false
        val pending = async {
            runCatching {
                controller.saveMessageDownload(owner, target, metadata) {
                    object : OutputStream() {
                        override fun write(byte: Int) { fail("Transfer must write chunks") }
                        override fun write(bytes: ByteArray, offset: Int, count: Int) { bytesWritten += count }
                        override fun close() { closed = true }
                    }
                }
            }
        }
        runCurrent()
        assertEquals(64 * 1024, bytesWritten)
        assertEquals(1, api.downloads.size)
        controller.select("other"); runCurrent(); controller.select("parent"); runCurrent()
        advanceTimeBy(150); runCurrent()

        assertTrue(pending.await().exceptionOrNull() is CancellationException)
        assertEquals(64 * 1024, bytesWritten)
        assertTrue(closed)
        val obsoleteConsent = runCatching { controller.saveMessageDownload(owner, target, metadata) { error("Retired destination opened") } }
        assertTrue(obsoleteConsent.exceptionOrNull() is CancellationException)
        assertEquals(1, api.downloads.size)
        assertTrue(controller.state.value.messageMedia.isEmpty())
        controller.background()
    }

    @Test fun navigatingWhileForegroundKeepsImageLoadingActiveForTheNewChat() = runTest {
        val api = MediaApi(); val c = MobileController({ api }, MediaStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        assertTrue(c.state.value.mediaActive)
        c.requestMessageMedia("parent-turn", "message", "attachment-1"); runCurrent()
        assertNotNull(c.state.value.messageMedia.values.single().body)
        c.select("other"); runCurrent()
        assertTrue("Foreground chat navigation must preserve media availability", c.state.value.mediaActive)
        assertTrue(c.state.value.messageMedia.isEmpty())
        c.requestMessageMedia("other-turn", "message", "attachment-1"); runCurrent()
        assertEquals(listOf("parent", "other"), api.reads.map { it[1] })
        assertNotNull(c.state.value.messageMedia[MessageMediaTarget("other", "other-turn", "message", "attachment-1")]?.body)
        c.background(); assertFalse(c.state.value.mediaActive); assertTrue(c.state.value.messageMedia.isEmpty())
    }
    @Test fun visibleImageUsesLoadedSourceIdentityAndDoesNotPersistItsBytes() = runTest {
        val api = MediaApi(); val store = MediaStore(); val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.requestMessageMedia("parent-turn", "message", "attachment-1"); runCurrent()
        val key = MessageMediaTarget("parent", "parent-turn", "message", "attachment-1")
        assertEquals(listOf(listOf("access", "parent", "parent-turn", "native:item-1", "attachment-1")), api.reads)
        assertEquals(32, c.state.value.messageMedia[key]?.body?.bytes?.size)
        c.requestMessageMedia("parent-turn", "message", "attachment-1"); runCurrent()
        assertEquals("A visible cached image must not download again", 1, api.reads.size)
        c.previewMessageAttachment("parent-turn", "message", "attachment-1"); runCurrent()
        assertEquals(key, c.state.value.mediaPreview)
        assertFalse(WireJson.encodeToString(store.value).contains("messageMedia"))
        assertEquals("Keep draft", c.state.value.draft)
        c.background(); assertTrue(c.state.value.messageMedia.isEmpty()); assertNull(c.state.value.mediaPreview)
    }
    @Test fun unlistedOrUnavailableAttachmentsCannotReadAnArbitrarySourceItem() = runTest {
        val api = MediaApi().apply { descriptors = descriptors.map { it.copy(canOpen = false, unavailableReason = "Original file is missing") } }
        val c = MobileController({ api }, MediaStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        c.requestMessageMedia("foreign-turn", "message", "attachment-1")
        c.requestMessageMedia("parent-turn", "foreign-message", "attachment-1")
        c.requestMessageMedia("parent-turn", "message", "unknown")
        c.previewMessageAttachment("parent-turn", "message", "attachment-1"); runCurrent()
        assertTrue(api.reads.isEmpty())
        val key = MessageMediaTarget("parent", "parent-turn", "message", "attachment-1")
        assertEquals("Original file is missing", c.state.value.messageMedia[key]?.error)
        c.background()
    }
    @Test fun imageLoadsHaveTwoRequestConcurrencyAndSixteenMiBByteCache() = runTest {
        val api = MediaApi().apply { payloadSize = 8 * 1024 * 1024; delayMs = 100 }
        val c = MobileController({ api }, MediaStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        for (n in 1..3) c.requestMessageMedia("parent-turn", "message", "attachment-$n")
        runCurrent(); assertEquals(2, api.reads.size)
        advanceTimeBy(250); runCurrent()
        assertEquals(3, api.reads.size); assertEquals(2, api.peak)
        val retained = c.state.value.messageMedia.values.sumOf { it.body?.bytes?.size ?: 0 }
        assertEquals(16 * 1024 * 1024, retained)
        assertEquals(2, c.state.value.messageMedia.values.count { it.body != null })
        c.background()
    }
    @Test fun oversizedAndFailedMediaRetainCardErrorAndRetryOnlyExplicitly() = runTest {
        val api = MediaApi().apply { payloadSize = 8 * 1024 * 1024 + 1 }
        val c = MobileController({ api }, MediaStore(), backgroundScope) { 1000 }
        runCurrent(); c.foreground(); runCurrent()
        val key = MessageMediaTarget("parent", "parent-turn", "message", "attachment-1")
        c.requestMessageMedia("parent-turn", "message", "attachment-1"); runCurrent()
        assertNull(c.state.value.messageMedia[key]?.body); assertNotNull(c.state.value.messageMedia[key]?.error)
        c.requestMessageMedia("parent-turn", "message", "attachment-1"); runCurrent(); assertEquals(1, api.reads.size)
        api.payloadSize = 32; api.failure = ApiFailure(404, "The original file is no longer available.")
        c.retryMessageMedia("parent-turn", "message", "attachment-1"); runCurrent()
        assertEquals("The original file is no longer available.", c.state.value.messageMedia[key]?.error)
        api.failure = null; c.retryMessageMedia("parent-turn", "message", "attachment-1"); runCurrent()
        assertEquals(32, c.state.value.messageMedia[key]?.body?.bytes?.size)
        assertEquals(3, api.reads.size); assertEquals("Keep draft", c.state.value.draft); c.background()
    }
    @Test fun lateMediaCannotRepopulateAfterBackgroundSelectionOrAccountRemoval() = runTest {
        for (boundary in listOf("background", "selection", "logout")) {
            val api = MediaApi().apply { delayMs = 100; uncancellable = true }
            val c = MobileController({ api }, MediaStore(), backgroundScope) { 1000 }
            runCurrent(); c.foreground(); runCurrent()
            c.requestMessageMedia("parent-turn", "message", "attachment-1"); runCurrent()
            assertEquals(1, api.reads.size)
            when (boundary) { "background" -> c.background(); "selection" -> c.select("other"); else -> c.logout() }
            runCurrent(); advanceTimeBy(150); runCurrent()
            assertTrue("Late bytes crossed $boundary boundary", c.state.value.messageMedia.isEmpty())
            assertNull(c.state.value.mediaPreview); c.background()
        }
    }
    @Test fun upgradeRefetchesOverflowLinksAndResolvesTheExactNativeItem() = runTest {
        val historyRevisions = mutableListOf<String?>()
        val timelineRevisions = mutableListOf<String?>()
        val early = (1..8).map { number ->
            MessageAttachment("image-$number", "native-answer", "screen-$number.png", "file",
                canOpen = true, linkTarget = "C:/workspace/design/screen-$number.png")
        }
        val overflow = MessageAttachment("late-report", "native-answer", "review.md", "file",
            canOpen = true, linkTarget = "C:/workspace/design/review.md")
        val message = Message("answer", "assistant", "[Review](<${overflow.linkTarget}>)",
            attachments = early, attachmentsTruncated = true,
            additionalWorkspaceLinks = listOf(overflow), additionalWorkspaceLinksTruncated = false)
        val oldMessage = message.copy(additionalWorkspaceLinks = emptyList(), additionalWorkspaceLinksTruncated = null)
        assertTrue(oldMessage.hasOmittedMedia)
        assertFalse(message.hasOmittedMedia)
        val api = object : MediaApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                historyRevisions += revision
                return if (revision != null) Reply(notModified = true)
                    else Reply(HistoryPage(1, id, listOf(Turn("$id-turn", "completed", messages = listOf(message))),
                        revision = "same-native-turn", observedAt = 1))
            }

            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                timelineRevisions += revision
                return if (revision != null) Reply(notModified = true)
                    else Reply(TimelinePage(1, id, turnId, listOf(TimelineEvent(id = "answer", kind = "message", message = message)),
                        revision = "same-native-turn", observedAt = 1))
            }
        }.apply {
            caps = mediaCaps.copy(timeline = true)
            descriptors = early + overflow
        }
        val savedHistory = HistoryPage(1, "parent", listOf(Turn("parent-turn", "completed", messages = listOf(oldMessage))),
            revision = "same-native-turn", observedAt = 1)
        val savedTimeline = TimelinePage(1, "parent", "parent-turn", listOf(TimelineEvent(id = "answer", kind = "message", message = oldMessage)),
            revision = "same-native-turn", observedAt = 1)
        val store = MediaStore().apply {
            value = value.copy(session = mediaSession(api.caps), snapshots = mapOf("parent" to Snapshot(savedHistory, 1000, 9)),
                timelines = mapOf("parent" to TimelineSnapshot(savedTimeline, 1000, 9)))
        }
        val controller = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent()
        val target = MessageMediaTarget("parent", "parent-turn", message.id, overflow.id)
        assertNull(messageAttachment(controller.state.value, target))
        controller.foreground()
        runCurrent()

        assertEquals(listOf<String?>(null), historyRevisions)
        assertEquals(listOf<String?>(null), timelineRevisions)
        assertEquals(overflow, messageAttachment(controller.state.value, target))
        assertEquals(listOf(overflow), controller.state.value.history!!.turns.single().messages.single().additionalWorkspaceLinks)
        assertEquals(listOf(overflow), controller.state.value.timelines["parent-turn"]!!.page!!.events.single().message!!.additionalWorkspaceLinks)
        val metadata = controller.readMessageDownloadMetadata(controller.messageMediaOwner(), target)
        assertEquals(overflow.name, metadata.name)
        assertEquals(listOf(listOf("access", "parent", "parent-turn", overflow.itemId, overflow.id)), api.downloadMetadataReads)
        assertEquals("Keep draft", controller.state.value.draft)
        controller.background()
    }

    @Test fun upgradeRefetchesLegacyHistoryAndTimelineMetadataBeforeReusingRevisions() = runTest {
        val historyRevisions = mutableListOf<String?>(); val timelineRevisions = mutableListOf<String?>()
        val api = object : MediaApi() {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                historyRevisions += revision
                return if (revision != null) Reply(notModified = true) else Reply(page(id))
            }
            override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> {
                timelineRevisions += revision
                return if (revision != null) Reply(notModified = true) else Reply(TimelinePage(1, id, turnId, listOf(TimelineEvent("message", "message", message = page(id).turns.single().messages.single())), revision = "source-with-media", observedAt = 1))
            }
        }.apply { caps = mediaCaps.copy(timeline = true) }
        val oldHistory = api.page("parent").copy(turns = listOf(Turn("parent-turn", "completed", messages = listOf(Message("message", "user", "Saved request")))))
        val oldTimeline = TimelinePage(1, "parent", "parent-turn", listOf(TimelineEvent("message", "message", message = oldHistory.turns.single().messages.single())), revision = "source-with-media", observedAt = 1)
        val store = MediaStore().apply { value = value.copy(session = mediaSession(api.caps), snapshots = mapOf("parent" to Snapshot(oldHistory, 1000)), timelines = mapOf("parent" to TimelineSnapshot(oldTimeline, 1000, 1))) }
        val c = MobileController({ api }, store, backgroundScope) { 1000 }
        runCurrent(); assertEquals("Saved request", c.state.value.history!!.turns.single().messages.single().text)
        c.foreground(); runCurrent()
        assertEquals(listOf<String?>(null), historyRevisions); assertEquals(listOf<String?>(null), timelineRevisions)
        assertEquals(3, c.state.value.history!!.turns.single().messages.single().attachments.size)
        assertEquals(3, c.state.value.timelines["parent-turn"]!!.page!!.events.single().message!!.attachments.size)
        assertEquals("Keep draft", c.state.value.draft); c.background()
    }
}
