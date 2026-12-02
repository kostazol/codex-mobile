package dev.codex.mobile

import android.content.Intent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.flow.flow
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import java.io.File

class AppUpdateScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun discoversOnForegroundAndHandsOffInstallationOnlyAfterUserAction() {
        val application = compose.activity.application
        val savedPrivateToken = "github_pat_fixture"
        var stored = AppUpdatePreferences(token = savedPrivateToken)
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
            override fun permissionGranted() = true
            override fun permissionSettings() = error("Installation permission is already available")
            override fun install(file: File, release: AppUpdateRelease) = flow {
                assertEquals(apkBytes.toList(), file.readBytes().toList())
                emit(AppUpdateInstallEvent.Confirm(confirmation))
                dismissInstaller.await()
                emit(AppUpdateInstallEvent.Cancelled)
            }
        }
        val model = AppUpdateViewModel(application, preferences, releases, installation, installedVersion = "0.11.87")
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
        compose.onNodeWithTag("settings-app-updates").assertIsDisplayed()
            .assertTextContains(application.getString(R.string.app_update_available, release.version)).performClick()
        compose.onNodeWithTag("app-update-version").assertIsDisplayed()
        compose.onNodeWithTag("app-update-edit-token").assertDoesNotExist()
        compose.onNodeWithTag("app-update-automatic").assertIsOn().performClick()
        compose.onNodeWithTag("app-update-automatic").assertIsOff()
        compose.runOnIdle {
            model.foreground()
            assertEquals(AppUpdatePreferences(token = savedPrivateToken, automatic = false), stored)
            assertEquals(1, checks)
            assertEquals(0, downloads)
        }
        compose.onNodeWithTag("app-update-check").assertIsEnabled().performClick()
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
}
