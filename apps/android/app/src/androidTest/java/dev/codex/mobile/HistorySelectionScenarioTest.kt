package dev.codex.mobile

import android.content.ClipboardManager
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Surface
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import java.util.regex.Pattern
import kotlin.math.roundToInt
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class HistorySelectionScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun selectionHandleCopiesAcrossNumberedListItems() {
        val first = "Review https://example.invalid/a/long/path/that/wraps/in/the/first/item"
        val second = "Verify the result"
        val source = "Checklist for the candidate\n\n1. $first\n2. $second\n3. Leave this item unselected"
        val fixture = ComposerReferenceFixture()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        val clipboard = compose.activity.getSystemService(ClipboardManager::class.java)
        try {
            compose.setFixtureContent {
                ChatTheme("dark") {
                    Surface {
                        Column(
                            Modifier.fillMaxSize().safeDrawingPadding().verticalScroll(rememberScrollState()).padding(16.dp)
                        ) {
                            MessageView(Message("selection-answer", "assistant", source), "turn", ScreenState(selectedId = "reference-chat"), fixture.controller)
                        }
                    }
                }
            }
            val firstItem = item(first)
            val secondItem = item(second)
            val start = firstItem.characterBounds("Review", 2).center
            val lastCharacter = secondItem.characterBounds(second, second.lastIndex)
            firstItem.performTouchInput { longClick(start) }

            // The popup handles are separate Compose windows. Use their actual
            // screen coordinates to send a drag through the Android input stack.
            val handles = compose.onAllNodes(SemanticsMatcher("text selection handle") { node ->
                node.config.any { it.key.name == "SelectionHandleInfo" }
            }, useUnmergedTree = true)
            compose.waitUntil(3000) { handles.fetchSemanticsNodes().size == 2 }
            val endHandle = handles.fetchSemanticsNodes().maxBy { it.positionOnScreen.x }
            val inset = Offset(endHandle.size.width / 2f, endHandle.size.height / 2f)
            val grabPoint = endHandle.positionOnScreen + inset
            val endPoint = secondItem.fetchSemanticsNode().positionOnScreen +
                Offset(lastCharacter.right + inset.x, lastCharacter.center.y) + inset
            assertTrue("Drag the selection handle into the second list item", device.swipe(
                grabPoint.x.roundToInt(), grabPoint.y.roundToInt(), endPoint.x.roundToInt(), endPoint.y.roundToInt(), 60
            ))

            val copyLabel = compose.activity.getString(android.R.string.copy)
            val copy = device.wait(Until.findObject(By.text(Pattern.compile(Pattern.quote(copyLabel), Pattern.CASE_INSENSITIVE)).enabled(true)), 3000)
            checkNotNull(copy) { "Android must offer Copy for the dragged selection" }.click()
            compose.runOnIdle {
                assertEquals("$first\n2. $second", clipboard.primaryClip?.getItemAt(0)?.text?.toString())
            }
        } finally {
            fixture.close()
        }
    }

    private fun item(text: String) = compose.onNode(
        hasText(text, substring = true) and SemanticsMatcher.keyIsDefined(SemanticsActions.GetTextLayoutResult),
        useUnmergedTree = true
    ).assertIsDisplayed()

    private fun SemanticsNodeInteraction.characterBounds(text: String, index: Int): Rect {
        val layouts = mutableListOf<TextLayoutResult>()
        performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
        val layout = layouts.single()
        val offset = layout.layoutInput.text.text.indexOf(text)
        check(offset >= 0) { "Expected $text in the rendered message" }
        return layout.getBoundingBox(offset + index)
    }
}
