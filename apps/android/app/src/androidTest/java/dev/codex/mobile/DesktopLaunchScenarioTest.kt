package dev.codex.mobile

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class DesktopLaunchScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    @Test fun remoteDesktopLaunchHasExplicitStartAndReadOnlyRecoveryWithoutChatControls() {
        val initial = DesktopApplicationStatus(1, true, false, "00000000-0000-4000-8000-000000000001", true, null)
        val state = mutableStateOf(DesktopApplicationUiState(status = initial))
        val calls = mutableListOf<String>()
        val actions = object : DesktopApplicationUiActions {
            override fun refresh() { calls += "refresh" }
            override fun start() { calls += "start"; state.value = state.value.copy(busy = true) }
            override fun stop() { calls += "stop" }
        }
        compose.setFixtureContent { ChatTheme("dark") { Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp)) { DesktopApplicationSettings(state.value, actions) } } }
        compose.onNodeWithTag("desktop-start").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("desktop-start").assertIsNotEnabled(); compose.onNodeWithTag("desktop-refresh").assertIsNotEnabled()
        compose.runOnIdle { state.value = state.value.copy(busy = false, uncertain = true) }
        compose.onNodeWithTag("desktop-start").assertIsNotEnabled(); compose.onNodeWithTag("desktop-refresh").assertIsEnabled().performClick()
        compose.runOnIdle { state.value = DesktopApplicationUiState(status = initial.copy(running = true, canStart = false)) }
        compose.onNodeWithTag("desktop-start").assertIsNotEnabled()
        compose.runOnIdle { state.value = DesktopApplicationUiState(status = initial.copy(supported = false, running = null, canStart = false, hostInstance = null)) }
        compose.onNodeWithTag("desktop-start").assertDoesNotExist(); compose.onNodeWithTag("desktop-refresh").assertIsEnabled()
        compose.runOnIdle { assertEquals(listOf("start", "refresh"), calls) }
    }
}
