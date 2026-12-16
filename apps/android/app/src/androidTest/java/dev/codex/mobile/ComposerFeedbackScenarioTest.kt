package dev.codex.mobile

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import kotlinx.serialization.decodeFromString
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ComposerFeedbackScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun plusGoalUsesTheExistingEditorAndRestoresTheMessageDraftOnCancel() {
        val f = ComposerReferenceFixture()
        try {
            f.show(compose)
            val editorId = compose.onNodeWithTag("draft-input").fetchSemanticsNode().id
            compose.onNodeWithTag("composer-add").performClick()
            compose.onNodeWithTag("composer-goal").assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { f.controller.state.value.goalEditor != null && !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("composer-goal-mode").assertIsDisplayed()
            assertEquals(editorId, compose.onNodeWithTag("draft-input").fetchSemanticsNode().id)
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            compose.onNodeWithTag("draft-input").performTextReplacement("Keep this separate goal draft")
            assertEquals("Keep this independent draft", f.controller.state.value.draft)
            compose.onNodeWithTag("model-picker").assertIsDisplayed()
            compose.onNodeWithTag("composer-goal-mode").performClick()
            compose.waitUntil(5000) { f.controller.state.value.goalEditor == null }
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            assertEquals(editorId, compose.onNodeWithTag("draft-input").fetchSemanticsNode().id)
            assertTrue(f.api.goalMutations.isEmpty()); assertTrue(f.api.sent.isEmpty())
        } finally { f.close() }
    }

    @Test fun goalModeConfirmsReplacementBeforeChangingAnExistingGoal() {
        val text = InstrumentationRegistry.getInstrumentation().context.assets.open("goal-compatibility.json").bufferedReader().use { it.readText() }
        val pages = WireJson.decodeFromString<Map<String, GoalPage>>(text)
        val f = ComposerReferenceFixture()
        try {
            f.api.goalContract = pages.getValue("create"); f.api.goal = f.api.goalContract!!.goal
            f.api.goalContractTransitions = pages
            f.api.queueItems = listOf(QueueItem("queued", MessageRequest("synthetic", "Keep queued message"), emptyList(), "queued", createdAt = 1))
            f.show(compose)
            compose.waitUntil(5000) { !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("composer-add").performClick()
            compose.onNodeWithTag("composer-goal").performClick()
            compose.waitUntil(5000) { f.controller.state.value.goalEditor != null && !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("draft-input").performTextReplacement("Revised synthetic objective")
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.onNodeWithTag("goal-replace-confirm").assertIsDisplayed()
            assertTrue(f.api.goalMutations.isEmpty())
            compose.onNodeWithText("Close").performClick()
            compose.onNodeWithTag("draft-input").assertTextEquals("Revised synthetic objective")
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.onNodeWithTag("goal-replace-confirm").assertIsEnabled().performClick()
            compose.waitUntil(5000) { f.controller.state.value.goalEditor == null && f.controller.state.value.goalPage?.goal?.objective == "Revised synthetic objective" }
            assertEquals("edit", f.api.goalMutations.single().action)
            assertEquals(pages.getValue("create").revision, f.api.goalMutations.single().expectedRevision)
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            compose.onNodeWithTag("queue-item-queued").assertIsDisplayed()
            assertTrue(f.api.sent.isEmpty()); assertTrue(f.api.queueMutations.isEmpty())
        } finally { f.close() }
    }

    @Test fun productionGoalPagesCreateViewEditPauseResumeAndDeleteWithoutChangingMessages() {
        val text = InstrumentationRegistry.getInstrumentation().context.assets.open("goal-compatibility.json").bufferedReader().use { it.readText() }
        val pages = WireJson.decodeFromString<Map<String, GoalPage>>(text)
        val f = ComposerReferenceFixture()
        fun tap(tag: String, scroll: Boolean = true) {
            compose.waitUntil(5000) { runCatching { compose.onNodeWithTag(tag).assertIsEnabled() }.isSuccess }
            if (scroll) compose.onNodeWithTag(tag).performScrollTo()
            compose.onNodeWithTag(tag).assertIsEnabled().performClick()
        }
        fun capture(name: String) {
            compose.waitForIdle()
            val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
            device.waitForIdle()
            android.os.SystemClock.sleep(600)
            assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
        }
        try {
            f.api.goalContract = pages.getValue("empty")
            f.api.goalContractTransitions = pages
            f.api.queueItems = listOf(QueueItem("queued", MessageRequest("synthetic", "Keep queued message"), emptyList(), "queued", createdAt = 1))
            f.show(compose)
            compose.onNodeWithTag("composer-add").performClick()
            compose.onNodeWithTag("composer-goal").performClick()
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.canCreate == true }
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            compose.onNodeWithTag("send-message").assertIsEnabled()
            compose.onNodeWithTag("draft-input").performTextReplacement("New synthetic objective")
            compose.onNodeWithTag("draft-input").assertTextContains("New synthetic objective")
            capture("goal-create-editor.png")
            tap("send-message", scroll = false)
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.goal?.objective == "New synthetic objective" && !f.controller.state.value.goalBusy }
            tap("goal-details", scroll = false)
            compose.onNodeWithTag("goal-refresh").assertDoesNotExist()
            tap("goal-edit")
            compose.waitUntil(5000) { f.controller.state.value.goalEditor?.action == "edit" && !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("goal-dialog").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("New synthetic objective").performTextReplacement("Discard this objective change")
            tap("goal-edit-cancel", scroll = false)
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            assertEquals("New synthetic objective", f.controller.state.value.goalPage?.goal?.objective)
            assertEquals(listOf("create"), f.api.goalMutations.map { it.action })
            tap("goal-details", scroll = false)
            tap("goal-edit")
            compose.waitUntil(5000) { f.controller.state.value.goalEditor?.action == "edit" && !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("draft-input").assertTextEquals("New synthetic objective").performTextReplacement("Revised synthetic objective")
            tap("send-message", scroll = false)
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.goal?.objective == "Revised synthetic objective" && !f.controller.state.value.goalBusy }
            tap("goal-pause", scroll = false)
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.goal?.status == "paused" && !f.controller.state.value.goalBusy }
            tap("goal-details", scroll = false)
            compose.onNodeWithText("Paused").assertIsDisplayed()
            capture("goal-created-paused.png")
            compose.onNodeWithTag("goal-close").performClick()
            tap("goal-resume", scroll = false)
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.goal?.status == "active" && !f.controller.state.value.goalBusy }
            tap("goal-details", scroll = false)
            tap("goal-remove")
            tap("goal-remove-confirm", scroll = false)
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.canCreate == true && !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("goal-dialog").assertDoesNotExist()
            compose.onNodeWithTag("chat-goal").assertDoesNotExist()
            compose.onNodeWithTag("queue-item-queued").assertIsDisplayed()
            assertEquals(listOf("create", "edit", "pause", "resume", "remove"), f.api.goalMutations.map { it.action })
            assertEquals("Keep this independent draft", f.controller.state.value.draft)
            assertTrue(f.api.sent.isEmpty()); assertTrue(f.api.queueMutations.isEmpty())
        } finally { f.close() }
    }

    @Test fun installedGoalOpensDetailsAndCannotLeakIntoAnotherChat() {
        val f = ComposerReferenceFixture()
        try {
            f.api.goal = ThreadGoal("Finish the synthetic task", status = "blocked", tokensUsed = 123, tokenBudget = 1000)
            f.api.queueItems = listOf(QueueItem("queued", MessageRequest("synthetic", "Keep queued message"), emptyList(), "queued", createdAt = 1))
            f.show(compose)
            compose.waitUntil(5000) { f.controller.state.value.goalPage != null }
            val row = compose.onNodeWithTag("chat-goal").assertIsDisplayed().fetchSemanticsNode().boundsInWindow
            val queued = compose.onNodeWithTag("queue-item-queued").assertIsDisplayed().fetchSemanticsNode().boundsInWindow
            assertEquals(queued.left, row.left, 1f); assertEquals(queued.right, row.right, 1f)
            assertTrue("Goal is attached directly below the queue", row.top >= queued.bottom && row.top - queued.bottom < 5f)
            val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
            assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), "composer-goal-joined.png")))
            compose.onNodeWithTag("goal-resume").performClick()
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.goal?.status == "active" }
            compose.onNodeWithTag("goal-pause").performClick()
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.goal?.status == "paused" }
            compose.onNodeWithTag("goal-details").performClick()
            compose.waitUntil(5000) { !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("goal-edit").performScrollTo().performClick()
            compose.waitUntil(5000) { f.controller.state.value.goalEditor != null && !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("draft-input").performTextReplacement("Revised synthetic task")
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.goal?.objective == "Revised synthetic task" }
            compose.onNodeWithTag("goal-details").performClick()
            compose.waitUntil(5000) { !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("goal-remove").performScrollTo().performClick()
            compose.onNodeWithTag("goal-remove-confirm").performClick()
            compose.waitUntil(5000) { f.controller.state.value.activity?.goal == null }
            compose.onNodeWithTag("chat-goal").assertDoesNotExist()
            compose.onNodeWithTag("queue-item-queued").assertIsDisplayed()
            assertEquals(listOf("resume", "pause", "edit", "remove"), f.api.goalMutations.map { it.action })
            assertEquals("Keep this independent draft", f.controller.state.value.draft)
            assertTrue(f.api.sent.isEmpty()); assertTrue(f.api.queueMutations.isEmpty())
        } finally { f.close() }
    }

    @Test fun unavailableGoalControlsRemainReadOnlyAndDoNotFollowNavigation() {
        val f = ComposerReferenceFixture()
        try {
            f.api.goalControls = false; f.api.goal = ThreadGoal("Read-only synthetic goal", status = "active")
            f.api.queueItems = listOf(QueueItem("queued", MessageRequest("synthetic", "Queued"), emptyList(), "queued", createdAt = 1))
            f.show(compose)
            compose.waitUntil(5000) { f.controller.state.value.goalPage != null }
            compose.onNodeWithTag("goal-pause").assertIsDisplayed().assertIsNotEnabled()
            compose.onNodeWithTag("goal-remove").assertDoesNotExist()
            compose.onNodeWithTag("goal-details").performClick()
            compose.onNodeWithTag("goal-edit").assertIsNotEnabled()
            compose.onNodeWithTag("goal-remove").assertIsNotEnabled()
            compose.onNodeWithTag("goal-refresh").assertDoesNotExist()
            compose.onNodeWithText("Open Codex Desktop on your PC to resume or change the goal. This connection only supports viewing goals in the mobile app due to an implementation limitation.").assertIsDisplayed()
            compose.onNodeWithText("Close").performClick()
            compose.runOnIdle { f.controller.select(null) }
            compose.onNodeWithTag("chat-goal").assertDoesNotExist()
            assertTrue(f.api.goalMutations.isEmpty())
        } finally { f.close() }
    }

    @Test fun disabledGoalToolsShowLocalizedGuidanceAndKeepCleanupActions() {
        val f = ComposerReferenceFixture()
        try {
            val active = ThreadGoal("Synthetic saved objective", status = "active")
            f.api.goal = active
            f.api.goalContract = GoalPage("reference-chat", "tools-disabled", active, listOf("pause", "remove"),
                unavailableReason = "Goal tools are disabled in this chat.", unavailableCode = "goal_tools_disabled")
            f.api.queueItems = listOf(QueueItem("queued", MessageRequest("synthetic", "Queued"), emptyList(), "queued", createdAt = 1))
            f.show(compose, locale = "ru")
            compose.waitUntil(5000) { f.controller.state.value.goalPage?.unavailableCode == "goal_tools_disabled" }
            compose.onNodeWithTag("goal-row-unavailable").assertTextEquals("В этом чате отключены инструменты для целей.")
            compose.onNodeWithTag("goal-pause").assertIsEnabled()
            compose.onNodeWithTag("goal-details").performClick()
            compose.waitUntil(5000) { !f.controller.state.value.goalBusy }
            compose.onNodeWithTag("goal-edit").assertIsNotEnabled()
            compose.onNodeWithTag("goal-remove").assertIsEnabled()
            assertTrue(f.api.goalMutations.isEmpty())
        } finally { f.close() }
    }

    @Test fun measuredQuietVoiceChangesWaveformPixelsAndNewCaptureStartsSilent() {
        val state = mutableStateOf(RecordedDictationState(DictationTarget("synthetic"), "recording"))
        compose.setFixtureContent { ChatTheme("dark") {
            Box(Modifier.fillMaxSize().background(Color.Black).safeDrawingPadding(), contentAlignment = Alignment.Center) {
                RecordingWaveform(state.value, Modifier.width(240.dp).height(24.dp).background(Color.Black).testTag("wave"))
            }
        } }
        val bounds = compose.onNodeWithTag("wave").fetchSemanticsNode().boundsInWindow
        val insets = androidx.core.view.ViewCompat.getRootWindowInsets(compose.activity.window.decorView)!!
            .getInsets(androidx.core.view.WindowInsetsCompat.Type.systemBars())
        assertTrue("Pixel fixture must be below the actual status bar: $bounds / $insets", bounds.top >= insets.top)
        fun pixels(name: String): androidx.compose.ui.graphics.PixelMap {
            val image = compose.onNodeWithTag("wave").captureToImage()
            File(compose.activity.getExternalFilesDir(null), "wave-$name.png").outputStream().use {
                assertTrue(image.asAndroidBitmap().compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it))
            }
            return image.toPixelMap()
        }
        // MainActivity's first HWUI paint uses different edge coverage from a
        // sample-driven redraw, even with the same zero input. Compare steady
        // sample-driven silence, retaining exact equality rather than a tolerance.
        val firstFrame = pixels("first-frame")
        compose.runOnIdle { state.value = state.value.copy(durationMs = 50) }
        compose.waitForIdle()
        val silent = pixels("silent")
        var silenceChanges = 0
        for (y in 0 until silent.height) for (x in 0 until silent.width) if (firstFrame[x, y] != silent[x, y]) silenceChanges++
        InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
            putInt("firstPaintZeroLevelChangedPixels", silenceChanges)
            putBoolean("hardwareAccelerated", compose.activity.window.decorView.isHardwareAccelerated)
        })
        compose.runOnIdle { state.value = state.value.copy(durationMs = 75) }
        compose.waitForIdle()
        val repeatedSilence = pixels("silent-repeat")
        for (y in 0 until silent.height) for (x in 0 until silent.width) assertEquals("Zero-level repaint pixel ($x,$y)", silent[x, y], repeatedSilence[x, y])
        compose.runOnIdle { state.value = state.value.copy(durationMs = 100, level = .025f) }
        compose.waitForIdle()
        val voice = pixels("voice")
        var changed = 0
        for (y in 0 until voice.height) for (x in 0 until voice.width) if (voice[x, y] != silent[x, y]) changed++
        assertTrue("Measured quiet speech must visibly lift the waveform above flat dots", changed > 20)
        compose.runOnIdle { state.value = RecordedDictationState(DictationTarget("another-chat"), "recording") }
        compose.waitForIdle()
        val reset = pixels("reset")
        assertEquals("Capture reset must retain its layout", bounds, compose.onNodeWithTag("wave").fetchSemanticsNode().boundsInWindow)
        assertEquals(silent.width, reset.width); assertEquals(silent.height, reset.height)
        for (y in 0 until reset.height) for (x in 0 until reset.width) assertEquals("Reset pixel ($x,$y), bounds=$bounds, insets=$insets", silent[x, y], reset[x, y])
    }
}
