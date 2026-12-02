package dev.codex.mobile

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class DictationRoutingTest {
    private val provider = DictationTranscriber { id, _ -> DictationResult(id, "fallback") }

    @Test fun confirmedSecondaryServerWinsOverActiveLegacyBridgeAndConfiguredProvider() = runTest {
        val checked = mutableListOf<String>()
        val routing = DictationRouting(
            inspect = { origin ->
                checked += origin
                if (origin == "active") DictationServerStatus.Legacy else DictationServerStatus.Available
            },
            server = { origin -> DictationTranscriber { id, _ -> DictationResult(id, origin) } },
            fallback = { error("The custom provider should remain unused.") }
        )
        val statuses = routing.observe(listOf("active", "secondary"))
        val result = routing.select(statuses).transcribe("id", byteArrayOf())
        assertEquals(setOf("active", "secondary"), checked.toSet())
        assertEquals(DictationResult("id", "secondary"), result)
    }

    @Test fun providerIsSelectedOnlyWhenEverySavedServerConfirmsUnavailability() = runTest {
        val routing = DictationRouting(
            inspect = { origin ->
                if (origin == "offline") error("Offline")
                DictationServerStatus.Unavailable
            },
            server = { error("No saved server should be selected.") },
            fallback = { provider }
        )
        val unknown = routing.observe(listOf("api-key", "offline"))
        assertEquals(DictationServerStatus.Unknown, unknown["offline"])
        val failure = assertThrows(DictationRouteFailure::class.java) { routing.select(unknown) }
        assertEquals(DictationProblemKind.ServersUnverified, failure.problem.kind)
        assertSame(provider, routing.select(routing.observe(listOf("api-key", "disabled"))))
    }

    @Test fun missingProviderIsRequestedOnlyAfterAllSavedServersAreChecked() = runTest {
        val routing = DictationRouting({ DictationServerStatus.Unavailable }, { error("No server") }, { null })
        val statuses = routing.observe(listOf("api-key", "disabled"))
        val failure = assertThrows(DictationRouteFailure::class.java) { routing.select(statuses) }
        assertEquals(DictationProblemKind.ProviderSetup, failure.problem.kind)
    }

    @Test fun transcriptFromAnotherPcEditsOnlyTheSelectedPcsDraft() = runTest {
        val selected = "https://selected.example.invalid"
        val source = "https://source.example.invalid"
        val chat = "shared-chat"
        val selectedApi = object : WriteBoundaryApi(writeSession("selected")) {
            override suspend fun identity(token: String) = super.identity(token).copy(capabilities = Capabilities())
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult =
                error("The selected PC cannot transcribe.")
        }
        val sourceApi = object : VoiceBoundaryApi("source") {
            override suspend fun dictationAvailable(token: String) = true
        }
        val disk = WriteBoundaryStore(SavedState(serverUrl = selected, session = selectedApi.session,
            selectedId = chat, drafts = mapOf(chat to "Selected draft"), inactiveServers = listOf(
                SavedState(serverUrl = source, session = sourceApi.session, selectedId = chat, drafts = mapOf(chat to "Other draft"))
            )))
        val controller = MobileController({ if (it == selected) selectedApi else sourceApi }, disk, backgroundScope,
            captureFactory = { ReadyVoiceCapture() }, now = { 1000 })
        try {
            runCurrent()
            controller.foreground()
            runCurrent()
            controller.startMainDictation()
            runCurrent()
            controller.finishRecordedDictation()
            runCurrent()
            assertEquals(selected, controller.state.value.serverUrl)
            assertEquals("Selected draft Reviewed words", controller.state.value.draft)
            assertEquals("Other draft", disk.value.inactiveServers.single().drafts[chat])
            assertEquals(1, sourceApi.transcriptions.size)
            assertTrue(selectedApi.sends.isEmpty())
            assertTrue(sourceApi.sends.isEmpty())
        } finally {
            controller.background()
        }
    }
}
