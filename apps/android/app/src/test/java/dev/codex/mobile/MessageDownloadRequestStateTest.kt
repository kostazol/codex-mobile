package dev.codex.mobile

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.jsonObject
import org.junit.Assert.*
import org.junit.Test

class MessageDownloadRequestStateTest {
    private val target = MessageMediaTarget("chat", "turn", "answer", "file")
    private val owner = MessageMediaUiOwner(UiConnection("https://download.example.invalid", "server", "account"),
        "chat", target, true, "device", 42)
    private fun confirmed() = ConfirmedMessageDownload(MessageDownloadRequest(owner, target, "source.bin", "application/octet-stream"),
        AttachmentDownloadMetadata("original-source.bin", 12L * 1024 * 1024, "native-source-item", target))

    @Test fun savedRequestRestoresExactConfirmedMetadataIncludingTransientSourceFences() {
        val original = confirmed()
        val restored = requireNotNull(restoreMessageDownload(original.savedState()))
        assertEquals(original, restored)
        assertEquals("native-source-item", restored.metadata.sourceItemId)
        assertEquals(target, restored.metadata.target)
        assertEquals(12 * 1024 * 1024L, restored.metadata.sizeBytes)
    }

    @Test fun restoredRequestKeepsEveryOriginalOwnerFence() {
        val restored = requireNotNull(restoreMessageDownload(confirmed().savedState())).request
        assertTrue(restored.matches(owner.copy(preview = null, active = false)))
        val retired = listOf(owner.copy(connection = owner.connection.copy(origin = "https://another.example.invalid")),
            owner.copy(connection = owner.connection.copy(serverId = "another-server")),
            owner.copy(connection = owner.connection.copy(accountEpoch = "another-account")),
            owner.copy(deviceId = "another-device"), owner.copy(selectedId = "another-chat"),
            owner.copy(downloadSelection = 0), owner.copy(downloadSelection = owner.downloadSelection + 1))
        retired.forEach { assertFalse("Restoration must not rebind the request to $it", restored.matches(it)) }
    }

    @Test fun missingMalformedOrFutureSavedStateCannotRestoreARequest() {
        assertNull(restoreMessageDownload(""))
        assertNull(restoreMessageDownload("{"))
        val saved = WireJson.parseToJsonElement(confirmed().savedState()).jsonObject
        val future = JsonObject(saved + ("schemaVersion" to JsonPrimitive(2)))
        assertNull(restoreMessageDownload(future.toString()))
        assertNull(restoreMessageDownload(" ".repeat(32 * 1024 + 1)))
    }

    @Test fun inconsistentSourceTargetCannotReachThePicker() {
        val source = confirmed()
        assertTrue(runCatching { source.copy(metadata = source.metadata.copy(target = target.copy(threadId = "another-chat"))).savedState() }
            .exceptionOrNull() is IllegalArgumentException)
    }
}
