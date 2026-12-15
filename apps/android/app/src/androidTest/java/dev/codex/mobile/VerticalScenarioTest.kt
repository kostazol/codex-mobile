package dev.codex.mobile

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import android.os.Bundle
import android.os.Build
import android.os.Process
import android.os.SystemClock
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.junit4.AndroidComposeTestRule
import androidx.test.ext.junit.rules.ActivityScenarioRule

private fun isBaseline() = InstrumentationRegistry.getArguments().getString("baseline") == "true"
private fun AndroidComposeTestRule<ActivityScenarioRule<MainActivity>, MainActivity>.historyReady(count: Int, current: Boolean = false): Boolean =
    if (isBaseline()) onAllNodesWithText("$count turns").fetchSemanticsNodes().isNotEmpty() && (!current || onAllNodesWithText("Up to date").fetchSemanticsNodes().isNotEmpty())
    else runCatching {
        val description = onNodeWithTag("history-list").fetchSemanticsNode().config[SemanticsProperties.StateDescription]
        description.startsWith("$count turns;") && (!current || description.endsWith("Up to date"))
    }.getOrDefault(false)
private fun AndroidComposeTestRule<ActivityScenarioRule<MainActivity>, MainActivity>.assertHistoryCount(count: Int) {
    if (isBaseline()) onNodeWithTag("turn-count").assertTextEquals("$count turns")
    else assertTrue("History semantics must report the actual loaded turn count", historyReady(count))
}

private fun metric(name: String, started: Long) {
    InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putLong(name, SystemClock.elapsedRealtime() - started) })
}

class VerticalScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    @Test fun pairingPriorityRecentTailOlderAndBackgroundRecovery() {
        val arguments = InstrumentationRegistry.getArguments()
        val server = requireNotNull(arguments.getString("serverUrl")) { "Run scripts/mobile ui against its isolated BFF." }
        val secret = requireNotNull(arguments.getString("registrationSecret"))
        compose.waitUntil(10000) {
            compose.onAllNodes(hasTestTag("pair-mode-manual") or hasTestTag("server-input")).fetchSemanticsNodes().isNotEmpty()
        }
        if (compose.onAllNodesWithTag("pair-mode-manual").fetchSemanticsNodes().isNotEmpty()) {
            compose.onNodeWithTag("pair-mode-manual").performScrollTo().performClick()
        }
        compose.onNodeWithTag("server-input").performScrollTo().performTextReplacement(server)
        compose.onNodeWithTag("secret-input").performScrollTo().performTextReplacement(secret)
        // Text injection can finish before the system IME animation. Wait for
        // native UI idleness before scrolling/tapping; a partly clipped button
        // satisfies assertIsDisplayed but its center is outside the touch area.
        UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).waitForIdle()
        // The Play keyboard can finish applying insets after accessibility goes idle.
        val pairButton = compose.onNodeWithTag("pair-button")
        compose.waitUntil(5000) {
            pairButton.performScrollTo()
            val button = pairButton.fetchSemanticsNode()
            button.layoutInfo.height > 0 && button.boundsInRoot.height + 1 >= button.layoutInfo.height && pairButton.isDisplayed()
        }
        val button = pairButton.fetchSemanticsNode()
        assertTrue("The entire pairing button must be inside the visible scroll area", button.boundsInRoot.height + 1 >= button.layoutInfo.height)
        pairButton.assertIsDisplayed().assertIsEnabled().performClick()
        try {
            if (!isBaseline()) {
                compose.waitUntil(15000) { compose.onAllNodesWithTag("navigation-drawer").fetchSemanticsNodes().isNotEmpty() }
                compose.openOverviewHistory()
            }
            compose.waitUntil(15000) { compose.onAllNodesWithTag("chat-chat-01").fetchSemanticsNodes().isNotEmpty() }
        } catch (error: Throwable) {
            val screen = compose.onRoot().printToString()
            throw AssertionError("Pairing did not reach chats: " + screen.replace(secret, "[redacted]"), error)
        }
        compose.onNodeWithText("Priority").assertIsDisplayed()
        if (isBaseline()) {
            compose.onNodeWithText("Recent").assertIsDisplayed()
        } else {
            // The first non-priority row in the frozen fixture is chat-03.
            val date = java.time.Instant.ofEpochMilli(1_790_000_000_000L - 2 * 60_000L)
                .atZone(java.time.ZoneId.systemDefault()).toLocalDate()
            val today = java.time.LocalDate.now()
            val heading = when (java.time.temporal.ChronoUnit.DAYS.between(date, today)) {
                in Long.MIN_VALUE..0L -> "Today"
                1L -> "Yesterday"
                in 2L..7L -> "Previous 7 Days"
                in 8L..30L -> "Previous 30 Days"
                else -> date.format(java.time.format.DateTimeFormatter.ofPattern(
                    if (date.year == today.year) "MMMM" else "MMMM yyyy", java.util.Locale.US))
            }
            compose.onNodeWithTag("quick-servers-recent").assertIsDisplayed().assertTextContains(heading)
            compose.onNodeWithTag("chat-chat-03").assertIsDisplayed().assertTextContains("Example chat 3")
        }
        val openStarted = SystemClock.elapsedRealtime()
        compose.onNodeWithTag("chat-chat-01").performClick()
        compose.waitUntil(15000) { compose.historyReady(10) }
        compose.onNodeWithText("Result 35: the example change is ready for review.").assertIsDisplayed()
        metric("chatOpenMs", openStarted)
        clearKnownLauncherDialog(compose.activity, UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()), "vertical-before-input")
        compose.onNodeWithTag("draft-input").performClick().performTextInput("Remember this private draft")
        fun draftEvidence(checkpoint: String): String {
            val editable = runCatching { compose.onNodeWithTag("draft-input").fetchSemanticsNode().config[SemanticsProperties.EditableText].text }.getOrElse { "<editor unavailable>" }
            val stored = runBlocking { EncryptedStore(compose.activity).load().drafts["chat-01"] }
            val evidence = "$checkpoint: editor=$editable; stored=$stored"
            InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putString("draftEvidence", evidence) })
            return evidence
        }
        draftEvidence("after-input")
        compose.onNodeWithTag("draft-input").assertIsDisplayed().assertTextEquals("Remember this private draft")
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        clearKnownLauncherDialog(compose.activity, device, "vertical-before-ime")
        compose.onNodeWithTag("draft-input").performClick()
        compose.waitUntil(5000) {
            if (Build.VERSION.SDK_INT >= 30) compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true else true
        }
        compose.waitForIdle()
        draftEvidence("before-ime-back")
        compose.onNodeWithTag("draft-input").assertTextEquals("Remember this private draft")
        device.pressBack()
        device.waitForIdle()
        compose.waitUntil(5000) {
            if (Build.VERSION.SDK_INT >= 30) compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == false else true
        }
        draftEvidence("after-ime-back")
        compose.onNodeWithTag("draft-input").assertTextEquals("Remember this private draft")
        compose.assertHistoryCount(10)
        try {
            compose.waitUntil(5000) {
                runBlocking { EncryptedStore(compose.activity).load().drafts["chat-01"] == "Remember this private draft" }
            }
        } catch (error: Throwable) {
            throw AssertionError("The exact draft must persist after IME Back. ${draftEvidence("persistence-failure")}", error)
        }
        // Timeline pages and older-turn metadata share one top boundary. Fill
        // each nearest source gap before an older turn can become readable.
        for (attempt in 0 until 16) {
            if (compose.historyReady(20)) break
            compose.loadEarlierPageFromTop()
        }
        compose.waitUntil(10000) { compose.historyReady(20) }
        compose.onNodeWithTag("history-list").performScrollToNode(hasTestTag("turn-chat-01-turn-26"))
        compose.onNodeWithTag("turn-chat-01-turn-26").assertIsDisplayed()
        compose.activityRule.scenario.moveToState(Lifecycle.State.CREATED)
        val recoveryStarted = SystemClock.elapsedRealtime()
        compose.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        compose.waitUntil(15000) { compose.historyReady(10, current = true) }
        metric("backgroundRecoveryMs", recoveryStarted)
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")
        compose.activityRule.scenario.recreate()
        compose.waitUntil(15000) { compose.historyReady(10, current = true) }
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")
        assertEquals("chat-01", runBlocking { EncryptedStore(compose.activity).load().selectedId })
    }
}

/** The host runner removes ADB forwarding before this class; no fake repository. */
class OfflineScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    @Test fun lostTransportRetainsRealPersistedComposeView() {
        if (!isBaseline()) compose.openRetainedChat()
        val controller = if (isBaseline()) null else compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }
        compose.waitUntil(30000) {
            if (controller == null) compose.onAllNodesWithText("Offline · saved view").fetchSemanticsNodes().isNotEmpty()
            else controller.state.value.freshness.startsWith("Offline") && compose.onAllNodesWithTag("conversation-problems").fetchSemanticsNodes().isNotEmpty()
        }
        compose.assertHistoryCount(10)
        compose.onNodeWithTag("draft-input").assertTextContains("Remember this private draft")
        // The preceding reader scenario deliberately leaves an older turn visible.
        // Persisting that anchor is correct; use the real navigation control to
        // prove the newest cached text remains readable without a connection.
        InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
            putString("offlineAnchor", runBlocking { EncryptedStore(compose.activity).load().historyPositions["chat-01"].toString() })
        })
        if (compose.onAllNodesWithTag("scroll-to-latest").fetchSemanticsNodes().isNotEmpty()) compose.onNodeWithTag("scroll-to-latest").performClick()
        compose.waitUntil(5000) { runCatching { compose.onNodeWithText("Result 35: the example change is ready for review.").assertIsDisplayed() }.isSuccess }
        compose.onNodeWithText("Result 35: the example change is ready for review.").assertIsDisplayed()
        if (controller == null) compose.onNodeWithText("Offline · saved view").assertIsDisplayed()
        else {
            // The explicit user correction moves outage feedback to one footer;
            // retain the underlying offline and cached-content assertions.
            assertTrue(controller.state.value.freshness.startsWith("Offline"))
            compose.onNodeWithTag("conversation-problems").assertIsDisplayed()
            compose.onNodeWithTag("conversation-retry").assertIsEnabled()
            compose.onAllNodesWithText("Retry").assertCountEquals(1)
        }
        compose.onNodeWithContentDescription("Back to chats").performClick()
        if (!isBaseline()) compose.openOverviewHistory()
        try {
            compose.waitUntil(10000) { compose.onAllNodesWithText("Saved chats · offline").fetchSemanticsNodes().isNotEmpty() }
        } catch (failure: Throwable) {
            val state = controller?.state?.value
            InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                putString("offlineFeed", "catalog=${state?.catalog != null}; chat=${state?.selectedChat != null}; " +
                    "retainedHistory=${state?.retainedHistory}; freshness=${state?.freshness}; " +
                    "savedRow=${compose.onNodeWithTag("chat-chat-01").isDisplayed()}")
            })
            throw failure
        }
        compose.onNodeWithText("Saved chats · offline").assertIsDisplayed()
        compose.onNodeWithTag("chat-chat-01").performClick()
        compose.waitUntil(5000) { compose.onAllNodesWithTag("draft-input").fetchSemanticsNodes().isNotEmpty() }
        compose.waitUntil(5000) { runBlocking { EncryptedStore(compose.activity).load().selectedId == "chat-01" } }
    }
}

/** The host restores transport and force-stops the app before this class. */
class ProcessRestoreTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    @Test fun processDeathThenCurrentSnapshotRecovery() {
        val started = Process.getStartElapsedRealtime()
        compose.openRetainedChat()
        fun remaining(): Long {
            val time = 30_000L - (SystemClock.elapsedRealtime() - started)
            assertTrue("Cold launch did not restore a usable chat within 30 seconds", time > 0)
            return time
        }
        compose.waitUntil(remaining()) { compose.historyReady(10, current = true) }
        compose.assertHistoryCount(10)
        compose.onNodeWithTag("draft-input").assertIsDisplayed().assertIsEnabled()
            .assertTextContains("Remember this private draft")
        if (compose.onAllNodesWithTag("scroll-to-latest").fetchSemanticsNodes().isNotEmpty()) compose.onNodeWithTag("scroll-to-latest").performClick()
        compose.waitUntil(remaining()) { runCatching { compose.onNodeWithText("Result 35: the example change is ready for review.").assertIsDisplayed() }.isSuccess }
        compose.onNodeWithText("Result 35: the example change is ready for review.").assertIsDisplayed()
        remaining()
        metric("coldRestoreMs", started)
    }
}
