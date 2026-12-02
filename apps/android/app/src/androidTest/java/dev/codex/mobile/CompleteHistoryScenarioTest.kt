package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Surface
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Synthetic production-component proof; no upstream or physical-phone parity claim. */
class CompleteHistoryScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun longFinalAnswerRendersItsTailAndCopiesTheEntireSource() {
        val fixture = ComposerReferenceFixture()
        val source = ("Сохранить всю информацию 🙂 [источник](https://example.invalid)\n\n").repeat(220) +
            "| Вариант | Что показано |\n| --- | --- |\n| Три задачи | Полное описание |\n\nFINAL_END"
        assertTrue(source.toByteArray().size > 8192)
        val message = WireJson.decodeFromString<Message>(WireJson.encodeToString(Message("long-final", "assistant", source)))
        var clipboard: androidx.compose.ui.platform.ClipboardManager? = null
        try {
            compose.setFixtureContent {
                clipboard = LocalClipboardManager.current
                ChatTheme("dark") { Surface { Column(Modifier.fillMaxSize().safeDrawingPadding().verticalScroll(rememberScrollState()).padding(16.dp)) {
                    MessageView(message, "turn", ScreenState(selectedId = "reference-chat"), fixture.controller)
                } } }
            }
            compose.onNodeWithText("FINAL_END").performScrollTo().assertIsDisplayed()
            compose.onNodeWithText(compose.activity.getString(R.string.ui_preview_shortened)).assertDoesNotExist()
            compose.onNodeWithTag("history-copy-long-final").performScrollTo().performClick()
            compose.runOnIdle { assertEquals(source, clipboard!!.getText()!!.text) }
        } finally { fixture.close() }
    }
}
