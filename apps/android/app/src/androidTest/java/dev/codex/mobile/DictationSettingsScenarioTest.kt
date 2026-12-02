package dev.codex.mobile

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.runtime.State
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertContentDescriptionEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTextReplacement
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class DictationSettingsScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun listsOnlyPcsThatSupportTranscriptionAndKeepsProviderSetupAvailable() {
        val available = "https://available.example.invalid"
        val legacy = "https://legacy.example.invalid"
        val unavailable = "https://unavailable.example.invalid"
        val unknown = "https://unknown.example.invalid"
        val unchecked = "https://unchecked.example.invalid"
        val removed = "https://removed.example.invalid"
        val state = mutableStateOf(ScreenState(
            savedServers = listOf(available, legacy, unavailable, unknown, unchecked),
            dictationServerStatuses = mapOf(
                available to DictationServerStatus.Available,
                legacy to DictationServerStatus.Legacy,
                unavailable to DictationServerStatus.Unavailable,
                unknown to DictationServerStatus.Unknown,
                removed to DictationServerStatus.Available
            )
        ))
        var refreshes = 0
        showSettings(state, refresh = { refreshes++ })
        val heading = compose.onNodeWithTag("dictation-providers-title").assertIsDisplayed()
        val refresh = compose.onNodeWithTag("dictation-servers-refresh").assertIsDisplayed().assertIsEnabled()
        refresh.assertContentDescriptionEquals(compose.activity.getString(R.string.dictation_servers_refresh))
        assertEquals(heading.fetchSemanticsNode().boundsInRoot.center.y, refresh.fetchSemanticsNode().boundsInRoot.center.y, 1f)
        refresh.performClick()
        compose.runOnIdle { assertEquals(1, refreshes) }
        compose.onNodeWithTag("dictation-server-$available").assertIsDisplayed()
            .assertTextEquals(compose.activity.getString(R.string.dictation_server_available))
        compose.onNodeWithTag("dictation-server-$legacy").assertIsDisplayed()
            .assertTextEquals(compose.activity.getString(R.string.dictation_server_legacy))
        for (origin in listOf(unavailable, unknown, unchecked, removed)) {
            compose.onNodeWithTag("dictation-server-$origin").assertDoesNotExist()
        }
        compose.onNodeWithTag("dictation-provider-endpoint").assertDoesNotExist()
        compose.onNodeWithTag("dictation-provider-add").performScrollTo().assertIsDisplayed().assertIsEnabled()

        compose.runOnIdle { state.value = state.value.copy(dictationCapabilitiesBusy = true) }
        refresh.assertIsNotEnabled()
        compose.onNodeWithTag("dictation-provider-add").performScrollTo().assertIsEnabled().performClick()
        compose.onNodeWithTag("dictation-provider-endpoint").assertIsDisplayed().assertIsEnabled()
        compose.onNodeWithTag("dictation-provider-model").assertTextContains(DEFAULT_DICTATION_PROVIDER_MODEL)
        compose.onNodeWithTag("dictation-provider-key").assertIsEnabled()
        compose.onNodeWithTag("dictation-provider-cancel").performClick()
        compose.onNodeWithTag("dictation-provider-endpoint").assertDoesNotExist()
        compose.onNodeWithTag("dictation-provider-add").performScrollTo().assertIsEnabled()
        compose.runOnIdle {
            state.value = state.value.copy(dictationCapabilitiesBusy = false, dictationServerStatuses = emptyMap())
        }
        refresh.performScrollTo().assertIsDisplayed().assertIsEnabled()
    }

    @Test fun addsAnIndependentProviderWithoutSavedPcs() {
        val state = mutableStateOf(ScreenState())
        val address = "speech.example.invalid"
        val baseUrl = "https://$address/v1"
        var saved: Triple<String, String, String?>? = null
        showSettings(state) { url, model, key ->
            saved = Triple(url, model, key)
            val provider = validateDictationProviderSettings(url, model, key)
            state.value = state.value.copy(dictationProvider = DictationProviderUiState(provider.endpoint, model, key != null))
            true
        }

        compose.onNodeWithTag("dictation-servers-refresh").assertDoesNotExist()
        compose.onNodeWithTag("dictation-provider-add").performScrollTo().assertIsEnabled().performClick()
        compose.onNodeWithTag("dictation-provider-model").assertTextContains(DEFAULT_DICTATION_PROVIDER_MODEL)
        compose.onNodeWithTag("dictation-provider-endpoint").performTextReplacement(address)
        compose.onNodeWithTag("dictation-provider-save").assertIsEnabled().performClick()
        compose.runOnIdle {
            assertEquals(Triple(address, DEFAULT_DICTATION_PROVIDER_MODEL, null), saved)
            assertEquals("$baseUrl/audio/transcriptions", state.value.dictationProvider.endpoint)
        }
        compose.onNodeWithTag("dictation-provider-endpoint").assertDoesNotExist()
        compose.onNodeWithTag("dictation-provider-edit").performScrollTo().assertIsEnabled().performClick()
        compose.onNodeWithTag("dictation-provider-endpoint").assertTextContains(baseUrl)
    }

    private fun showSettings(
        state: State<ScreenState>,
        refresh: () -> Unit = {},
        save: suspend (String, String, String?) -> Boolean = { _, _, _ -> false }
    ) = compose.setFixtureContent {
        ChatTheme("dark") {
            Box(Modifier.fillMaxSize().safeDrawingPadding()) {
                DictationSettings(state.value, refresh = refresh, save = save, clear = { false })
            }
        }
    }
}
