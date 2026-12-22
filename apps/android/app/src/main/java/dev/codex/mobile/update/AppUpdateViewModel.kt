package dev.codex.mobile

import android.app.Application
import android.content.Intent
import android.os.SystemClock
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import java.io.File
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.withLock

internal enum class AppUpdateWork { Settings, Check, Download, Confirmation }

internal data class AppUpdateUiState(
    val repository: String? = null,
    val privateChannel: Boolean = false,
    val loaded: Boolean = false,
    val configured: Boolean = false,
    val automatic: Boolean = true,
    val preload: Boolean = true,
    val checked: Boolean = false,
    val available: AppUpdateRelease? = null,
    val ready: Boolean = false,
    val deferred: Boolean = false,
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
    cacheDir: File = appUpdateDirectory(application),
    private val schedule: (Boolean) -> Unit = {},
) : AndroidViewModel(application) {
    constructor(application: Application) : this(application, AndroidAppUpdatePreferenceStore(application),
        GitHubAppUpdateReleases(), AndroidAppUpdateInstallation(application),
        schedule = { scheduleAppUpdates(application, it) })

    private val cache = AppUpdateCache(cacheDir, releases, installation, installedVersion)
    private var preferences = AppUpdatePreferences()
    private var lastCheck: Long? = null
    private var work: Job? = null
    private val mutableState = MutableStateFlow(
        AppUpdateUiState(repository = releases.repository, privateChannel = releases.privateChannel)
    )
    val state = mutableState.asStateFlow()
    private val mutableConfirmation = MutableStateFlow<Intent?>(null)
    val confirmation = mutableConfirmation.asStateFlow()
    private val token get() = preferences.token.takeIf { releases.privateChannel }

    fun foreground() {
        if (state.value.repository == null || state.value.work != null) return
        runWork(AppUpdateWork.Settings, AppUpdateProblem.Storage) {
            if (!state.value.loaded) {
                preferences = store.load()
                publishPreferences()
            }
            // A periodic worker may have finished, withdrawn or replaced a release while away.
            val cached = cache.restore()
            // A cold start with a verified download should never wait for the GitHub API.
            // WorkManager keeps the cache current, and manual checks remain available.
            if (cached != null && lastCheck == null) lastCheck = elapsed()
            val old = state.value
            val available = cached ?: old.available.takeUnless { old.ready }
            mutableState.update { it.copy(available = available, ready = cached != null, deferred = false,
                installPermissionNeeded = it.installPermissionNeeded && available == old.available) }
            if (preferences.automatic && lastCheck?.let { elapsed() - it in 0 until CHECK_INTERVAL_MS } != true) {
                refresh()
            }
        }
    }

    private fun publishPreferences() {
        mutableState.update { it.copy(loaded = true, configured = token != null,
            automatic = preferences.automatic, preload = preferences.preload) }
        schedule(preferences.canPreload(releases))
    }

    fun setToken(token: String?) {
        if (state.value.repository == null || !releases.privateChannel) return
        val trimmed = token?.trim()
        if (trimmed != null && !validUpdateToken(trimmed)) return
        save(preferences.copy(token = trimmed), resetRelease = true)
    }

    fun setAutomatic(automatic: Boolean) = save(preferences.copy(automatic = automatic))
    fun setPreload(preload: Boolean) = save(preferences.copy(preload = preload))

    private fun save(value: AppUpdatePreferences, resetRelease: Boolean = false) {
        if (!state.value.loaded || value == preferences || state.value.repository == null) return
        runWork(AppUpdateWork.Settings, AppUpdateProblem.Storage) {
            if (resetRelease) {
                cache.clear()
                lastCheck = null
                mutableState.update { it.copy(checked = false, available = null, ready = false, installPermissionNeeded = false) }
            }
            store.save(value)
            preferences = value
            publishPreferences()
            if (resetRelease || value.automatic && (value.preload || lastCheck == null)) refresh()
        }
    }

    fun check() = runWork(AppUpdateWork.Check, AppUpdateProblem.Network) {
        if (!state.value.loaded) {
            preferences = store.load()
            publishPreferences()
        }
        refresh()
    }

    private suspend fun refresh() {
        mutableState.update { it.copy(work = AppUpdateWork.Check) }
        lastCheck = elapsed()
        val release = releases.latest(token, installedVersion)
        val same = release == state.value.available
        val ready = release != null && cache.readyFile(release) != null
        if (!ready) cache.clear()
        mutableState.update { it.copy(checked = true, available = release, ready = ready,
            installPermissionNeeded = same && it.installPermissionNeeded, deferred = same && it.deferred) }
        if (release != null && !state.value.ready && preferences.canPreload(releases)) prepare(release)
    }

    private suspend fun prepare(release: AppUpdateRelease): File {
        mutableState.update { it.copy(work = AppUpdateWork.Download) }
        val file = cache.prepare(release, token)
        mutableState.update { it.copy(ready = true) }
        return file
    }

    fun download() {
        val release = state.value.available ?: return
        runWork(AppUpdateWork.Download, AppUpdateProblem.Network) { prepare(release) }
    }

    fun deferNotice() = mutableState.update { it.copy(deferred = true) }

    fun startInstall(): Intent? {
        val release = state.value.available ?: return null
        if (state.value.work != null) return null
        if (!installation.permissionGranted()) {
            mutableState.update { it.copy(installPermissionNeeded = true) }
            return installation.permissionSettings()
        }
        runWork(AppUpdateWork.Download, AppUpdateProblem.Install) {
            mutableState.update { it.copy(installPermissionNeeded = false, deferred = true) }
            val apk = if (state.value.ready) {
                cache.readyFile(release) ?: run {
                    // Do not fetch a stale release or install different bytes under an old prompt.
                    val current = cache.restore()
                    lastCheck = null
                    mutableState.update { it.copy(available = current, ready = current != null,
                        checked = false, deferred = false, problem = if (current == null) AppUpdateProblem.InvalidRelease else null) }
                    return@runWork
                }
            } else prepare(release)
            try {
                installation.install(apk, release).collect { event ->
                    when (event) {
                        is AppUpdateInstallEvent.Confirm -> {
                            mutableState.update { it.copy(work = AppUpdateWork.Confirmation) }
                            mutableConfirmation.value = event.intent
                        }
                        AppUpdateInstallEvent.Cancelled -> mutableState.update { it.copy(installCancelled = true) }
                        AppUpdateInstallEvent.Installed -> {
                            mutableState.update { it.copy(available = null, ready = false) }
                            cache.clear()
                        }
                    }
                }
            } finally { mutableConfirmation.value = null }
        }
        return null
    }

    fun takeConfirmation(intent: Intent): Boolean = mutableConfirmation.compareAndSet(intent, null)

    fun systemIntentFailed() {
        work?.cancel()
        mutableState.update { it.copy(problem = AppUpdateProblem.Install, deferred = false) }
    }

    private fun runWork(kind: AppUpdateWork, fallback: AppUpdateProblem, operation: suspend () -> Unit) {
        if (state.value.repository == null || state.value.work != null) return
        mutableState.update { it.copy(work = kind, problem = null, installCancelled = false) }
        work = viewModelScope.launch {
            try {
                appUpdateLock.withLock {
                    try {
                        operation()
                    } catch (failure: AppUpdateException) {
                        if (failure.problem in listOf(AppUpdateProblem.ChannelUnavailable, AppUpdateProblem.Credentials,
                                AppUpdateProblem.InvalidRelease)) {
                            mutableState.update { it.copy(checked = false, available = null, ready = false, installPermissionNeeded = false) }
                            cache.clear()
                        }
                        throw failure
                    }
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                mutableState.update {
                    val problem = (failure as? AppUpdateException)?.problem ?: when (it.work) {
                        AppUpdateWork.Check -> AppUpdateProblem.Network
                        AppUpdateWork.Download -> if (fallback == AppUpdateProblem.Install) fallback else AppUpdateProblem.Network
                        else -> fallback
                    }
                    it.copy(problem = problem, deferred = false)
                }
            } finally {
                mutableState.update { it.copy(work = null) }
            }
        }
    }

    private companion object {
        const val CHECK_INTERVAL_MS = APP_UPDATE_INTERVAL_HOURS * 60 * 60 * 1000
    }
}
