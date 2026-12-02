package dev.codex.mobile

import android.app.Application
import android.content.Intent
import android.os.SystemClock
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

internal enum class AppUpdateWork { Settings, Check, Download, Confirmation }

internal data class AppUpdateUiState(
    val repository: String? = null,
    val privateChannel: Boolean = false,
    val loaded: Boolean = false,
    val configured: Boolean = false,
    val automatic: Boolean = true,
    val checked: Boolean = false,
    val available: AppUpdateRelease? = null,
    val work: AppUpdateWork? = null,
    val problem: AppUpdateProblem? = null,
    val installCancelled: Boolean = false,
    val installPermissionNeeded: Boolean = false,
)

internal class AppUpdateViewModel(
    application: Application,
    private val store: AppUpdatePreferenceStore,
    private val releases: AppUpdateReleases,
    private val installation: AppUpdateInstallation,
    private val installedVersion: String = BuildConfig.VERSION_NAME,
    private val elapsed: () -> Long = SystemClock::elapsedRealtime,
) : AndroidViewModel(application) {
    constructor(application: Application) : this(application, AndroidAppUpdatePreferenceStore(application),
        GitHubAppUpdateReleases(), AndroidAppUpdateInstallation(application))

    private val cache = application.cacheDir
    private var preferences = AppUpdatePreferences()
    private var lastCheck: Long? = null
    private var work: Job? = null
    private var noticedTag: String? = null
    private val mutableState = MutableStateFlow(
        AppUpdateUiState(repository = releases.repository, privateChannel = releases.privateChannel)
    )
    val state = mutableState.asStateFlow()
    private val mutableConfirmation = MutableStateFlow<Intent?>(null)
    val confirmation = mutableConfirmation.asStateFlow()

    fun foreground() {
        if (state.value.repository == null) return
        if (state.value.loaded) {
            check(automatic = true)
            return
        }
        runWork(AppUpdateWork.Settings, AppUpdateProblem.Storage, after = { check(automatic = true) }) {
            try {
                preferences = store.load()
                mutableState.update {
                    it.copy(configured = releases.privateChannel && preferences.token != null, automatic = preferences.automatic)
                }
            } finally {
                mutableState.update { it.copy(loaded = true) }
            }
        }
    }

    fun setToken(token: String?) {
        if (state.value.repository == null || !releases.privateChannel) return
        val trimmed = token?.trim()
        if (trimmed != null && !validUpdateToken(trimmed)) return
        save(preferences.copy(token = trimmed), resetRelease = true) { check() }
    }

    fun setAutomatic(automatic: Boolean) {
        if (state.value.repository == null) return
        save(preferences.copy(automatic = automatic), resetRelease = false) { check(automatic = true) }
    }

    private fun save(value: AppUpdatePreferences, resetRelease: Boolean, after: () -> Unit) {
        runWork(AppUpdateWork.Settings, AppUpdateProblem.Storage, after) {
            store.save(value)
            preferences = value
            if (resetRelease) lastCheck = null
            mutableState.update {
                it.copy(configured = releases.privateChannel && value.token != null, automatic = value.automatic,
                    checked = !resetRelease && it.checked, available = it.available.takeUnless { resetRelease },
                    installPermissionNeeded = !resetRelease && it.installPermissionNeeded)
            }
        }
    }

    fun check(automatic: Boolean = false) {
        if (state.value.repository == null) return
        val token = preferences.token.takeIf { releases.privateChannel }
        if (automatic && (!preferences.automatic || lastCheck?.let { elapsed() - it < CHECK_INTERVAL_MS } == true)) return
        runWork(AppUpdateWork.Check, AppUpdateProblem.Network) {
            lastCheck = elapsed()
            val release = releases.latest(token, installedVersion)
            mutableState.update {
                it.copy(checked = true, available = release,
                    installPermissionNeeded = release?.tag == it.available?.tag && it.installPermissionNeeded)
            }
        }
    }

    fun claimNotice(tag: String): Boolean {
        if (noticedTag == tag || state.value.available?.tag != tag) return false
        noticedTag = tag
        return true
    }

    fun startInstall(): Intent? {
        val token = preferences.token.takeIf { releases.privateChannel }
        val release = state.value.available ?: return null
        if (state.value.work != null) return null
        if (!installation.permissionGranted()) {
            mutableState.update { it.copy(installPermissionNeeded = true) }
            return installation.permissionSettings()
        }
        runWork(AppUpdateWork.Download, AppUpdateProblem.Install) {
            mutableState.update { it.copy(installPermissionNeeded = false) }
            val apk = withContext(Dispatchers.IO) { File.createTempFile("codex-update-", ".apk", cache) }
            try {
                releases.download(token, release, apk)
                installation.install(apk, release).collect { event ->
                    when (event) {
                        is AppUpdateInstallEvent.Confirm -> {
                            mutableState.update { it.copy(work = AppUpdateWork.Confirmation) }
                            mutableConfirmation.value = event.intent
                        }
                        AppUpdateInstallEvent.Cancelled -> mutableState.update { it.copy(installCancelled = true) }
                        AppUpdateInstallEvent.Installed -> mutableState.update { it.copy(available = null) }
                    }
                }
            } finally {
                mutableConfirmation.value = null
                apk.delete()
            }
        }
        return null
    }

    fun takeConfirmation(intent: Intent): Boolean = mutableConfirmation.compareAndSet(intent, null)

    fun systemIntentFailed() {
        work?.cancel()
        mutableState.update { it.copy(problem = AppUpdateProblem.Install) }
    }

    private fun runWork(
        kind: AppUpdateWork,
        fallback: AppUpdateProblem,
        after: () -> Unit = {},
        operation: suspend () -> Unit,
    ) {
        if (state.value.work != null) return
        mutableState.update { it.copy(work = kind, problem = null, installCancelled = false) }
        work = viewModelScope.launch {
            try {
                operation()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                val problem = (failure as? AppUpdateException)?.problem ?: fallback
                val releaseInvalid = problem == AppUpdateProblem.ChannelUnavailable ||
                    problem == AppUpdateProblem.Credentials || problem == AppUpdateProblem.InvalidRelease
                mutableState.update {
                    if (kind == AppUpdateWork.Check && releaseInvalid) {
                        it.copy(problem = problem, checked = false, available = null, installPermissionNeeded = false)
                    } else it.copy(problem = problem)
                }
                return@launch
            } finally {
                mutableState.update { it.copy(work = null) }
            }
            after()
        }
    }

    private companion object {
        const val CHECK_INTERVAL_MS = 6L * 60 * 60 * 1000
    }
}
