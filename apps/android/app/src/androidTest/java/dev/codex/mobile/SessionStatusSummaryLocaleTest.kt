package dev.codex.mobile

import android.content.res.Configuration
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.Locale
import kotlin.math.cos
import kotlin.math.sin
import kotlin.math.roundToInt
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Synthetic Russian/large-font popup; no physical profile or original-app parity claim. */
class SessionStatusSummaryLocaleTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    @Test fun russianCountdownIsCompactAndUnknownOrElapsedResetNeverInventsQuota() {
        val now = System.currentTimeMillis()
        val receivedNanos = System.nanoTime()
        var currentNanos = receivedNanos
        fun page(window: LimitWindow, savedAt: Long? = null) = SessionStatusPage(threadId = "synthetic", context = ContextUsage(63900, 100000, 36100, 63.9, savedAt = savedAt),
            limits = listOf(LimitBucket("codex", "Codex", secondary = window)), observedAt = now)
        val state = mutableStateOf(ScreenState(selectedId = "synthetic", sessionStatusReceivedNanos = receivedNanos,
            sessionStatus = page(LimitWindow(25.0, 10080, now + 3 * 86_400_000L + 43_200_000 + 17 * 60_000), savedAt = now - 60000)))
        var clicks = 0
        val details = mutableStateOf(false)
        val actions = object : SessionStatusUiActions {
            override fun closeSessionStatus() { details.value = false }
            override fun refreshSessionStatus() {}
        }
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val configuration = Configuration(context.resources.configuration).apply { setLocale(Locale.forLanguageTag("ru")); fontScale = 1.3f }
        val resources = context.createConfigurationContext(configuration).resources
        compose.setFixtureContent {
            val density = LocalDensity.current.density
            CompositionLocalProvider(LocalResources provides resources, LocalConfiguration provides configuration, LocalDensity provides Density(density, 1.3f)) {
                ChatTheme("dark") { Surface(Modifier.fillMaxSize()) {
                    Box(Modifier.fillMaxSize().safeDrawingPadding()) {
                        Box(Modifier.align(Alignment.TopEnd).size(48.dp)) {
                            if (!details.value) DropdownMenu(expanded = true, onDismissRequest = {}) {
                                ChatOptionsMenuItems(state.value, onStatus = { clicks++; details.value = true }, onNewChat = {}, onSubagents = {}, onRefresh = {})
                            }
                            if (details.value) SessionStatusSheet(state.value.sessionStatusUi(), actions, monotonicNanos = { currentNanos })
                        }
                    }
                } }
            }
        }
        fun capture(name: String) {
            compose.waitForIdle()
            val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
            device.waitForIdle()
            android.os.SystemClock.sleep(600)
            assertTrue(device.takeScreenshot(File(context.getExternalFilesDir(null), name)))
        }
        try {
        compose.onNodeWithTag("status-limits-summary", useUnmergedTree = true).assertTextEquals("Осталось 25%")
        compose.onNodeWithTag("status-context-summary", useUnmergedTree = true).assertDoesNotExist()
        compose.onNodeWithTag("menu-new-chat").assertTextContains("Новый чат").assertIsNotEnabled()
        compose.onNodeWithTag("menu-rename-chat").assertTextContains("Переименовать чат").assertIsNotEnabled()
        compose.onNodeWithText("Новый чат в этом проекте").assertDoesNotExist()
        compose.onNodeWithText("Субагенты").assertIsDisplayed()
        compose.onNodeWithText("Обновить").assertIsDisplayed()
        // Check actual painted quarters, not just a semantics value that could
        // stay correct while the native icon itself stops updating.
        fun assertQuarters(expected: Int) {
            val icon = compose.onNodeWithTag("status-quota-icon", useUnmergedTree = true)
            val remaining = state.value.sessionStatus?.limits?.firstOrNull()?.let { listOfNotNull(it.primary, it.secondary).minOf { window -> window.remainingPercent } }
            if (remaining != null) icon.assert(SemanticsMatcher.expectValue(androidx.compose.ui.semantics.SemanticsProperties.ProgressBarRangeInfo,
                androidx.compose.ui.semantics.ProgressBarRangeInfo(remaining.toFloat(), 0f..100f)))
            var painted = emptyList<Boolean>()
            try {
                // Popup semantics/layout can commit before Android's RenderThread
                // presents that frame. Wait for the pixels, not a fixed sleep.
                compose.waitUntil(2000) {
                    val pixels = icon.captureToImage().toPixelMap()
                    painted = (0..3).map { quarter ->
                        val angle = Math.toRadians(-45.0 + quarter * 90)
                        val x = (pixels.width / 2.0 + cos(angle) * pixels.width * 9 / 22).roundToInt()
                        val y = (pixels.height / 2.0 + sin(angle) * pixels.height * 9 / 22).roundToInt()
                        (x - 1..x + 1).flatMap { px -> (y - 1..y + 1).map { py -> pixels[px, py].luminance() } }.max() > .2f
                    }
                    painted == (0..3).map { it < expected }
                }
            } catch (failure: Throwable) {
                capture("session-status-quarters-failure.png")
                File(context.getExternalFilesDir(null), "session-status-quarters-diagnostic.txt").writeText("remaining=$remaining; expected=$expected; painted=$painted\n" + compose.onRoot(useUnmergedTree = true).printToString())
                throw failure
            }
            assertEquals((0..3).map { it < expected }, painted)
        }
        assertQuarters(1)
        capture("session-status-menu-ru.png")
        fun openDetails() {
            compose.onNodeWithTag("session-status-open").assertIsEnabled().performClick()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("session-status-sheet").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("session-status-details").performScrollToNode(hasTestTag("status-reset-countdown"))
        }
        fun closeDetails() {
            compose.onNodeWithTag("session-status-close").assertIsEnabled().performClick()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("session-status-sheet").fetchSemanticsNodes().isEmpty() }
        }
        fun advance(seconds: Long) {
            compose.mainClock.autoAdvance = false
            compose.runOnIdle { currentNanos += seconds * 1_000_000_000 }
            compose.mainClock.advanceTimeBy(seconds * 1000 + 100)
            compose.waitForIdle()
            compose.mainClock.autoAdvance = true
        }
        openDetails()
        compose.onNodeWithTag("session-status-details").performScrollToNode(hasTestTag("status-context-saved"))
        compose.onNodeWithTag("status-context-saved").assertIsDisplayed().assertTextContains("Последний сохранённый замер", substring = true)
        compose.onNodeWithTag("session-status-details").performScrollToNode(hasTestTag("status-reset-countdown"))
        compose.onNodeWithTag("status-reset-countdown").performScrollTo().assertIsDisplayed().assertTextEquals("До сброса: 3 дн. 12 ч. 17 мин.")
        capture("session-status-details-ru.png")
        advance(60)
        compose.onNodeWithTag("status-reset-countdown").assertTextEquals("До сброса: 3 дн. 12 ч. 16 мин.")
        closeDetails()
        listOf(0.0 to 0, .1 to 1, 25.0 to 1, 25.1 to 2, 50.0 to 2, 50.1 to 3, 75.0 to 3, 75.1 to 4, 100.0 to 4).forEach { (remaining, quarters) ->
            compose.runOnIdle { state.value = state.value.copy(sessionStatus = page(LimitWindow(remaining, 10080, null))) }
            assertQuarters(quarters)
        }
        compose.runOnIdle { state.value = state.value.copy(sessionStatus = page(LimitWindow(80.0, 10080, null)).copy(
            limits = listOf(LimitBucket("codex", "Codex", primary = LimitWindow(18.0), secondary = LimitWindow(80.0))))) }
        assertQuarters(1)
        compose.runOnIdle { state.value = state.value.copy(sessionStatus = null) }
        assertQuarters(0)
        compose.onNodeWithTag("status-quota-icon", useUnmergedTree = true).assert(SemanticsMatcher.expectValue(
            androidx.compose.ui.semantics.SemanticsProperties.StateDescription, "Остаток лимита неизвестен"))
        compose.onNodeWithTag("status-quota-icon", useUnmergedTree = true).assert(SemanticsMatcher.keyNotDefined(androidx.compose.ui.semantics.SemanticsProperties.ProgressBarRangeInfo))
        // Empty and unknown both have unpainted quarters. The quarter check can
        // settle on the preceding empty frame; wait for the unknown dash itself.
        var unknownCenter = 0f
        compose.waitUntil(2000) {
            val pixels = compose.onNodeWithTag("status-quota-icon", useUnmergedTree = true).captureToImage().toPixelMap()
            unknownCenter = pixels[pixels.width / 2, pixels.height / 2].luminance()
            unknownCenter > .2f
        }
        assertTrue("Unknown must differ visually from an empty quota", unknownCenter > .2f)
        val sourceNow = statusObservationNow(now, receivedNanos, currentNanos)
        compose.runOnIdle { state.value = state.value.copy(sessionStatus = page(LimitWindow(0.0, 10080, sourceNow + 10_000))) }
        compose.onNodeWithTag("status-limits-summary", useUnmergedTree = true).assertTextEquals("Осталось 0%")
        openDetails()
        compose.onNodeWithTag("status-reset-countdown").performScrollTo().assertTextEquals("До сброса: 0 дн. 0 ч. 1 мин.")
        // The sheet owns the live clock; elapsed time never restores the balance.
        advance(30)
        compose.onNodeWithTag("status-reset-countdown").assertTextContains("ожидается обновление", substring = true)
        capture("session-status-reset-pending-ru.png")
        closeDetails()
        compose.onNodeWithTag("status-limits-summary", useUnmergedTree = true).assertTextEquals("Осталось 0%")
        compose.runOnIdle { state.value = state.value.copy(sessionStatus = page(LimitWindow(33.0, 10080, null))) }
        compose.onNodeWithTag("status-limits-summary", useUnmergedTree = true).assertTextEquals("Осталось 33%")
        openDetails()
        compose.onNodeWithTag("status-reset-countdown").performScrollTo().assertTextEquals("Время сброса неизвестно")
        capture("session-status-reset-unknown-ru.png")
        closeDetails()
        assertEquals(3, clicks)
        } catch (error: Throwable) {
            compose.mainClock.autoAdvance = true
            runCatching {
                val roots = compose.onAllNodes(isRoot(), useUnmergedTree = true)
                val tree = roots.fetchSemanticsNodes().indices.joinToString("\n") { roots[it].printToString() }.take(65536)
                File(context.getExternalFilesDir(null), "session-status-countdown-failure.txt").writeText(tree)
            }
            runCatching { capture("session-status-countdown-failure.png") }
            throw error
        }
    }
}
