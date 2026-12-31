package dev.codex.mobile

import android.app.Application
import android.content.Intent
import android.content.res.Configuration
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.platform.UriHandler
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.unit.Density
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.flow
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.util.Locale
import java.util.concurrent.atomic.AtomicInteger

class AppUpdateScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    @get:Rule val folder = TemporaryFolder()

    @Before fun isolateFixtureUpdater() {
        // The real activity also checks its release channel on start. Cancel that
        // check so its network call cannot hold the fixture's update lock.
        compose.runOnIdle {
            ViewModelProvider(compose.activity)[AppUpdateViewModel::class.java].viewModelScope.cancel()
        }
        compose.waitUntil(5_000) { !appUpdateLock.isLocked }
    }

    @Test fun discoversOnForegroundAndHandsOffInstallationOnlyAfterUserAction() {
        val application = compose.activity.application
        val savedPrivateToken = "github_pat_fixture"
        var stored = AppUpdatePreferences(token = savedPrivateToken, preload = false)
        val preferences = object : AppUpdatePreferenceStore {
            override suspend fun load() = stored
            override suspend fun save(preferences: AppUpdatePreferences) { stored = preferences }
        }
        val apkBytes = "signed APK fixture identity verified by fixture installer".toByteArray()
        val release = AppUpdateRelease(
            "v1.2.3-preview.1", "1.2.3",
            AppUpdateAsset(10, apkBytes.size.toLong(), "codex-mobile-1.2.3.apk", sha256(apkBytes)),
            AppUpdateAsset(11, 100, "codex-mobile-1.2.3.apk.sha256", null),
            privateRepository = false,
        )
        var checks = 0
        var downloads = 0
        val releases = object : AppUpdateReleases {
            override val repository = "fixture/codex-mobile"
            override val privateChannel = false

            override suspend fun latest(token: String?, currentVersion: String): AppUpdateRelease {
                assertNull(token)
                assertEquals("0.11.87", currentVersion)
                checks++
                return release
            }

            override suspend fun download(token: String?, release: AppUpdateRelease, destination: File) {
                assertNull(token)
                downloads++
                destination.writeBytes(apkBytes)
            }
        }
        val confirmation = Intent("dev.codex.mobile.fixture.UPDATE_CONFIRMATION")
        val dismissInstaller = CompletableDeferred<Unit>()
        val installation = object : AppUpdateInstallation {
            override suspend fun verify(file: File, release: AppUpdateRelease) {
                assertArrayEquals(apkBytes, file.readBytes())
            }
            override fun permissionGranted() = true
            override fun permissionSettings() = error("Installation permission is already available")
            override fun install(file: File, release: AppUpdateRelease) = flow {
                assertEquals(apkBytes.toList(), file.readBytes().toList())
                emit(AppUpdateInstallEvent.Confirm(confirmation))
                dismissInstaller.await()
                emit(AppUpdateInstallEvent.Cancelled)
            }
        }
        val model = AppUpdateViewModel(application, preferences, releases, installation, installedVersion = "0.11.87",
            cacheDir = folder.newFolder())
        compose.setFixtureContent {
            ChatTheme("system") {
                Box(Modifier.fillMaxSize().safeDrawingPadding()) {
                    CompositionLocalProvider(LocalAppUpdater provides model) {
                        var updates by remember { mutableStateOf(false) }
                        if (updates) AppUpdateSettingsRoute() else AppUpdateSettingsRow { updates = true }
                    }
                }
            }
        }

        compose.runOnIdle { model.foreground() }
        compose.waitUntil(5_000) { model.state.value.let { it.available == release && it.work == null } }
        compose.onNodeWithTag("settings-app-updates").assertIsDisplayed()
            .assertTextContains(application.getString(R.string.app_update_available, release.version)).performClick()
        compose.onNodeWithTag("app-update-version").assertIsDisplayed()
        compose.onNodeWithTag("app-update-edit-token").assertDoesNotExist()
        compose.onNodeWithTag("app-update-automatic").assertIsOn().performClick()
        compose.waitUntil(5_000) { model.state.value.let { !it.automatic && it.work == null } }
        compose.onNodeWithTag("app-update-automatic").assertIsOff()
        compose.runOnIdle {
            model.foreground()
            assertEquals(AppUpdatePreferences(token = savedPrivateToken, automatic = false, preload = false), stored)
            assertEquals(1, checks)
            assertEquals(0, downloads)
        }
        compose.onNodeWithTag("app-update-check").assertIsEnabled().performClick()
        compose.waitUntil(5_000) { model.state.value.work == null && checks == 2 }
        compose.runOnIdle { assertEquals(2, checks) }
        compose.onNodeWithTag("app-update-install").assertIsEnabled().performClick()
        compose.waitUntil(5_000) { model.confirmation.value == confirmation }
        compose.onNodeWithTag("app-update-status").assertTextEquals(application.getString(R.string.app_update_confirm))
        compose.onNodeWithTag("app-update-install").assertIsNotEnabled()
        compose.runOnIdle {
            assertEquals(1, downloads)
            assertTrue(model.takeConfirmation(confirmation))
            dismissInstaller.complete(Unit)
        }
        compose.waitUntil(5_000) { model.state.value.work == null }
        compose.onNodeWithTag("app-update-status").assertTextEquals(application.getString(R.string.app_update_cancelled))
        compose.onNodeWithTag("app-update-install").assertIsEnabled()
    }

    private class Updates(private val application: Application, private val cache: File) :
        AppUpdatePreferenceStore, AppUpdateReleases, AppUpdateInstallation {
        @Volatile var stored = AppUpdatePreferences()
        @Volatile var published = true
        @Volatile var offline = false
        override val repository = "fixture/codex-mobile"
        override val privateChannel = false
        private val bytes = "synthetic release for the isolated updater".toByteArray()
        val candidate = AppUpdateRelease(
            "v0.12.0-preview.1", "0.12.0",
            AppUpdateAsset(20, bytes.size.toLong(), "codex-mobile-0.12.0.apk", sha256(bytes)),
            AppUpdateAsset(21, 100, "codex-mobile-0.12.0.apk.sha256", null),
            privateRepository = false,
        )
        val checks = AtomicInteger()
        val schedules = mutableListOf<Boolean>()
        val downloads = AtomicInteger()
        val verifications = AtomicInteger()
        val permissionChecks = AtomicInteger()
        val installations = AtomicInteger()
        val allowVerification = CompletableDeferred<Unit>()
        val confirmation = Intent("dev.codex.mobile.fixture.PRELOADED_CONFIRMATION")
        val cancel = CompletableDeferred<Unit>()

        fun newModel() = AppUpdateViewModel(application, this, this, this, installedVersion = "0.11.87", cacheDir = cache,
            schedule = { schedules.add(it) })
        override suspend fun load() = stored
        override suspend fun save(preferences: AppUpdatePreferences) { stored = preferences }
        override suspend fun latest(token: String?, currentVersion: String): AppUpdateRelease? {
            assertNull(token)
            checks.incrementAndGet()
            if (offline) throw AppUpdateException(AppUpdateProblem.Network)
            return candidate.takeIf { published }
        }
        override suspend fun download(token: String?, release: AppUpdateRelease, destination: File) {
            downloads.incrementAndGet()
            assertNull(token)
            assertEquals(candidate, release)
            if (offline) throw AppUpdateException(AppUpdateProblem.Network)
            destination.writeBytes(bytes)
        }
        override suspend fun verify(file: File, release: AppUpdateRelease) {
            assertEquals(candidate, release)
            assertArrayEquals(bytes, file.readBytes())
            verifications.incrementAndGet()
            allowVerification.await()
        }
        override fun permissionGranted(): Boolean {
            permissionChecks.incrementAndGet()
            return true
        }
        override fun permissionSettings() = error("Fixture already has permission")
        override fun install(file: File, release: AppUpdateRelease) = flow<AppUpdateInstallEvent> {
            assertEquals(candidate, release)
            assertArrayEquals(bytes, file.readBytes())
            emit(AppUpdateInstallEvent.Confirm(confirmation))
            cancel.await()
            emit(AppUpdateInstallEvent.Cancelled)
        }.also { installations.incrementAndGet() }
        fun assertNoHandoff() {
            assertEquals(0, permissionChecks.get())
            assertEquals(0, installations.get())
        }
    }

    @Test fun preloadsVerifiesDefersAndUsesTheVerifiedCopyOffline() {
        val updates = Updates(compose.activity.application, folder.newFolder())
        val chat = ComposerReferenceFixture()
        chat.api.models = listOf(ComposerModel("reference-model-1", "GPT-5.4", efforts = listOf("medium"), defaultEffort = "medium"))
        var model by mutableStateOf(updates.newModel())
        var theme by mutableStateOf("dark")
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val config = Configuration(base.resources.configuration).apply { setLocale(Locale.forLanguageTag("ru-RU")) }
        val resources = base.createConfigurationContext(config).resources
        val notes = Chat("reference-chat", "Синхронизация заметок", 1, "idle", project = "notes-mobile")
        val messages = listOf(
            Message("ask", "user", "Проверь, что заметки сохраняются без сети."),
            Message("answer", "assistant", "Отключил сеть и создал заметку. После перезапуска текст остался на месте."),
            Message("followup", "user", "А что происходит после подключения?"),
            Message("result", "assistant", "Заметка появилась на втором устройстве. После повторной синхронизации дубликатов нет.")
        )
        val page = TimelinePage(1, notes.id, "sync", messages.map { TimelineEvent(it.id, "message", message = it) },
            revision = "outline", observedAt = 1, grouped = true)
        val history = HistoryPage(1, notes.id, listOf(Turn("sync", "completed", messages = messages, outline = page)),
            revision = "history", observedAt = 1)
        try {
            compose.waitUntil(5_000) { chat.controller.state.value.ready }
            compose.setFixtureContent {
                val state by chat.controller.state.collectAsState()
                CompositionLocalProvider(LocalAppUpdater provides model, LocalResources provides resources,
                    LocalConfiguration provides config, LocalDensity provides Density(LocalDensity.current.density, 1.1f)) {
                    ChatTheme(theme) {
                        key(model) {
                            MobileScreen(state.copy(selectedChatSummary = notes, history = history, theme = theme, draft = "",
                                timelines = mapOf(page.turnId to TimelineWindow(page, page, current = true))), chat.controller)
                        }
                    }
                }
            }
            compose.openRetainedChat()
            compose.runOnIdle { model.foreground() }
            compose.waitUntil(5_000) { updates.verifications.get() > 0 }
            assertTrue(model.state.value.preload)
            assertFalse(model.state.value.ready)
            compose.onNodeWithTag("app-update-notice-install").assertDoesNotExist()
            updates.assertNoHandoff()
            updates.allowVerification.complete(Unit)
            waitForReady(model)
            compose.waitUntil(5_000) { chat.controller.state.value.composer != null }
            assertEquals(1, updates.downloads.get())
            updates.assertNoHandoff()
            capture("app-update-ready.png")

            click("app-update-notice-later")
            compose.onNodeWithTag("app-update-notice").assertDoesNotExist()
            compose.runOnIdle { theme = "light" }
            val back = resources.getString(R.string.ui_back_chats)
            compose.onNodeWithContentDescription(back).assertIsDisplayed().assertIsEnabled().performClick()
            click("drawer-settings")
            compose.onNodeWithTag("settings-section-updates").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            compose.onNodeWithTag("settings-quick-preload").performScrollTo().assertIsDisplayed().assertIsOn()
            compose.onNodeWithTag("settings-app-updates").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            compose.onNodeWithTag("app-update-automatic").assertIsDisplayed().assertIsOn()
            compose.onNodeWithTag("app-update-preload").assertIsDisplayed().assertIsOn()
            compose.onNodeWithTag("app-update-install").assertIsDisplayed().assertIsEnabled()
            capture("app-update-settings.png")
            click("settings-back")
            compose.leaveSettingsForChat(resources)
            compose.onNodeWithTag("chat-switcher").assertIsDisplayed()
            compose.onNodeWithTag("app-update-notice").assertDoesNotExist()

            updates.offline = true
            compose.runOnIdle { model.foreground() }
            waitForReady(model)
            click("app-update-notice-later")
            compose.onNodeWithTag("app-update-notice").assertDoesNotExist()
            val verifiedBefore = updates.verifications.get()
            // A new updater has no in-memory release or file handle. Only the private cache survives.
            compose.runOnIdle { model = updates.newModel(); model.foreground() }
            waitForReady(model)
            assertTrue(updates.verifications.get() > verifiedBefore)
            assertEquals(1, updates.checks.get())
            assertNull(model.state.value.problem)
            assertEquals(1, updates.downloads.get())
            updates.assertNoHandoff()

            click("app-update-notice-install")
            compose.waitUntil(5_000) { model.confirmation.value == updates.confirmation }
            assertTrue(updates.permissionChecks.get() > 0)
            assertEquals(1, updates.installations.get())
            compose.runOnIdle {
                assertTrue(model.takeConfirmation(updates.confirmation))
                assertFalse(model.takeConfirmation(updates.confirmation))
                updates.cancel.complete(Unit)
            }
            compose.waitUntil(5_000) { model.state.value.let { it.work == null && it.installCancelled } }
            assertNull(model.confirmation.value)
            assertEquals(1, updates.installations.get())
            assertEquals(1, updates.downloads.get())
        } finally {
            updates.allowVerification.complete(Unit)
            updates.cancel.complete(Unit)
            compose.runOnIdle { chat.close() }
        }
    }

    @Test fun manualCheckOffersInstallationInExpandedSettings() {
        val updates = Updates(compose.activity.application, folder.newFolder())
        updates.published = false
        val model = updates.newModel()
        val chat = ComposerReferenceFixture()
        var page by mutableStateOf(SettingsPage.Overview)
        val openedUris = mutableListOf<String>()
        val uriHandler = object : UriHandler {
            override fun openUri(uri: String) { openedUris += uri }
        }
        val releasesUrl = "https://github.com/fixture/codex-mobile/releases"
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val config = Configuration(base.resources.configuration).apply { setLocale(Locale.forLanguageTag("ru-RU")) }
        val resources = base.createConfigurationContext(config).resources
        try {
            compose.waitUntil(5_000) { chat.controller.state.value.ready }
            compose.setFixtureContent {
                val state by chat.controller.state.collectAsState()
                CompositionLocalProvider(LocalAppUpdater provides model, LocalResources provides resources,
                    LocalConfiguration provides config, LocalDensity provides Density(LocalDensity.current.density, 1.1f),
                    LocalUriHandler provides uriHandler) {
                    ChatTheme("dark") {
                        Box(Modifier.fillMaxSize().safeDrawingPadding()) {
                            SettingsScreen(page, null, state, chat.controller, emptyList(), null,
                                openPage = { page = it },
                                inspectComputer = {}, inspectNotificationProfile = {})
                        }
                    }
                }
            }
            compose.runOnIdle { model.foreground() }
            compose.waitUntil(5_000) { model.state.value.let { it.checked && it.work == null } }
            compose.onNodeWithTag("settings-section-updates").performScrollTo().assertIsEnabled().performClick()
            compose.onNodeWithTag("settings-quick-install").assertDoesNotExist()
            compose.onNodeWithTag("app-update-github-releases").performScrollTo()
                .assertTextEquals(resources.getString(R.string.app_update_open_releases))
            click("app-update-github-releases")
            compose.runOnIdle { assertEquals(listOf(releasesUrl), openedUris) }
            updates.published = true
            compose.onNodeWithTag("settings-quick-check").performScrollTo().assertIsEnabled().performClick()
            compose.waitUntil(5_000) { updates.verifications.get() > 0 }
            compose.onNodeWithTag("settings-quick-install").assertIsNotEnabled()
            compose.onNodeWithTag("app-update-github-releases").assertIsEnabled()
            updates.assertNoHandoff()
            updates.allowVerification.complete(Unit)
            compose.waitUntil(5_000) { model.state.value.let { it.ready && it.work == null } }
            assertEquals(1, updates.downloads.get())
            updates.assertNoHandoff()
            compose.onNodeWithTag("settings-quick-install").performScrollTo().assertIsDisplayed().assertIsEnabled()
                .assertTextEquals(resources.getString(R.string.app_update_install_ready))
            click("settings-quick-install")
            compose.waitUntil(5_000) { model.confirmation.value == updates.confirmation }
            compose.onNodeWithTag("settings-quick-install").assertIsNotEnabled()
            assertEquals(1, updates.installations.get())
            assertEquals(1, updates.downloads.get())
            compose.runOnIdle {
                assertTrue(model.takeConfirmation(updates.confirmation))
                updates.cancel.complete(Unit)
            }
            compose.waitUntil(5_000) { model.state.value.let { it.installCancelled && it.work == null } }
            compose.onNodeWithTag("settings-quick-install").performScrollTo().assertIsEnabled()
            compose.runOnIdle { assertEquals(SettingsPage.Overview, page) }
            compose.onNodeWithTag("settings-app-updates").performScrollTo()
            click("settings-app-updates")
            compose.onNodeWithTag("app-update-version").assertIsDisplayed()
            compose.onNodeWithTag("app-update-github-releases").performScrollTo()
            click("app-update-github-releases")
            compose.runOnIdle { assertEquals(listOf(releasesUrl, releasesUrl), openedUris) }
        } finally {
            updates.allowVerification.complete(Unit)
            updates.cancel.complete(Unit)
            compose.runOnIdle { model.viewModelScope.cancel(); chat.close() }
        }
    }

    @Test fun optingOutKeepsAutomaticDiscoveryWithoutDownloading() {
        val directory = folder.newFolder()
        val updates = Updates(compose.activity.application, directory)
        updates.published = false
        updates.allowVerification.complete(Unit)
        var model by mutableStateOf(updates.newModel())
        var settings by mutableStateOf(true)
        compose.setFixtureContent {
            ChatTheme("light") {
                CompositionLocalProvider(LocalAppUpdater provides model) {
                    Box(Modifier.fillMaxSize().safeDrawingPadding()) {
                        if (settings) AppUpdateSettingsRoute() else AppUpdateNotice()
                    }
                }
            }
        }
        compose.runOnIdle { model.foreground() }
        compose.waitUntil(5_000) { model.state.value.let { it.checked && it.work == null } }
        compose.onNodeWithTag("app-update-preload").assertIsDisplayed().assertIsEnabled().assertIsOn().performClick()
        compose.waitUntil(5_000) { model.state.value.let { !it.preload && it.work == null } }
        compose.onNodeWithTag("app-update-preload").assertIsOff()
        compose.onNodeWithTag("app-update-automatic").assertIsOn()
        assertEquals(AppUpdatePreferences(automatic = true, preload = false), updates.stored)
        assertEquals(listOf(true, false), updates.schedules)

        updates.published = true
        compose.runOnIdle { settings = false; model = updates.newModel(); model.foreground() }
        compose.waitUntil(5_000) { model.state.value.let { it.available == updates.candidate && it.work == null } }
        assertFalse(model.state.value.preload)
        assertFalse(model.state.value.ready)
        assertEquals(0, updates.downloads.get())
        updates.assertNoHandoff()
        compose.onNodeWithTag("app-update-notice-install").assertDoesNotExist()
        click("app-update-notice-download")
        waitForReady(model)
        assertEquals(1, updates.downloads.get())
        assertFalse(updates.stored.preload)
        updates.assertNoHandoff()

        // Losing the cache between drawing the notice and tapping must not silently redownload.
        assertTrue(directory.resolve("update.apk").delete())
        click("app-update-notice-install")
        compose.waitUntil(5_000) { model.state.value.let { it.work == null && !it.ready } }
        assertEquals(AppUpdateProblem.InvalidRelease, model.state.value.problem)
        assertEquals(1, updates.downloads.get())
        assertEquals(0, updates.installations.get())
        compose.onNodeWithTag("app-update-notice").assertDoesNotExist()
    }

    private fun waitForReady(model: AppUpdateViewModel) {
        compose.waitUntil(5_000) { model.state.value.let { it.ready && it.work == null } }
        compose.waitUntil(5_000) { compose.onAllNodesWithTag("app-update-notice-install").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("app-update-notice").assertIsDisplayed()
        compose.onNodeWithTag("app-update-notice-install").assertIsDisplayed().assertIsEnabled()
        compose.onNodeWithTag("app-update-notice-later").assertIsDisplayed().assertIsEnabled()
    }

    private fun click(tag: String) = compose.onNodeWithTag(tag).assertIsDisplayed().assertIsEnabled().performClick()

    private fun capture(name: String) {
        compose.waitForIdle()
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        device.waitForIdle(500)
        assertTrue(device.takeScreenshot(File(compose.activity.getExternalFilesDir(null), name)))
    }
}
