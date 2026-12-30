package dev.codex.mobile

import android.icu.text.SimpleDateFormat
import android.icu.util.TimeZone
import android.text.format.DateFormat
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import java.io.File
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.util.Date

/** Local drafting and first send over authenticated C# fixture HTTP. */
class ProjectCreationScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private fun saved() = runBlocking { EncryptedStore(compose.activity).load() }

    // The full native run shares a pairing across scenarios. Use the app's
    // normal refresh path before test-only reads with an expiring access token.
    private fun <T> readProjectApi(read: suspend HttpApi.(String) -> T): T {
        val stored = saved()
        val previous = requireNotNull(stored.session)
        fun request(state: SavedState): T =
            runBlocking { HttpApi(state.serverUrl).read(requireNotNull(state.session).accessToken) }
        fun refresh(): SavedState {
            val current = controller()
            compose.runOnIdle { current.refreshProjects() }
            compose.waitUntil(15000) {
                val session = saved().session
                session != null && session.accessToken != previous.accessToken &&
                    session.accessExpiresAt > System.currentTimeMillis() + 10_000
            }
            return saved()
        }
        if (previous.accessExpiresAt <= System.currentTimeMillis() + 10_000) return request(refresh())
        return try { request(stored) } catch (failure: ApiFailure) {
            if (failure.status != 401) throw failure
            request(refresh())
        }
    }
    private fun waitTag(tag: String) = compose.waitUntil(20000) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }

    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle()
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }

    private fun controller(): MobileController =
        compose.runOnIdle { ViewModelProvider(compose.activity)[MobileViewModel::class.java].controller }

    private fun openProjectFolder(project: String) {
        waitTag("drawer-projects")
        compose.onNodeWithTag("drawer-projects").assertIsEnabled().performClick()
        waitTag(project)
        compose.onNodeWithTag(project).assertIsEnabled().performClick()
        waitTag("feed-new-chat")
    }

    private fun assertFolderHistory(projectId: String?, projectName: String, chatId: String): Chat {
        val page = readProjectApi { token ->
            requireNotNull(projectChats(token, projectId, projectless = projectId == null).body)
        }
        val chat = (page.priority + page.recent).single { it.id == chatId }
        val pcName = controller().state.value.serverLabel(saved().serverUrl)
        val header = compose.activity.getString(R.string.feed_folder_title, pcName, projectName)
        compose.onNodeWithText(header, useUnmergedTree = true).assertIsDisplayed()

        val rowTag = "chat-${chat.id}"
        waitTag(rowTag)
        val withinRow = hasAnyAncestor(hasTestTag(rowTag))
        val title = compose.onNode(hasText(chat.title) and withinRow, useUnmergedTree = true).assertIsDisplayed()
        val caption = compose.onNode(hasTestTag("chat-activity-time") and withinRow, useUnmergedTree = true)
            .assertIsDisplayed().assertTextEquals(expectedActivityCaption(chat.updatedAt))
        assertTrue("The timestamp must be below the title",
            title.fetchSemanticsNode().boundsInRoot.bottom <= caption.fetchSemanticsNode().boundsInRoot.top)
        val contrast = textContrast(caption)
        assertTrue("The timestamp must be legible and visually quieter than the title",
            contrast >= 4.5f && contrast < textContrast(title))
        for (label in listOf(pcName, projectName)) {
            compose.onNode(hasText(label) and withinRow, useUnmergedTree = true).assertDoesNotExist()
        }
        return page.recent.first()
    }

    private fun readChatChoice(chatId: String): NewChatModelChoice = readProjectApi { token ->
        val options = composer(token, chatId)
        NewChatModelChoice(requireNotNull(options.selectedModel), requireNotNull(options.selectedEffort))
    }

    private fun expectedActivityCaption(updatedAt: Long): String {
        val activity = compose.activity
        val locale = activity.resources.configuration.locales[0]
        val zone = ZoneId.systemDefault()
        val today = LocalDate.now(zone)
        val day = Instant.ofEpochMilli(updatedAt).atZone(zone).toLocalDate()
        val date = when {
            day == today || day == today.minusDays(1) -> ""
            day.year == today.year -> "MMMd"
            else -> "yMMMd"
        }
        val time = if (DateFormat.is24HourFormat(activity)) "Hm" else "hm"
        val pattern = DateFormat.getBestDateTimePattern(locale, date + time)
        return SimpleDateFormat(pattern, locale).apply {
            timeZone = TimeZone.getTimeZone(zone.id)
        }.format(Date(updatedAt))
    }

    private fun assertDraftLayoutWithKeyboard(pcName: String, projectName: String) {
        val decorView = compose.activity.window.decorView
        compose.waitUntil(10000) {
            compose.runOnUiThread {
                ViewCompat.getRootWindowInsets(decorView)?.isVisible(WindowInsetsCompat.Type.ime()) == true
            }
        }
        compose.onNodeWithTag("draft-input").assertIsFocused()
        compose.onNodeWithTag("new-chat-back").assertIsDisplayed().assertIsEnabled()

        val title = compose.onNodeWithText(compose.activity.getString(R.string.new_chat), useUnmergedTree = true)
            .assertIsDisplayed()
        assertTextContrast(title, "New chat title")
        for ((tag, label) in listOf("new-chat-pc" to pcName, "new-chat-project" to projectName)) {
            val text = compose.onNode(hasText(label) and hasAnyAncestor(hasTestTag(tag)), useUnmergedTree = true)
            assertTextContrast(text.assertIsDisplayed(), tag)
        }

        val screen = compose.onNodeWithTag("new-chat-draft").fetchSemanticsNode().boundsInRoot
        val heading = title.fetchSemanticsNode().boundsInRoot
        val pc = compose.onNodeWithTag("new-chat-pc").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val project = compose.onNodeWithTag("new-chat-project").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val composer = compose.onNodeWithTag("composer-shell").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val centerTolerance = with(compose.density) { 2.dp.toPx() }
        val composerGap = with(compose.density) { 32.dp.toPx() }
        assertEquals("The New chat title must be centered", screen.center.x, heading.center.x, centerTolerance)
        assertTrue("The PC and project must stay in order above the composer",
            heading.bottom <= pc.top && pc.bottom <= project.top && project.bottom <= composer.top)
        assertTrue("The project row must stay next to the composer even when the keyboard is showing",
            composer.top - project.bottom <= composerGap)
    }

    private fun assertTextContrast(text: SemanticsNodeInteraction, label: String) {
        assertTrue("$label must render legible text", textContrast(text) >= 4.5f)
    }

    private fun textContrast(text: SemanticsNodeInteraction): Float {
        val pixels = text.captureToImage().toPixelMap()
        var darkest = 1f
        var lightest = 0f
        for (y in 0 until pixels.height) for (x in 0 until pixels.width) {
            val luminance = pixels[x, y].luminance()
            darkest = minOf(darkest, luminance)
            lightest = maxOf(lightest, luminance)
        }
        return (lightest + .05f) / (darkest + .05f)
    }

    private fun receiveCreatedThread(controller: MobileController, original: String?, text: String): String {
        compose.waitUntil(20000) {
            val state = controller.state.value
            state.selectedId != original && state.selectedId?.startsWith("chat-created-") == true &&
                controller.newChatDrafts.value.active == null && state.history?.threadId == state.selectedId &&
                state.history?.turns?.flatMap { it.messages }?.any { it.text.contains(text) } == true
        }
        compose.onNodeWithTag("new-chat-draft").assertDoesNotExist()
        return requireNotNull(controller.state.value.selectedId)
    }

    private fun writeDraft(text: String) {
        compose.onNodeWithTag("draft-input").assertIsEnabled().performTextReplacement(text)
    }

    private fun overrideModelAndEffort(controller: MobileController, initialChoice: NewChatModelChoice) {
        assertDisplayedChoice(controller, initialChoice)
        compose.onNodeWithTag("send-message").assertIsEnabled()
        compose.onNodeWithTag("model-picker").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("model-menu").assertIsEnabled().performClick()
        val modelTag = "model-${manualChoice.model}"
        waitTag(modelTag)
        compose.onNodeWithTag(modelTag).assertIsDisplayed().assertIsEnabled().performClick()
        val effortTag = "effort-${manualChoice.effort}"
        waitTag(effortTag)
        assertEquals(NewChatModelChoice(manualChoice.model, "high"), controller.newChatDrafts.value.active?.modelChoice)
        compose.onNodeWithTag(effortTag).assertIsDisplayed().assertIsEnabled().performClick()
        assertDisplayedChoice(controller, manualChoice)
        compose.onNodeWithTag("send-message").assertIsEnabled()
    }

    private fun assertDisplayedChoice(controller: MobileController, choice: NewChatModelChoice) {
        compose.waitUntil(10000) {
            val draft = controller.newChatDrafts.value
            draft.active?.modelChoice == choice && !draft.optionsBusy && draft.options?.supportsDraftChoice(choice) == true
        }
        val model = requireNotNull(controller.newChatDrafts.value.options).models.single { it.id == choice.model }
        val effort = compose.activity.getString(when (choice.effort) {
            "medium" -> R.string.composer_effort_medium
            "xhigh" -> R.string.composer_effort_xhigh
            else -> error("Unexpected fixture reasoning effort ${choice.effort}")
        })
        val accessibleLabel = compose.activity.getString(R.string.ui_model_settings_label, "${model.label} · $effort")
        compose.onNodeWithTag("model-picker").assertIsDisplayed()
            .assertTextContains(model.label).assertTextContains(effort, substring = true)
            .assertContentDescriptionEquals(accessibleLabel)
        val pickerChild = hasAnyAncestor(hasTestTag("model-picker"))
        val modelText = hasText(model.label) and pickerChild
        val effortText = hasText(effort) and pickerChild
        compose.onNode(modelText, useUnmergedTree = true).assertIsDisplayed()
        compose.onNode(effortText, useUnmergedTree = true).assertIsDisplayed()
        val labels = compose.onAllNodes(modelText or effortText, useUnmergedTree = true).fetchSemanticsNodes()
        // The resumed draft opens the keyboard. Compare both bounds in one UI frame.
        val (modelBounds, effortBounds) = compose.runOnIdle {
            labels.single(modelText::matches).boundsInRoot to labels.single(effortText::matches).boundsInRoot
        }
        assertTrue("Model and effort must each have space in the picker", modelBounds.width > 0f && effortBounds.width > 0f)
        assertTrue("The effort must be below the model ($modelBounds, $effortBounds)", modelBounds.bottom <= effortBounds.top)
    }

    private fun send() {
        compose.waitUntil(10000) { runCatching { compose.onNodeWithTag("send-message").assertIsEnabled() }.isSuccess }
        compose.onNodeWithTag("send-message").assertIsEnabled().performClick()
    }

    private fun assertExplicitMessageReceipt(controller: MobileController, threadId: String, text: String, choice: NewChatModelChoice) {
        // The synthetic C# source exposes the same operation ID as the first history turn.
        val turn = requireNotNull(controller.state.value.history).turns.single { item ->
            item.messages.any { it.role == "user" && it.text == text }
        }
        val request = MessageRequest(turn.id, text, model = choice.model, effort = choice.effort, delivery = "now")
        val receipt = readProjectApi { token -> messageReceipt(token, threadId, request) }
        assertEquals(CommandResult(turn.id, "accepted", "send"), receipt)
    }

    private fun catalog(): Set<String> = readProjectApi { token ->
        val chats = requireNotNull(chats(token).body)
        (chats.recent + chats.priority).map { it.id }.toSet()
    }

    @Test fun projectlessFolderAndCurrentChatMenuCreateDistinctEmptyChatsWithoutProjectMembership() {
        waitTag("feed-new-chat")
        val controller = controller()
        val original = controller.state.value.selectedId
        val before = catalog()
        openProjectFolder("project-none")
        val latestProjectlessChat = assertFolderHistory(null, compose.activity.getString(R.string.ui_no_project), "chat-25")
        val projectlessChoice = readChatChoice(latestProjectlessChat.id)
        capture("project-create-projectless-folder.png")
        compose.onNodeWithTag("feed-new-chat").assertIsEnabled().performClick()
        waitTag("new-chat-draft")
        compose.onNodeWithTag("new-chat-project").assertTextContains("No project")
        assertEquals(before, catalog())
        compose.onNodeWithTag("new-chat-back").performClick()
        compose.onNodeWithTag("new-chat-draft").assertDoesNotExist()
        assertTrue(controller.newChatDrafts.value.drafts.isEmpty())
        assertEquals(before, catalog())

        compose.onNodeWithTag("feed-new-chat").performClick()
        waitTag("new-chat-draft")
        val firstMessage = "An independent phone task"
        writeDraft(firstMessage)
        overrideModelAndEffort(controller, projectlessChoice)
        send()
        val first = receiveCreatedThread(controller, original, firstMessage)
        assertExplicitMessageReceipt(controller, first, firstMessage, manualChoice)
        assertNull(controller.state.value.selectedChat?.projectId)
        assertEquals(setOf(first), catalog() - before)

        compose.onNodeWithTag("draft-input").performTextReplacement("Keep the independent draft")
        compose.onNodeWithTag("header-overflow").performClick()
        waitTag("menu-new-chat")
        compose.onNodeWithTag("menu-new-chat").assertIsEnabled().performClick()
        waitTag("new-chat-draft")
        compose.onNodeWithTag("new-chat-project").assertTextContains("No project")
        assertEquals(first, controller.state.value.selectedId)
        assertEquals(setOf(first), catalog() - before)
        val secondMessage = "A second independent phone task"
        val secondChoice = readChatChoice(first)
        assertDisplayedChoice(controller, secondChoice)
        writeDraft(secondMessage)
        send()
        val second = receiveCreatedThread(controller, first, secondMessage)
        assertExplicitMessageReceipt(controller, second, secondMessage, secondChoice)
        assertNull(controller.state.value.selectedChat?.projectId)
        assertEquals(setOf(first, second), catalog() - before)
        assertEquals("Keep the independent draft", saved().drafts[first])
        assertTrue(saved().newChatDrafts.isEmpty())
    }

    @Test fun folderAndCurrentChatMenuCreateDistinctEmptyChatsInTheSameProject() {
        waitTag("feed-new-chat")
        val controller = controller()
        val original = controller.state.value.selectedId
        val before = catalog()
        openProjectFolder("project-project-beta")
        val latestProjectChat = assertFolderHistory("project-beta", "Project Beta", "chat-19")
        val projectChoice = readChatChoice(latestProjectChat.id)
        capture("project-create-folder.png")
        compose.onNodeWithTag("feed-new-chat").assertIsEnabled().performClick()
        waitTag("new-chat-draft")
        val destination = requireNotNull(controller.newChatDrafts.value.active).destination
        assertDraftLayoutWithKeyboard(controller.state.value.serverLabel(destination.origin), requireNotNull(destination.projectName))
        capture("project-create-empty.png")
        val firstMessage = "New project task from the phone"
        writeDraft(firstMessage)
        assertDisplayedChoice(controller, projectChoice)
        compose.onNodeWithTag("send-message").assertIsEnabled()
        val localId = requireNotNull(controller.newChatDrafts.value.activeId)
        assertEquals(original, controller.state.value.selectedId)
        assertEquals(before, catalog())
        compose.onNodeWithTag("new-chat-back").performClick()
        waitTag("resume-new-chat-$localId")
        assertEquals(before, catalog())
        compose.onNodeWithTag("resume-new-chat-$localId").assertIsEnabled().performClick()
        compose.onNodeWithTag("draft-input").assertTextContains(firstMessage)
        assertDisplayedChoice(controller, projectChoice)
        val first = try {
            send()
            receiveCreatedThread(controller, original, firstMessage)
        } catch (failure: Throwable) {
            File(compose.activity.getExternalFilesDir(null), "project-create-send-diagnostic.txt").writeText(buildString {
                val draft = controller.newChatDrafts.value.active
                appendLine("Draft exists: ${draft != null}")
                appendLine("Has thread: ${draft?.thread != null}")
                appendLine("Has creation operation: ${draft?.creation != null}")
                appendLine("Has message operation: ${draft?.message != null}")
            })
            runCatching { capture("project-create-send-failure.png") }
            throw failure
        }
        assertExplicitMessageReceipt(controller, first, firstMessage, projectChoice)
        assertEquals("project-beta", controller.state.value.selectedChat?.projectId)

        compose.onNodeWithTag("header-overflow").performClick()
        waitTag("menu-new-chat")
        capture("project-create-menu.png")
        compose.onNodeWithTag("menu-new-chat").assertIsEnabled().performClick()
        waitTag("new-chat-draft")
        assertEquals("project-beta", controller.newChatDrafts.value.active?.destination?.projectFilter)
        assertEquals(setOf(first), catalog() - before)
        val secondMessage = "A second task in the same project"
        assertDisplayedChoice(controller, projectChoice)
        writeDraft(secondMessage)
        send()
        val second = receiveCreatedThread(controller, first, secondMessage)
        assertExplicitMessageReceipt(controller, second, secondMessage, projectChoice)
        capture("project-create-menu-result.png")
        assertEquals("project-beta", controller.state.value.selectedChat?.projectId)
        assertEquals(setOf(first, second), catalog() - before)
        assertTrue(saved().newChatDrafts.isEmpty())
    }

    private companion object {
        val manualChoice = NewChatModelChoice("example-reasoning", "xhigh")
    }
}
