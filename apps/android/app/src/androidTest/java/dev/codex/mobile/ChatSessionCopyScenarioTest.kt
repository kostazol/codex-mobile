package dev.codex.mobile

import android.content.ClipboardManager
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class ChatSessionCopyScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun copiesTheExactSessionIdDesktopLinkAndWorkingDirectoryFromAChild() {
        val id = "agent name/β?1"
        val path = """\\pc\repo root\проект"""
        val requests = mutableListOf<String>()
        showMenu(mutableStateOf(id)) { requests += it; path }

        openCopyMenu()
        compose.onNodeWithTag("menu-copy-session-id").assertIsEnabled().performClick()
        assertCompletedCopy(id)

        openCopyMenu()
        compose.onNodeWithTag("menu-copy-deep-link").assertIsEnabled().performClick()
        assertCompletedCopy("codex://threads/agent%20name%2F%CE%B2%3F1")

        openCopyMenu()
        compose.onNodeWithTag("menu-copy-working-directory").assertIsEnabled().performClick()
        assertCompletedCopy(path)
        compose.runOnIdle { assertEquals(listOf(id), requests) }
    }

    @Test fun unavailableOrLateWorkingDirectoryDoesNotReplaceTheClipboard() {
        val selected = mutableStateOf("previous-child")
        val latePath = CompletableDeferred<String?>()
        var blockDirectoryRead = false
        showMenu(selected) {
            if (blockDirectoryRead) withContext(NonCancellable) { latePath.await() }
            else throw ApiFailure(404, "Synthetic session unavailable")
        }
        openCopyMenu()
        compose.onNodeWithTag("menu-copy-session-id").performClick()
        assertCompletedCopy("previous-child")

        openCopyMenu()
        compose.onNodeWithTag("menu-copy-working-directory").performClick()
        compose.onNodeWithTag("copy-working-directory-unavailable", useUnmergedTree = true).assertIsDisplayed()
        assertClipboard("previous-child")

        compose.runOnIdle { blockDirectoryRead = true }
        compose.onNodeWithTag("menu-copy-working-directory").performClick()
        compose.onNodeWithTag("copy-working-directory-loading", useUnmergedTree = true).assertIsDisplayed()
        compose.runOnIdle { selected.value = "current-child" }
        compose.onNodeWithTag("menu-copy-session").assertIsDisplayed()
        compose.runOnIdle { latePath.complete("/another/session") }
        assertClipboard("previous-child")
    }

    private fun showMenu(selected: State<String>, readDirectory: suspend (String) -> String?) {
        compose.setFixtureContent {
            ChatTheme("dark") {
                var expanded by remember { mutableStateOf(false) }
                Box(Modifier.fillMaxSize().safeDrawingPadding()) {
                    Box {
                        TextButton(onClick = { expanded = true }, modifier = Modifier.testTag("test-chat-options")) {
                            Text(stringResource(R.string.ui_chat_options))
                        }
                        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
                            ChatOptionsMenuItems(ScreenState(selectedId = selected.value, isSubagent = true).chatMenuUi(),
                                onStatus = {}, onNewChat = {}, onSubagents = {}, onRefresh = {},
                                onCopied = { expanded = false }, readWorkingDirectory = readDirectory,
                                isMenuOpen = { expanded })
                        }
                    }
                }
            }
        }
    }

    private fun openCopyMenu() {
        compose.onNodeWithTag("test-chat-options").performClick()
        compose.onNodeWithTag("menu-copy-session").assertIsEnabled().performClick()
    }

    private fun assertClipboard(expected: String) = compose.runOnIdle {
        val clipboard = compose.activity.getSystemService(ClipboardManager::class.java)
        assertEquals(expected, clipboard?.primaryClip?.getItemAt(0)?.text?.toString())
    }

    private fun assertCompletedCopy(expected: String) {
        compose.waitUntil(5000) { compose.onAllNodesWithTag("menu-copy-session-id").fetchSemanticsNodes().isEmpty() }
        assertClipboard(expected)
    }
}
