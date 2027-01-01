package dev.codex.mobile

import android.content.ClipboardManager
import android.content.res.Configuration
import androidx.compose.foundation.layout.*
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.util.Locale
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Actual shipped controls/resources; synthetic source strings, no live session. */
class PresentationLocaleScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private data class Labels(val collapsed: String, val expanded: String, val compact: String,
        val failed: String, val progress: String, val failedCount: String, val code: String, val copy: String, val copied: String)
    private val english = Labels("collapsed", "expanded", "compact", "failed", "running; current", "2 failed", "Code", "Copy", "Copied")
    private val russian = Labels("свёрнуто", "развёрнуто", "компактно", "ошибка", "выполняется; актуально", "Ошибок: 2", "Код", "Копировать", "Скопировано")

    @Test fun russianSystemLocaleLocalizesDisclosureStatusCopyAndPluralForms() = checkJourney("ru-RU", russian)
    @Test fun englishSystemLocalePreservesDisclosureStatusCopyAndPluralForms() = checkJourney("en-US", english)
    @Test fun unsupportedSystemLocaleFallsBackForDisclosureStatusCopyAndPluralForms() = checkJourney("de-DE", english)

    private fun checkJourney(locale: String, labels: Labels) {
        val fixture = ComposerReferenceFixture()
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val configuration = Configuration(base.resources.configuration).apply {
            setLocale(Locale.forLanguageTag(locale)); fontScale = if (locale.startsWith("ru")) 1.3f else 1f
        }
        val resources = base.createConfigurationContext(configuration).resources
        val stage = mutableIntStateOf(0)
        val expandedEditor = mutableStateOf(false)
        val retriedTurn = mutableStateOf<String?>(null)
        val watch = mutableStateOf<UsageLimitContinuation?>(null)
        val continuationTarget = UsageLimitContinuationTarget(
            HistoryThreadOwner(UiConnection("https://locale.invalid", "locale-server", "locale-account"), "device", "chat", 1), "exhausted-turn")
        var limitsOpened = false
        val source = "val Ω = \"source unchanged\""
        try {
            compose.waitUntil(5000) { fixture.controller.state.value.ready }
            compose.setFixtureContent {
                val screen by fixture.controller.state.collectAsState()
                CompositionLocalProvider(LocalResources provides resources, LocalConfiguration provides configuration,
                    LocalDensity provides Density(LocalDensity.current.density, configuration.fontScale)) {
                    ChatTheme("dark") {
                        Surface(Modifier.fillMaxSize()) {
                            Column(Modifier.fillMaxWidth().safeDrawingPadding()) {
                                when (stage.intValue) {
                                    0 -> {
                                        ChatActivityPanel("locale-turn", listOf(
                                            ActivityItem("locale-item", "reasoning", "Source title Ω", "Source text Ω", "failed"),
                                            ActivityItem("locale-other", "reasoning", "Other source", "Other source text", "failed")),
                                            false, screen.activityUi(), fixture.controller.activityUiActions)
                                        ChatActivityProgress(ActivityProgressUiState("running", true, null, ActivityProgress("source-step", "Source step Ω"), null)) {}
                                    }
                                    1 -> ChatMarkdown("```\n$source\n```")
                                    3 -> ChatActivityProgress(
                                        ActivityProgressUiState("waiting", true, null, null, null,
                                            TurnFailure("failed-turn", "capacity", canRetry = true),
                                            retriedTurn.value?.let { TurnRetryState("chat", it, busy = false, locked = true) }),
                                        retry = {}, retryTurn = { retriedTurn.value = it })
                                    4 -> ChatActivityProgress(
                                        ActivityProgressUiState("idle", true, null, null, null,
                                            TurnFailure(continuationTarget.turnId, "usage_limit"),
                                            usageLimitContinuation = UsageLimitContinuationObservation(continuationTarget,
                                                UsageLimitContinuationReadiness.Current, watch.value), usageStatusAvailable = true),
                                        retry = {}, retryTurn = { error("A usage limit cannot use the capacity retry.") },
                                        onCheckUsageLimits = { limitsOpened = true }, onChangeUsageContinuation = { target, enabled ->
                                            assertEquals(continuationTarget, target)
                                            watch.value = if (enabled) UsageLimitContinuation(target.threadId, target.turnId, "waiting") else null
                                        })
                                    else -> ComposerControlLayout(expandedEditor.value,
                                        leading = { Text("+") }, editor = { Text("Source editor Ω") }, trailing = { Text("→") })
                                }
                            }
                        }
                    }
                }
            }
            fun state(tag: String, expected: String) = compose.onNodeWithTag(tag)
                .assert(SemanticsMatcher.expectValue(SemanticsProperties.StateDescription, expected))
            state("activity-toggle-locale-turn", labels.collapsed).assertIsEnabled().performClick()
            state("activity-toggle-locale-turn", labels.expanded)
            state("activity-item-locale-item", "${labels.failed}; ${labels.collapsed}").assertIsEnabled().performClick()
            state("activity-item-locale-item", "${labels.failed}; ${labels.expanded}")
            compose.onAllNodesWithText("Source text Ω").assertCountEquals(2).onFirst().assertIsDisplayed()
            compose.onNodeWithText(labels.failedCount, substring = true).assertIsDisplayed()
            state("activity-progress", labels.progress)
            compose.onNodeWithText("Source step Ω").assertIsDisplayed()
            compose.runOnIdle { stage.intValue = 1 }
            compose.onNodeWithText(labels.code).assertIsDisplayed()
            compose.onNodeWithText(source).assertIsDisplayed()
            compose.onNodeWithText(labels.copy).assertIsEnabled().performClick()
            compose.onNodeWithText(labels.copied).assertIsDisplayed()
            compose.runOnIdle {
                assertEquals(source, compose.activity.getSystemService(ClipboardManager::class.java).primaryClip?.getItemAt(0)?.text?.toString())
                stage.intValue = 2
            }
            state("composer-controls", labels.compact)
            compose.runOnIdle { expandedEditor.value = true }
            state("composer-controls", labels.expanded)
            compose.runOnIdle { stage.intValue = 3 }
            compose.onNodeWithTag("turn-failure").assertIsDisplayed()
            compose.onNodeWithText(resources.getString(R.string.turn_failure_capacity)).assertIsDisplayed()
            compose.onNodeWithTag("turn-retry").assertIsEnabled().performClick()
            compose.runOnIdle { assertEquals("failed-turn", retriedTurn.value) }
            compose.onNodeWithTag("turn-retry").assertDoesNotExist()
            compose.runOnIdle { stage.intValue = 4 }
            compose.onNodeWithText(resources.getString(R.string.turn_failure_usage_limit)).assertIsDisplayed()
            compose.onNodeWithTag("usage-continuation-check-limits").assertIsEnabled().performClick()
            compose.runOnIdle { assertTrue(limitsOpened) }
            compose.onNodeWithTag("usage-continuation-schedule").assertIsEnabled().performClick()
            compose.onNodeWithTag("usage-continuation-status").assertTextEquals(resources.getString(R.string.usage_continuation_waiting))
            compose.onNodeWithTag("usage-continuation-reset").assertTextEquals(resources.getString(R.string.status_reset_unknown))
            compose.onNodeWithTag("usage-continuation-cancel").assertIsEnabled().performClick()
            compose.onNodeWithTag("usage-continuation-schedule").assertIsEnabled()
            compose.runOnIdle { watch.value = UsageLimitContinuation(continuationTarget.threadId, continuationTarget.turnId, "uncertain") }
            compose.onNodeWithTag("usage-continuation-status").assertTextEquals(resources.getString(R.string.usage_continuation_uncertain))
            compose.onNodeWithTag("usage-continuation-schedule").assertDoesNotExist()
            // Real Android quantity selection, including Russian one/few/many.
            for (count in listOf(1, 2, 5, 21)) {
                val expected = if (locale.startsWith("ru")) {
                    "Можно прикрепить до $count ${if (count % 10 == 1) "файла" else "файлов"}. Остальные выбранные файлы не добавлены."
                } else "You can attach up to $count ${if (count == 1) "file" else "files"}. Extra selections were not added."
                assertEquals(expected, resources.getQuantityString(R.plurals.ui_file_count_limit, count, count))
            }
            assertEquals("Keep this independent draft", fixture.controller.state.value.draft)
            assertTrue(fixture.api.sent.isEmpty())
        } catch (error: Throwable) {
            val path = File(compose.activity.getExternalFilesDir(null), "presentation-locale-$locale-failure.txt")
            path.writeText("stage=${stage.intValue}; expandedEditor=${expandedEditor.value}; sends=${fixture.api.sent.size}\n")
            throw error
        } finally { fixture.close() }
    }
}
