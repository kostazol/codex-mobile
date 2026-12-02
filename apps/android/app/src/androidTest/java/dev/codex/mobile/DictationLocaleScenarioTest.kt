package dev.codex.mobile

import android.content.res.Configuration
import android.os.SystemClock
import androidx.compose.foundation.layout.*
import androidx.compose.material3.Surface
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.Locale
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Shipped composer and coordinator; Android resource selection, controlled PCM/API transitions. */
class DictationLocaleScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private data class Labels(val starting: String, val recording: String, val transcribing: String,
        val failure: String, val retry: String, val discard: String, val insert: String, val dismiss: String,
        val busy: String, val insertionLimit: String)
    private val english = Labels("Starting microphone…", "Recording…", "Transcribing…", "Dictation could not finish",
        "Retry transcription", "Discard recording", "Insert transcript", "Dismiss",
        "Another recording is being transcribed. Retry when it finishes.",
        "The draft would exceed its 16000-character limit. Shorten your text, then retry to insert the saved transcript. Your original text is unchanged.")
    private val russian = Labels("Включаем микрофон…", "Запись…", "Расшифровка…", "Не удалось завершить диктовку",
        "Повторить расшифровку", "Удалить запись", "Вставить расшифровку", "Закрыть",
        "Другая запись уже расшифровывается. Повторите попытку после её завершения.",
        "Черновик превысит ограничение в 16000 символов. Сократите текст и повторите вставку сохранённой расшифровки. Исходный текст не изменён.")

    @Test fun russianSystemLocaleLocalizesRecordingRecoveryAndRetainedTranscriptInsertion() = checkJourney("ru-RU", russian)
    @Test fun englishSystemLocalePreservesRecordingRecoveryAndRetainedTranscriptInsertion() = checkJourney("en-US", english)
    @Test fun unsupportedSystemLocaleFallsBackAcrossRecordingRecoveryAndTranscriptInsertion() = checkJourney("de-DE", english)

    private fun checkJourney(locale: String, labels: Labels) {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val configuration = Configuration(base.resources.configuration).apply {
            setLocale(Locale.forLanguageTag(locale)); fontScale = if (locale.startsWith("ru")) 1.3f else 1f
        }
        val resources = base.createConfigurationContext(configuration).resources
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val microphoneReady = CompletableDeferred<Unit>(); val finish = CompletableDeferred<Unit>()
        val firstTranscription = CompletableDeferred<Unit>(); val captures = AtomicInteger()
        val requests = CopyOnWriteArrayList<String>(); val sent = CopyOnWriteArrayList<MessageRequest>()
        val retries = CopyOnWriteArrayList<String>(); val ime = AtomicBoolean()
        val transcriptionJob = AtomicReference<Job?>()
        val delegate = ComposerReferenceApi()
        val session = delegate.session.copy(capabilities = delegate.session.capabilities.copy(dictation = true))
        var failNext = true
        val peer = object : MobileApi by delegate {
            override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
            override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult {
                transcriptionJob.set(currentCoroutineContext().job)
                assertEquals(16044, wav.size); requests += operationId
                if (requests.size == 1) firstTranscription.await()
                if (failNext) { failNext = false; throw ApiFailure(429, english.busy, true, "dictation_busy") }
                return DictationResult(operationId, "source transcript Ω")
            }
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
                sent += body; return CommandResult(body.operationId, "accepted", "send")
            }
        }
        val original = "x".repeat(15990)
        val store = object : PrivateStore {
            var saved = SavedState(serverUrl = "https://locale.example.invalid", session = session,
                selectedId = "reference-chat", drafts = mapOf("reference-chat" to original))
            override suspend fun load() = saved
            override suspend fun save(value: SavedState) { saved = value }
        }
        val controller = MobileController({ peer }, store, scope, captureFactory = {
            val attempt = captures.incrementAndGet()
            object : PcmCapture {
                override suspend fun capture(onProgress: (Long, Float) -> Unit): PcmRecording {
                    if (attempt == 2) throw IllegalStateException("Synthetic permanent microphone failure")
                    microphoneReady.await(); onProgress(500, .3f); finish.await()
                    return PcmRecording.memory(ByteArray(16000))
                }
                override fun finish() { finish.complete(Unit) }
                override fun cancel() { finish.complete(Unit) }
            }
        })
        val actions = object : ComposerUiActions by controller.composerUiActions {
            override val dictationUiActions = object : DictationUiActions by controller.dictationUiActions {
                override fun retryRecordedDictation() {
                    val current = controller.state.value
                    retries += "phase=${current.recordedDictation?.phase}; editable=${current.recordedDictation?.canEditDraft}; draftLength=${current.draft.length}; transcriptionActive=${transcriptionJob.get()?.isActive}; ime=${ime.get()}"
                    controller.retryRecordedDictation()
                }
            }
        }
        var stage = "prepare"
        fun phase(value: String) {
            compose.waitUntil(5000) {
                controller.state.value.recordedDictation?.phase == value &&
                    compose.onAllNodesWithTag("voice-$value").fetchSemanticsNodes().isNotEmpty()
            }
            compose.onNodeWithTag("voice-$value").assertIsDisplayed()
        }
        fun semantics(tag: String, value: String) = compose.onNodeWithTag(tag).assert(SemanticsMatcher.expectValue(SemanticsProperties.StateDescription, value))
        fun capture(name: String) {
            val directory = compose.activity.getExternalFilesDir(null)!!
            val current = controller.state.value
            val phaseDescription = runCatching { compose.onNodeWithTag("voice-${current.recordedDictation?.phase}").fetchSemanticsNode().config[SemanticsProperties.StateDescription] }.getOrNull()
            File(directory, "dictation-locale-$locale-$name.txt").writeText("locale=$locale; stage=$stage; phase=${current.recordedDictation?.phase}; visiblePhaseDescription=$phaseDescription; requests=${requests.size}; sends=${sent.size}; draftLength=${current.draft.length}; draftEdited=${current.draft == "Edited draft"}; canEdit=${current.recordedDictation?.canEditDraft}; transcriptionActive=${transcriptionJob.get()?.isActive}; ime=${ime.get()}; retries=$retries\n")
            UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).takeScreenshot(File(directory, "dictation-locale-$locale-$name.png"))
        }
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.runOnIdle { controller.foreground() }
            compose.waitUntil(5000) { controller.state.value.composer?.canSend == true }
            compose.setFixtureContent {
                CompositionLocalProvider(LocalResources provides resources, LocalConfiguration provides configuration,
                    LocalDensity provides Density(LocalDensity.current.density, configuration.fontScale)) {
                    val state by controller.state.collectAsState()
                    val imeVisible = rememberImeVisibility()
                    SideEffect { ime.set(imeVisible) }
                    ChatTheme("dark") { Surface(Modifier.fillMaxSize()) {
                        Box(Modifier.fillMaxSize().safeDrawingPadding().imePadding()) {
                            Column(Modifier.align(Alignment.BottomCenter).widthIn(max = 412.dp).fillMaxWidth()) { ChatComposer(state.composerUi(), actions) }
                        }
                    } }
                }
            }
            stage = "starting"
            compose.onNodeWithTag("voice-input").assertIsEnabled().performClick(); phase("starting")
            compose.onNodeWithText(labels.starting).assertIsDisplayed(); semantics("voice-starting", labels.starting)
            compose.runOnIdle { microphoneReady.complete(Unit) }; phase("recording"); stage = "recording"
            semantics("voice-recording", labels.recording)
            compose.onNodeWithTag("voice-stop").assertIsEnabled().performClick(); phase("transcribing"); stage = "transcribing"
            compose.onNodeWithText(labels.transcribing).assertIsDisplayed(); semantics("voice-transcribing", labels.transcribing)
            compose.runOnIdle { firstTranscription.complete(Unit) }; phase("error"); stage = "retry"
            semantics("voice-error", labels.failure)
            compose.onNodeWithText(labels.busy).assertIsDisplayed()
            compose.onNodeWithTag("voice-retry").assertTextEquals(labels.retry).assertIsEnabled()
            compose.onNodeWithTag("voice-discard").assertTextEquals(labels.discard).assertIsEnabled()
            assertEquals(original, controller.state.value.draft); assertTrue(sent.isEmpty()); capture("retry")
            compose.onNodeWithTag("voice-retry").performClick()
            compose.waitUntil(5000) { controller.state.value.recordedDictation?.canEditDraft == true }; stage = "insert"
            assertEquals(2, requests.size); assertEquals(requests[0], requests[1])
            compose.onNodeWithText(labels.insertionLimit).assertIsDisplayed()
            compose.onNodeWithTag("voice-retry").assertTextEquals(labels.insert).assertIsEnabled()
            stage = "insert-edit"
            compose.onNodeWithTag("draft-input").performTextReplacement("Edited draft")
            compose.waitUntil(5000) { controller.state.value.draft == "Edited draft" && ime.get() }
            compose.onNodeWithTag("draft-input").assertTextEquals("Edited draft")
            // The IME moves this actual touch target. Admit a click only after
            // its real window bounds settle, without retrying the click/deadline.
            var bounds = compose.onNodeWithTag("voice-retry").fetchSemanticsNode().boundsInWindow
            var changedAt = SystemClock.uptimeMillis()
            compose.waitUntil(5000) {
                val next = compose.onNodeWithTag("voice-retry").fetchSemanticsNode().boundsInWindow
                if (next != bounds) { bounds = next; changedAt = SystemClock.uptimeMillis() }
                SystemClock.uptimeMillis() - changedAt >= 250
            }
            stage = "insert-click"
            compose.onNodeWithTag("voice-retry").assertIsEnabled().performClick()
            compose.waitUntil(5000) { retries.size == 2 }
            compose.waitUntil(5000) { controller.state.value.recordedDictation == null }
            assertEquals("Edited draft source transcript Ω", controller.state.value.draft)
            assertEquals(2, requests.size); assertTrue(sent.isEmpty())
            compose.onNodeWithTag("draft-input").assertTextEquals("Edited draft source transcript Ω")
            stage = "dismiss"
            compose.onNodeWithTag("voice-input").assertIsEnabled().performClick(); phase("error")
            compose.onNodeWithTag("voice-discard").assertTextEquals(labels.dismiss).assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.recordedDictation == null }
            stage = "discard"
            compose.runOnIdle { failNext = true }
            compose.onNodeWithTag("voice-input").assertIsEnabled().performClick(); phase("recorded")
            compose.onNodeWithTag("voice-stop").assertIsEnabled().performClick(); phase("error")
            compose.onNodeWithTag("voice-discard").assertTextEquals(labels.discard).assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.recordedDictation == null }
            assertEquals("Edited draft source transcript Ω", controller.state.value.draft)
            assertEquals(3, requests.size); assertTrue(sent.isEmpty()); stage = "finished"; capture("done")
        } catch (failure: Throwable) {
            runCatching { capture("failure") }; throw failure
        } finally {
            microphoneReady.complete(Unit); firstTranscription.complete(Unit); finish.complete(Unit)
            controller.background(); scope.cancel()
        }
    }
}
