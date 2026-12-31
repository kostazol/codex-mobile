package dev.codex.mobile

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.os.SystemClock
import android.view.WindowManager
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.TextRange
import androidx.core.view.WindowCompat
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Requested discoverability regressions; original runtime parity is not established here. */
class ComposerReferenceScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private fun capture(name: String) {
        compose.waitForIdle()
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val device = UiDevice.getInstance(instrumentation)
        device.waitForIdle()
        val file = File(instrumentation.targetContext.getExternalFilesDir(null), name)
        var previous: Bitmap? = null
        var unchangedSince = SystemClock.elapsedRealtime()
        try {
            compose.waitUntil(5000) {
                assertTrue(device.takeScreenshot(file))
                val current = requireNotNull(BitmapFactory.decodeFile(file.path))
                val identical = previous?.sameAs(current) == true
                if (!identical) unchangedSince = SystemClock.elapsedRealtime()
                previous?.recycle(); previous = current
                identical && SystemClock.elapsedRealtime() - unchangedSince >= 200
            }
        } finally { previous?.recycle() }
    }

    private fun usingFixture(name: String, selectedPlugins: List<String> = emptyList(), locale: String? = null, fontScale: Float? = null,
        sessionConnect: Boolean = false, configure: (ComposerReferenceApi) -> Unit = {}, check: (ComposerReferenceFixture) -> Unit) {
        val fixture = ComposerReferenceFixture(selectedPlugins, sessionConnect)
        compose.activity.runOnUiThread {
            // Match MainActivity's edge-to-edge/adjustResize policy; the generic
            // test Activity otherwise pans focused content independently of IME insets.
            WindowCompat.setDecorFitsSystemWindows(compose.activity.window, false)
            compose.activity.window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
        }
        try { configure(fixture.api); fixture.show(compose, locale, fontScale); check(fixture) }
        catch (error: Throwable) { runCatching { capture("$name-failure.png") }; throw error }
        finally { fixture.close() }
    }

    @Test fun currentModelAndEffortAreDirectlyDiscoverableBesideTheDraft() = usingFixture("composer-reference-direct") { fixture ->
        focusEditor()
        capture("composer-reference-idle.png")
        compose.onNodeWithTag("model-picker").assertIsDisplayed().assertIsEnabled().assertTextContains("Reference model 1")
        compose.onNodeWithTag("model-picker").assertTextContains("Medium", substring = true).performClick()
        compose.onNodeWithTag("effort-medium").assertIsDisplayed().assertIsEnabled()
        compose.onNodeWithTag("model-menu").assertIsDisplayed().assertIsEnabled()
        capture("composer-reference-settings.png")
        UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
        assertTrue("Inspection must not dispatch a message", fixture.api.sent.isEmpty())
    }

    @Test fun idleDesktopHandoffInRussianKeepsTheDraftAndRestoresComposerAndQueueControls() =
        usingFixture("composer-desktop-handoff", locale = "ru-RU", sessionConnect = true, configure = { api ->
            api.phase = "running"
            api.queueOnly = true
            api.goalControls = false
            api.queueItems = listOf(QueueItem("reference-handoff-item", MessageRequest("reference-operation", "Queued text"),
                emptyList(), "queued", createdAt = 1, canSendNow = false))
        }) { fixture ->
            compose.onNodeWithTag("model-picker").assertDoesNotExist()
            readyControl("composer-add").performClick()
            compose.onNodeWithTag("composer-desktop-handoff").assertDoesNotExist()
            compose.runOnIdle {
                fixture.api.phase = "idle"
                fixture.api.offersDesktopHandoff = true
                fixture.api.desktopHandoffRefusal = ApiFailure(422, "Opaque writer refusal", code = "desktop_handoff_waiting")
                fixture.controller.refreshComposer()
            }
            compose.waitUntil(5000) { fixture.controller.state.value.composer.offersDesktopHandoff }
            readyControl("composer-desktop-handoff").assertTextContains("Продолжить на телефоне").performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.composerHandoffWaiting }
            compose.onNodeWithText("Codex Desktop ещё удерживает чат", substring = true).assertIsDisplayed()
            compose.onNodeWithTag("model-picker").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")

            compose.runOnIdle { fixture.api.desktopHandoffRefusal = null }
            val refresh = hasText("Обновить") and isEnabled()
            compose.waitUntil(5000) { compose.onAllNodes(refresh).fetchSemanticsNodes().size == 1 }
            compose.onNode(refresh).assertIsDisplayed().performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.composer.offersDesktopHandoff }
            assertEquals(listOf("reference-chat"), fixture.api.desktopHandoffs)
            readyControl("composer-add").performClick()
            readyControl("composer-desktop-handoff").performClick()
            compose.waitUntil(5000) {
                val state = fixture.controller.state.value
                state.composer?.queueOnly == false && state.queueCurrent && state.queue?.items?.singleOrNull()?.canSendNow == true
            }
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            focusEditor()
            readyControl("model-picker").performClick()
            readyControl("effort-xhigh").performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.selectedEffort == "xhigh" }
            readyControl("model-picker").performClick()
            readyControl("model-menu").performClick()
            readyControl("model-reference-model-2").performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.selectedModel == "reference-model-2" }
            readyControl("queue-more-reference-handoff-item").performClick()
            readyControl("queue-send-now-reference-handoff-item")
            assertEquals("reference-chat", fixture.controller.state.value.selectedId)
            assertEquals("reference-model-2", fixture.controller.state.value.selectedModel)
            assertEquals("xhigh", fixture.controller.state.value.selectedEffort)
            assertEquals(listOf("reference-chat", "reference-chat"), fixture.api.desktopHandoffs)
            assertTrue(fixture.api.sent.isEmpty())
            assertTrue(fixture.api.queueMutations.isEmpty())
        }

    private fun readyControl(tag: String): SemanticsNodeInteraction {
        val enabled = hasTestTag(tag) and isEnabled()
        compose.waitUntil(5000) { compose.onAllNodes(enabled).fetchSemanticsNodes().size == 1 }
        return compose.onNode(enabled).assertIsDisplayed()
    }

    @Test fun queueOnlyRevokesOpenImmediateActionsWhileKeepingTheDraftAndQueueEditing() =
        usingFixture("composer-queue-only", locale = "en-US", configure = { api ->
            api.canStop = true
            api.queueItems = listOf(QueueItem("reference-queue-item", MessageRequest("reference-operation", "Queued text", permission = "read-only"),
                emptyList(), "queued", createdAt = 1, canSendNow = true))
        }) { fixture ->
            focusEditor()
            compose.onNodeWithTag("model-picker").assertIsDisplayed()
            compose.onNodeWithTag("permission-picker").assertIsDisplayed()
            compose.onNodeWithTag("composer-add").performClick()
            compose.onNodeWithTag("send-message-now").assertIsDisplayed()
            compose.onNodeWithTag("stop-message").assertIsDisplayed()
            compose.onNodeWithTag("composer-queue-only").assertDoesNotExist()

            compose.runOnIdle {
                fixture.api.queueOnly = true
                fixture.api.goalControls = false
                fixture.api.queueItems = fixture.api.queueItems.map { it.copy(canSendNow = false) }
                fixture.controller.refreshQueue()
                fixture.controller.refreshComposer()
            }
            compose.waitUntil(5000) {
                val state = fixture.controller.state.value
                state.composer?.queueOnly == true && state.queue?.items?.singleOrNull()?.canSendNow == false &&
                    state.goalPage?.unavailableReason != null
            }
            compose.onNodeWithTag("send-message-now").assertDoesNotExist()
            compose.onNodeWithTag("stop-message").assertDoesNotExist()
            compose.onNodeWithTag("composer-goal").assertDoesNotExist()
            compose.onNodeWithTag("plugin-picker").assertIsEnabled()
            compose.onNodeWithTag("composer-queue-only").assertIsDisplayed()
                .assertTextEquals("Use Codex Desktop to change chat settings, send immediately, or stop a response.")
            compose.runOnIdle {
                fixture.api.goalControls = true
                fixture.controller.refreshGoal()
            }
            compose.waitUntil(5000) { fixture.controller.state.value.goalPage?.canCreate == true }
            compose.onNodeWithTag("composer-goal").assertIsEnabled()
            compose.onNodeWithTag("send-message-now").assertDoesNotExist()
            compose.onNodeWithContentDescription("Close options").assertIsEnabled().performClick()
            compose.waitUntil(5000) { compose.onAllNodesWithTag("composer-queue-only").fetchSemanticsNodes().isEmpty() }
            compose.onNodeWithTag("composer-queue-only").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            focusEditor()
            compose.onNodeWithTag("model-picker").assertDoesNotExist()
            compose.onNodeWithTag("permission-picker").assertDoesNotExist()
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
            compose.onNodeWithTag("queue-more-reference-queue-item").performClick()
            compose.onNodeWithTag("queue-send-now-reference-queue-item").assertDoesNotExist()
            compose.onNodeWithTag("queue-edit-reference-queue-item").assertIsEnabled().performClick()
            compose.onNodeWithTag("draft-input").assertTextEquals("Queued text")
            compose.onNodeWithTag("permission-picker").assertContentDescriptionEquals("Permissions: Read only")
            // Opening the queue editor moves this control as the keyboard arrives.
            readyControl("queue-edit-cancel").performSemanticsAction(SemanticsActions.OnClick) { assertTrue(it()) }
            compose.waitUntil(5000) { fixture.controller.state.value.queueEdit == null }
            compose.onNodeWithTag("queue-edit-context").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
            compose.waitUntil(5000) { fixture.api.sent.size == 1 }
            val sent = fixture.api.sent.single()
            assertEquals("queue", sent.delivery)
            assertEquals("Keep this independent draft", sent.text)
            assertNull(sent.model)
            assertNull(sent.effort)
            assertNull(sent.permission)
        }

    /** Original 1.2026.293 captures: compact, expanded, and opened effort menu. */
    @Test fun originalCompactAndExpandedRowsRetainKeyboardWhenOpeningSettings() = usingFixture("composer-reference-original-rows", locale = "ru", configure = {
        it.models = listOf(ComposerModel("reference-model-1", "GPT-6.1 Sol", efforts = listOf("low", "medium", "high", "xhigh", "max", "ultra"), defaultEffort = "low"))
        it.canStop = true
        it.phase = "running"
    }) { fixture ->
        compose.runOnIdle { fixture.controller.draft(""); fixture.controller.effort("xhigh") }
        compose.onNodeWithTag("model-picker").assertDoesNotExist()
        val compact = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInWindow
        // The field's semantics bounds exclude its vertical padding. Compare the
        // actual shell to a single 48dp touch row plus its container padding.
        assertTrue("Collapsed composer is a single row, not a row plus model footer", compact.height / compose.activity.resources.displayMetrics.density <= 56f)
        capture("composer-reference-original-compact.png")
        compose.onNodeWithTag("draft-input").performClick()
        compose.waitUntil(5000) { compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true }
        compose.waitForIdle()
        assertCenteredModelRow("GPT-6.1 Sol", "Очень высокий", "stop-message")
        compose.onNodeWithTag("stop-message").assertIsDisplayed().assertIsEnabled()
        capture("composer-reference-original-expanded.png")
        compose.onNodeWithTag("model-picker").performClick()
        compose.onNodeWithTag("effort-medium").assertIsDisplayed()
        compose.onNodeWithTag("model-menu").assertIsDisplayed()
        val popup = compose.onNodeWithTag("model-settings-menu").fetchSemanticsNode().boundsInWindow
        val window = compose.activity.window.decorView
        val imeTop = window.height - window.rootWindowInsets.getInsets(android.view.WindowInsets.Type.ime()).bottom
        assertTrue("Original menu may cover the IME instead of clipping Model below the efforts", popup.bottom > imeTop)
        assertTrue("Original effort menu leaves the keyboard visible", compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true)
        capture("composer-reference-original-menu.png")
        assertTrue(fixture.api.sent.isEmpty())
    }

    @Test fun expandedModelAndEffortStayCenteredBetweenActionsWithLongLabelAndLargeText() {
        val label = "GPT-6.3 Astra Extended Model Name With Additional Catalog Information"
        usingFixture("composer-reference-center-long", locale = "ru-RU", fontScale = 1.3f, configure = { api ->
            api.models = listOf(ComposerModel("reference-model-1", label, efforts = listOf("low", "medium", "high"),
                defaultEffort = "medium", serviceTiers = listOf(ComposerServiceTier("priority", "Fast"))))
            api.speed = ComposerSpeed(true, "default")
        }) { fixture ->
            focusEditor()
            assertCenteredModelRow(label, "Средний", "send-message", ellipsized = true)
            val inPicker = hasAnyAncestor(hasTestTag("model-picker"))
            compose.onNode(inPicker and hasText("Средний"), useUnmergedTree = true).performTouchInput { click(center) }
            compose.onNodeWithTag("effort-medium").assertIsEnabled().assertIsDisplayed()
            compose.onNodeWithTag("model-menu").assertIsEnabled().assertIsDisplayed()
            compose.onNodeWithTag("speed-menu").performScrollTo().assertIsEnabled().assertIsDisplayed()
            // The non-focusable popup retains the IME's input connection. System
            // Back may close the keyboard and collapse the composer; choosing the
            // already-selected effort dismisses the menu without changing the draft.
            compose.onNodeWithTag("effort-medium").performScrollTo().assertIsEnabled().performTouchInput { click(center) }
            compose.waitUntil(5000) { compose.onAllNodesWithTag("model-settings-menu").fetchSemanticsNodes().isEmpty() }
            focusEditor()
            assertCenteredModelRow(label, "Средний", "send-message", ellipsized = true)
            compose.onNode(inPicker and hasText(label), useUnmergedTree = true).performTouchInput { click(center) }
            compose.onNodeWithTag("model-settings-menu").assertIsDisplayed()
            assertTrue(fixture.api.sent.isEmpty())
        }
    }

    private fun assertCenteredModelRow(modelLabel: String, effortLabel: String, primary: String, ellipsized: Boolean = false) {
        fun bounds(tag: String) = compose.onNodeWithTag(tag).assertIsDisplayed().fetchSemanticsNode().boundsInWindow
        val row = bounds("composer-controls")
        val add = bounds("composer-add")
        val permission = bounds("permission-picker")
        val model = bounds("model-picker")
        val mic = bounds("voice-input")
        val action = bounds(primary)
        val center = row.center.x
        listOf(add, permission, model, mic, action).zipWithNext().forEach { (before, after) ->
            assertEquals("Controls share the lower row", before.center.y, after.center.y, 2f)
            assertTrue("Controls retain their order without overlap", before.right <= after.left + 1f)
        }
        assertEquals("The outer actions are symmetrical", center - add.center.x, action.center.x - center, 2f)
        assertEquals("The inner actions are symmetrical", center - permission.center.x, mic.center.x - center, 2f)
        assertEquals("The full model touch target is centered", center, model.center.x, 1f)

        val inPicker = hasAnyAncestor(hasTestTag("model-picker"))
        val modelNode = compose.onNode(inPicker and hasText(modelLabel), useUnmergedTree = true).assertIsDisplayed()
        val effortNode = compose.onNode(inPicker and hasText(effortLabel), useUnmergedTree = true).assertIsDisplayed()
        val modelText = modelNode.fetchSemanticsNode().boundsInWindow
        val effortText = effortNode.fetchSemanticsNode().boundsInWindow
        assertEquals("The model name itself is centered", center, modelText.center.x, 1f)
        assertEquals("The effort itself is centered", center, effortText.center.x, 1f)
        assertTrue("The effort stays visible below the model name", modelText.width > 0f && effortText.width > 0f && modelText.bottom <= effortText.top)
        val layouts = mutableListOf<TextLayoutResult>()
        modelNode.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
        assertEquals(1, layouts.single().lineCount)
        assertEquals("Only a long name should need truncation", ellipsized, layouts.single().isLineEllipsized(0))
    }

    @Test fun longCatalogCannotHideEffortAndQueuedPayloadKeepsBothSelections() = usingFixture("composer-reference-catalog") { fixture ->
        focusEditor()
        compose.onNodeWithTag("model-picker").assertIsDisplayed().performClick()
        compose.onNodeWithTag("model-menu").performClick()
        compose.onNodeWithTag("model-reference-model-40").performScrollTo().assertIsDisplayed().performClick()
        compose.waitUntil(5000) { fixture.controller.state.value.selectedModel == "reference-model-40" }
        // The selected model determines the closest supported effort; effort is a direct entry,
        // not a row reached only by scrolling past every model in the catalog.
        compose.onNodeWithTag("model-picker").assertIsDisplayed().assertTextContains("Low", substring = true).performClick()
        compose.onNodeWithTag("effort-high").assertIsDisplayed().performClick()
        compose.waitUntil(5000) { fixture.controller.state.value.selectedEffort == "high" }
        compose.onNodeWithTag("model-picker").assertTextContains("Reference model 40")
        compose.onNodeWithTag("model-picker").assertIsEnabled().performClick()
        compose.onNodeWithTag("model-menu").assertIsEnabled().performClick()
        compose.onNodeWithTag("model-reference-model-40").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("model-picker").assertTextContains("High", substring = true)
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
        capture("composer-reference-selection.png")
        compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
        compose.waitUntil(5000) { fixture.api.sent.size == 1 }
        val sent = fixture.api.sent.single()
        assertEquals("Keep this independent draft", sent.text)
        assertEquals("reference-model-40", sent.model)
        assertEquals("high", sent.effort)
        assertEquals("queue", sent.delivery)
    }

    @Test fun pluginFailureKeepsTheModelControlAndSelectedReferencesRecoverable() = usingFixture("composer-reference-plugin-error",
        selectedPlugins = listOf("reference-tools"), configure = { it.pluginsAvailable = false }) { fixture ->
        focusEditor()
        compose.onNodeWithTag("model-picker").assertIsDisplayed().assertTextContains("Reference model 1").performClick()
        compose.onNodeWithTag("effort-xhigh").assertIsDisplayed().performClick()
        compose.onNodeWithTag("model-picker").assertTextContains("Extra high", substring = true)
        compose.onNodeWithTag("selected-plugins-unavailable").assertIsDisplayed()
        compose.onNodeWithTag("plugin-selected-reference-tools").assertIsDisplayed()
        compose.onNodeWithTag("send-message").assertIsNotEnabled()
        capture("composer-reference-plugin-error.png")
        compose.onNodeWithTag("remove-plugin-reference-tools").performClick()
        compose.waitUntil(5000) { fixture.controller.state.value.selectedPluginIds.isEmpty() }
        compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
        compose.waitUntil(5000) { fixture.api.sent.size == 1 }
        assertTrue(fixture.api.sent.single().pluginIds.isEmpty())
        assertEquals("xhigh", fixture.api.sent.single().effort)
    }

    @Test fun speedMenuUsesLiveChoicesAndChangesSettingsWithoutSendingTheDraft() = usingFixture("composer-reference-speed", locale = "ru", configure = { api ->
        api.models = listOf(ComposerModel("reference-model-1", "GPT-6 Luna", efforts = listOf("medium", "high"), defaultEffort = "medium", serviceTiers = listOf(ComposerServiceTier("priority", "Fast", "Synthetic fast tier"))))
        api.speed = ComposerSpeed(true, "default")
    }) { fixture ->
        focusEditor()
        compose.onNodeWithTag("model-picker").performClick()
        compose.onNodeWithTag("speed-menu").assertIsDisplayed().assertTextContains("Скорость").assertTextContains("Обычная").performClick()
        compose.onNodeWithTag("speed-ultrafast").assertDoesNotExist()
        compose.onNodeWithTag("speed-priority").assertIsDisplayed().performClick()
        compose.waitUntil(5000) { fixture.api.speedChanges.size == 1 }
        assertEquals("priority", fixture.api.speedChanges.single().tier)
        assertTrue(fixture.api.sent.isEmpty())
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
        compose.onNodeWithTag("model-picker").performClick()
        compose.onNodeWithTag("speed-menu").assertTextContains("Быстрая").performClick()
        capture("composer-reference-speed.png")
        compose.onNodeWithTag("speed-normal").performClick()
        compose.waitUntil(5000) { fixture.api.speedChanges.size == 2 }
        assertNull(fixture.api.speedChanges.last().tier)
        assertTrue(fixture.api.sent.isEmpty())
    }

    @Test fun modelSwitchPreservesUltraEffortAndShowsTheSpeedFallbackForTheNextSend() =
        usingFixture("composer-reference-model-speed-fallback", configure = { api ->
            val fast = ComposerServiceTier("priority", "Fast")
            val ultra = ComposerServiceTier("ultrafast", "Ultra")
            api.models = listOf(
                ComposerModel("reference-model-1", "Astra", efforts = listOf("low", "medium", "ultra", "persist"),
                    defaultEffort = "low", serviceTiers = listOf(fast, ultra)),
                ComposerModel("reference-model-2", "Sol", efforts = listOf("low", "ultra"),
                    defaultEffort = "low", serviceTiers = listOf(fast)))
            api.speed = ComposerSpeed(known = true, selectedTier = "ultrafast", desktopWritable = true)
        }) { fixture ->
            focusEditor()
            readyControl("model-picker").performClick()
            readyControl("effort-ultra").performClick()
            readyControl("model-picker").performClick()
            readyControl("model-menu").performClick()
            readyControl("model-reference-model-2").performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.selectedModel == "reference-model-2" }
            compose.onNodeWithTag("model-picker").assertTextContains("Ultra").performClick()
            compose.onNodeWithTag("speed-menu").performScrollTo().assertTextContains("On send: Fast")
            assertTrue(fixture.api.speedChanges.isEmpty())
            assertEquals("ultrafast", fixture.controller.state.value.composer?.speed?.selectedTier)
            assertTrue(fixture.api.sent.isEmpty())
        }

    @Test fun unknownDesktopSpeedOffersExplicitChoicesWithoutSelectingAHintOrSending() =
        usingFixture("composer-reference-unknown-speed", locale = "ru", configure = { api ->
            api.models = listOf(ComposerModel("reference-model-1", "GPT-6 Luna", efforts = listOf("medium", "high"),
                defaultEffort = "medium", serviceTiers = listOf(ComposerServiceTier("priority", "Fast"))))
            api.speed = ComposerSpeed(lastKnownTier = "priority", desktopWritable = true)
        }) { fixture ->
            focusEditor()
            compose.onNodeWithTag("model-picker").performClick()
            compose.onNodeWithTag("speed-menu").performScrollTo().assertIsEnabled().assertTextContains("Неизвестна").performClick()
            compose.onNodeWithTag("speed-normal").assertIsEnabled().assert(!hasContentDescription("Выбрано"))
            compose.onNodeWithTag("speed-priority").assertIsEnabled().assert(!hasContentDescription("Выбрано"))
            assertTrue(fixture.api.speedChanges.isEmpty())
            compose.onNodeWithTag("speed-menu-back").performClick()
            compose.onNodeWithTag("effort-high").performScrollTo().performClick()
            compose.onNodeWithTag("model-picker").performClick()
            compose.onNodeWithTag("speed-menu").performScrollTo().assertIsNotEnabled()
            compose.onNodeWithTag("effort-medium").performScrollTo().performClick()
            compose.onNodeWithTag("model-picker").performClick()
            compose.onNodeWithTag("speed-menu").performScrollTo().assertIsEnabled().performClick()
            compose.onNodeWithTag("speed-priority").performScrollTo().assertIsEnabled().performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.sessionStatusUi().speedTier == "priority" }
            val change = fixture.api.speedChanges.single()
            assertEquals(ComposerSpeedExpected("reference-model-1", "medium", null, known = false), change.expected)
            assertEquals("priority", change.tier)
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
            assertTrue(fixture.api.sent.isEmpty())
        }

    private fun focusEditor() {
        compose.onNodeWithTag("draft-input").performClick()
        compose.waitUntil(5000) { compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true }
        compose.waitForIdle()
    }

    @Test fun permissionPickerKeepsKeyboardAndDraftAndOnlySubmissionAppliesTheChoice() = usingFixture("composer-reference-permission") { fixture ->
        focusEditor()
        compose.onNodeWithTag("permission-picker").assertIsDisplayed().performClick()
        compose.onNodeWithTag("permission-read-only").assertIsDisplayed().assertIsEnabled()
        capture("composer-reference-permission.png")
        assertTrue("Permission popup retains the editor's keyboard", compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true)
        compose.onNodeWithTag("permission-read-only").performClick()
        compose.waitUntil(5000) { fixture.controller.state.value.selectedPermission == "read-only" }
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
        assertEquals("default", fixture.api.permissions.current)
        assertTrue(fixture.api.sent.isEmpty()); assertTrue(fixture.api.speedChanges.isEmpty())
        compose.onNodeWithTag("permission-picker").assertContentDescriptionEquals("Permissions: Read only").performClick()
        compose.onNodeWithTag("permission-default").performClick()
        compose.waitUntil(5000) { fixture.controller.state.value.selectedPermission == null }
        compose.onNodeWithTag("permission-picker").performClick()
        compose.onNodeWithTag("permission-read-only").performClick()
        compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
        compose.waitUntil(5000) { fixture.api.sent.size == 1 }
        assertEquals("read-only", fixture.api.sent.single().permission)
        assertEquals("queue", fixture.api.sent.single().delivery)
        assertEquals("Keep this independent draft", fixture.api.sent.single().text)
    }

    @Test fun openSettingsRemainReachableWhenTheWindowBecomesSmall() = usingFixture("composer-reference-small-window", configure = { api ->
        api.models = api.models.map { it.copy(efforts = listOf("low", "medium", "high", "xhigh", "max", "ultra"), serviceTiers = listOf(ComposerServiceTier("priority", "Fast", "Synthetic fast tier"))) }
        api.speed = ComposerSpeed(true, "default")
    }) { fixture ->
        focusEditor()
        compose.onNodeWithTag("model-picker").performClick()
        val window = compose.activity.window
        val previousWidth = window.attributes.width
        val previousHeight = window.attributes.height
        val density = compose.activity.resources.displayMetrics.density
        try {
            // Resize the real Activity window with the production popup already open.
            // An independent test constraint on the menu would mask this regression.
            compose.runOnIdle { window.setLayout((320 * density).toInt(), (300 * density).toInt()) }
            compose.waitUntil(5000) { window.decorView.height <= (300 * density).toInt() }
            compose.waitForIdle()
            fun assertPopupFits() {
                var lastGeometry = "Window geometry not observed"
                fun geometry(): Pair<androidx.compose.ui.geometry.Rect, androidx.compose.ui.geometry.Rect>? {
                    val root = window.decorView
                    val origin = IntArray(2).also(root::getLocationOnScreen)
                    val inWindow = IntArray(2).also(root::getLocationInWindow)
                    val nodes = compose.onAllNodesWithTag("model-settings-menu").fetchSemanticsNodes()
                    val host = "root=${root.width}x${root.height}, screenOrigin=${origin.contentToString()}, windowOrigin=${inWindow.contentToString()}, popupNodes=${nodes.size}"
                    val bars = root.rootWindowInsets?.getInsets(android.view.WindowInsets.Type.systemBars())
                    lastGeometry = "$host, systemBars=$bars"
                    if (bars == null) return null
                    val node = nodes.singleOrNull() ?: return null
                    // A Popup has its own window; boundsInWindow alone starts at zero.
                    val position = node.positionOnScreen
                    val popup = androidx.compose.ui.geometry.Rect(position.x, position.y, position.x + node.size.width, position.y + node.size.height)
                    val safe = androidx.compose.ui.geometry.Rect((origin[0] + bars.left).toFloat(), (origin[1] + bars.top).toFloat(),
                        (origin[0] + root.width - bars.right).toFloat(), (origin[1] + root.height - bars.bottom).toFloat())
                    lastGeometry = "$host, popup=$popup, safe=$safe, popupInWindow=${node.boundsInWindow}"
                    return popup to safe
                }
                // The Activity and its separate popup window are relaid out on
                // different frames. Require the actual new bounds to converge.
                try {
                    compose.waitUntil(5000) { geometry()?.let { (popup, safe) ->
                        popup.top >= safe.top && popup.bottom <= safe.bottom && popup.left >= safe.left && popup.right <= safe.right
                    } == true }
                } catch (error: ComposeTimeoutException) {
                    throw AssertionError("Settings did not fit the resized window: $lastGeometry", error)
                }
                val (popup, safe) = requireNotNull(geometry())
                assertTrue("Settings must fit the current window's safe height: $popup, safe=$safe",
                    popup.top >= safe.top && popup.bottom <= safe.bottom)
                assertTrue("Settings must fit the current window's safe width: $popup, safe=$safe",
                    popup.left >= safe.left && popup.right <= safe.right)
            }
            assertPopupFits()
            compose.onNodeWithTag("speed-menu").performScrollTo().assertIsDisplayed().performClick()
            assertPopupFits()
            compose.onNodeWithTag("speed-menu-back").performScrollTo().performClick()
            compose.onNodeWithTag("model-menu").performScrollTo().performClick()
            // Also cover a width below the old fixed 256dp minimum while open.
            compose.runOnIdle { window.setLayout((240 * density).toInt(), (220 * density).toInt()) }
            compose.waitUntil(5000) { window.decorView.width <= (240 * density).toInt() }
            compose.waitForIdle()
            assertPopupFits()
            compose.onNodeWithTag("model-reference-model-40").performScrollTo().assertIsDisplayed()
            capture("composer-reference-small-window.png")
            compose.onNodeWithTag("model-reference-model-40").performClick()
            compose.waitUntil(5000) { fixture.controller.state.value.selectedModel == "reference-model-40" }
            assertEquals("Keep this independent draft", fixture.controller.state.value.draft)
            assertTrue(fixture.api.sent.isEmpty())
        } finally { compose.activity.runOnUiThread { window.setLayout(previousWidth, previousHeight) } }
    }

    @Test fun queueRowsExposeContextActionsAndEditingPreservesTheOriginalPayload() = usingFixture("composer-reference-queue", configure = { api ->
        api.queueItems = listOf(
            QueueItem("reference-a", MessageRequest("reference-op-a", "First [queued instruction](https://example.com)&#x20;with context", "reference-model-40", "high", attachmentIds = listOf("reference-file"), permission = "read-only"),
                listOf(Attachment("reference-file", "example.txt", "text/plain", 12, Long.MAX_VALUE)), "queued", createdAt = 1, canSendNow = true),
            QueueItem("reference-b", MessageRequest("reference-op-b", "Second queued instruction", "reference-model-1", "medium"), emptyList(), "queued", createdAt = 2, canSendNow = true)
        )
    }) { fixture ->
        val original = fixture.api.queueItems.first()
        val neighbor = fixture.api.queueItems.last()
        compose.onNodeWithTag("draft-input").performClick()
        compose.waitUntil(5000) { compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true }
        UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
        compose.waitUntil(5000) { compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == false }
        compose.waitForIdle()
        // Set the baseline caret after the tap and native IME selection updates.
        compose.onNodeWithTag("draft-input").performSemanticsAction(SemanticsActions.SetSelection) { it(0, 0, false) }
        assertEquals(TextRange.Zero, compose.onNodeWithTag("draft-input").fetchSemanticsNode().config[SemanticsProperties.TextSelectionRange])
        compose.onNodeWithTag("queue-list").assertIsDisplayed()
        compose.onNodeWithTag("queue-toggle").assertDoesNotExist()
        compose.onNodeWithTag("queue-edit-reference-a").assertDoesNotExist()
        val queueBounds = compose.onNodeWithTag("mobile-queue").fetchSemanticsNode().boundsInWindow
        val editorBounds = compose.onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInWindow
        assertEquals("Queue meets the composer without a floating gap", queueBounds.bottom, editorBounds.top, 1f)
        assertEquals("Queue and composer have matching width", queueBounds.width, editorBounds.width, 1f)
        compose.onNodeWithTag("queue-item-reference-a").performClick()
        compose.onNodeWithTag("queue-detail-reference-a").assertIsDisplayed()
        compose.onNode(hasText("First queued instruction with context") and hasAnyAncestor(hasTestTag("queue-detail-reference-a")), useUnmergedTree = true).assertIsDisplayed()
        compose.onNodeWithText(original.message.text).assertDoesNotExist()
        compose.onNodeWithText("example.txt", useUnmergedTree = true).assertIsDisplayed()
        capture("composer-reference-queue-preview.png")
        compose.onNodeWithTag("queue-preview-close").performClick()
        capture("composer-reference-queue.png")
        fun actions() {
            compose.onNodeWithTag("queue-list").performScrollToNode(hasTestTag("queue-more-reference-a"))
            compose.onNodeWithTag("queue-more-reference-a").assertIsDisplayed().performClick()
        }
        actions()
        compose.onNodeWithTag("queue-up-reference-a").assertDoesNotExist()
        val tags = listOf("queue-edit-reference-a", "queue-send-now-reference-a", "queue-down-reference-a", "queue-remove-reference-a")
        val bounds = tags.map { compose.onNodeWithTag(it).assertIsDisplayed().fetchSemanticsNode().boundsInWindow }
        bounds.zipWithNext().forEach { (before, after) -> assertTrue("Actions retain their source order without overlap", before.bottom <= after.top + 1) }
        capture("composer-reference-queue-actions.png")
        compose.onNodeWithTag("queue-edit-reference-a").performClick()
        compose.onNodeWithTag("draft-input").assertIsDisplayed().assertTextEquals(original.message.text)
        assertEquals("Opening queued text places its cursor at the end", TextRange(original.message.text.length), compose.onNodeWithTag("draft-input").fetchSemanticsNode().config[SemanticsProperties.TextSelectionRange])
        assertEquals("Editing a queued message must not replace the independent saved draft", "Keep this independent draft", fixture.controller.state.value.draft)
        compose.waitUntil(5000) {
            val window = compose.activity.window.decorView
            val insets = window.rootWindowInsets
            insets?.isVisible(android.view.WindowInsets.Type.ime()) == true &&
                compose.onNodeWithTag("model-picker").fetchSemanticsNode().boundsInWindow.bottom <= window.height - insets.getInsets(android.view.WindowInsets.Type.ime()).bottom + 1
        }
        compose.onNodeWithTag("model-picker").assertIsDisplayed().assertTextContains("Reference model 40").assertTextContains("High", substring = true)
        compose.onNodeWithTag("queue-edit-attachment-reference-file").assertIsDisplayed().assertTextContains("example.txt")
        compose.onNodeWithTag("composer-add").assertIsNotEnabled()
        compose.onNodeWithTag("permission-picker").performClick()
        compose.onNodeWithTag("permission-read-only").assertIsDisplayed().assertIsNotEnabled()
        UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
        compose.onNodeWithTag("model-picker").performClick()
        compose.onNodeWithTag("queue-edit-settings").assertIsDisplayed()
        compose.onNodeWithTag("model-menu").assertDoesNotExist()
        UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
        compose.onNodeWithTag("draft-input").performTextReplacement("Cancelled change")
        compose.onNodeWithTag("queue-edit-cancel").performClick()
        assertEquals(original, fixture.api.queueItems.first())
        assertTrue(fixture.api.queueMutations.isEmpty())
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
        assertEquals("Cancel restores the independent draft cursor", TextRange.Zero, compose.onNodeWithTag("draft-input").fetchSemanticsNode().config[SemanticsProperties.TextSelectionRange])
        focusEditor()
        compose.onNodeWithTag("model-picker").assertTextContains("Reference model 1").assertTextContains("Medium", substring = true)
        actions()
        compose.onNodeWithTag("queue-edit-reference-a").performClick()
        compose.onNodeWithTag("draft-input").assertIsDisplayed().assertTextEquals(original.message.text)
        assertEquals(TextRange(original.message.text.length), compose.onNodeWithTag("draft-input").fetchSemanticsNode().config[SemanticsProperties.TextSelectionRange])
        compose.onNodeWithTag("draft-input").performTextReplacement("Edited queued instruction")
        capture("composer-reference-queue-edit.png")
        compose.onNodeWithTag("send-message").assertContentDescriptionEquals("Save queued message").assertIsEnabled().performClick()
        compose.waitUntil(5000) { fixture.controller.state.value.queueCurrent && fixture.api.queueItems.first().message.text == "Edited queued instruction" }
        assertEquals(original.copy(message = original.message.copy(text = "Edited queued instruction")), fixture.api.queueItems.first())
        assertEquals(neighbor, fixture.api.queueItems.last())
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
        actions()
        compose.onNodeWithTag("queue-send-now-reference-a").assertIsEnabled().performClick()
        compose.waitUntil(5000) { fixture.api.delivered.size == 1 }
        assertEquals(original.message.copy(text = "Edited queued instruction"), fixture.api.delivered.single())
        assertEquals(listOf(neighbor), fixture.api.queueItems)
        assertTrue("Queued action must not copy the independent draft into Send", fixture.api.sent.isEmpty())
        compose.onNodeWithTag("draft-input").assertTextEquals("Keep this independent draft")
        compose.onNodeWithTag("queue-more-reference-b").performClick()
        compose.onNodeWithTag("queue-up-reference-b").assertDoesNotExist()
        compose.onNodeWithTag("queue-down-reference-b").assertDoesNotExist()
        compose.onNodeWithTag("queue-edit-reference-b").assertIsEnabled()
        UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
    }
}
