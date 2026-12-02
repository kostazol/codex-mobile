package dev.codex.mobile

import java.io.IOException
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class SavedServerNamesTest {
    private val work = "https://work.example.invalid"
    private val home = "https://home.example.invalid"

    private fun session(prefix: String) =
        Session(1, "$prefix-server", "$prefix-account", Capabilities(), "$prefix-device",
            "$prefix-access", "$prefix-refresh", Long.MAX_VALUE, Long.MAX_VALUE)

    private class Disk(var encoded: String) : PrivateStore {
        var refuse = false
        override suspend fun load() = decodePrivateState(encoded)
        override suspend fun save(value: SavedState) {
            if (refuse) throw IOException("Synthetic private storage refusal.")
            encoded = encodePrivateState(privateStateForWrite(value, 1000))
        }
    }

    @Test fun namesFollowProfilesAcrossSwitchAndRestoreWithoutChangingPairingOrDrafts() = runTest {
        val workPairing = session("work")
        val homePairing = session("home")
        val disk = Disk("""
            {"schemaVersion":2,"active":{"serverUrl":"$work","session":${WireJson.encodeToString(workPairing)},
            "selectedId":"same","drafts":{"same":"Work draft"}},"inactive":[{"serverUrl":"$home",
            "session":${WireJson.encodeToString(homePairing)},"selectedId":"same","drafts":{"same":"Home draft"}}]}
        """.trimIndent())
        val repository = PrivateStateRepository(disk) { 1000 }
        val original = repository.restore()
        assertTrue(original.serverNames().isEmpty())
        repository.renameServer(work, "  Рабочий ПК  ")
        repository.renameServer(home, "Домашний ПК")
        assertEquals(original.copy(serverName = "Рабочий ПК",
            inactiveServers = original.inactiveServers.map { it.copy(serverName = "Домашний ПК") }), repository.value)

        repository.selectServer(home) {}
        val restored = PrivateStateRepository(disk) { 1000 }.restore()
        assertEquals(home, restored.serverUrl)
        assertEquals("Home draft", restored.drafts["same"])
        assertEquals(homePairing, restored.session)
        assertEquals("Work draft", restored.inactiveServers.single().drafts["same"])
        assertEquals(workPairing, restored.inactiveServers.single().session)
        assertEquals(mapOf(work to "Рабочий ПК", home to "Домашний ПК"), restored.serverNames())
    }

    @Test fun invalidOrFailedRenameDoesNotChangeExistingName() = runTest {
        val disk = Disk(encodePrivateState(SavedState(serverUrl = work, session = session("work"), serverName = "Work")))
        val repository = PrivateStateRepository(disk) { 1000 }
        repository.restore()
        val invalidNames = listOf("x".repeat(MAX_SERVER_NAME_LENGTH + 1), "First\nSecond", "First\u2028Second")
        for (name in invalidNames) {
            assertTrue(runCatching { repository.renameServer(work, name) }.exceptionOrNull() is IllegalArgumentException)
        }
        disk.refuse = true
        assertTrue(runCatching { repository.renameServer(work, "Changed") }.exceptionOrNull() is IOException)
        assertEquals(mapOf(work to "Work"), repository.value.serverNames())
        assertEquals(repository.value, disk.load())

        disk.refuse = false
        repository.renameServer(work, "  ")
        assertTrue(disk.load().serverNames().isEmpty())
        assertEquals(work, disk.load().serverUrl)
    }
}
