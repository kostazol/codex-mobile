package dev.codex.mobile

import android.content.Context
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import java.io.File
import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.sync.withLock

internal const val APP_UPDATE_INTERVAL_HOURS = 6L
private const val WORK = "github-app-update-v1"

internal fun appUpdateDirectory(context: Context) = File(context.cacheDir, "app-update-v1")

internal fun scheduleAppUpdates(context: Context, enabled: Boolean) {
    val manager = WorkManager.getInstance(context)
    if (!enabled) {
        manager.cancelUniqueWork(WORK)
        return
    }
    val request = PeriodicWorkRequestBuilder<AppUpdateWorker>(APP_UPDATE_INTERVAL_HOURS, TimeUnit.HOURS)
        .setInitialDelay(APP_UPDATE_INTERVAL_HOURS, TimeUnit.HOURS)
        .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED)
            .setRequiresStorageNotLow(true).build())
        .build()
    manager.enqueueUniquePeriodicWork(WORK, ExistingPeriodicWorkPolicy.KEEP, request)
}

internal fun AppUpdatePreferences.canPreload(releases: AppUpdateReleases) =
    automatic && preload && releases.repository != null && (!releases.privateChannel || token != null)

internal suspend fun preloadAppUpdate(
    preferences: AppUpdatePreferences,
    releases: AppUpdateReleases,
    cache: AppUpdateCache,
    installedVersion: String,
) {
    if (!preferences.canPreload(releases)) return
    val token = preferences.token.takeIf { releases.privateChannel }
    try {
        val release = releases.latest(token, installedVersion)
        if (release == null) cache.clear() else cache.prepare(release, token)
    } catch (failure: AppUpdateException) {
        if (failure.problem != AppUpdateProblem.Network) cache.clear()
        throw failure
    }
}

// No credentials, APK paths, or release metadata are passed to WorkManager.
class AppUpdateWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = try {
        appUpdateLock.withLock {
            val context = applicationContext
            val preferences = AndroidAppUpdatePreferenceStore(context).load()
            val releases = GitHubAppUpdateReleases()
            val cache = AppUpdateCache(appUpdateDirectory(context), releases, AndroidAppUpdateInstallation(context),
                BuildConfig.VERSION_NAME)
            preloadAppUpdate(preferences, releases, cache, BuildConfig.VERSION_NAME)
            Result.success()
        }
    } catch (cancelled: CancellationException) {
        throw cancelled
    } catch (failure: Exception) {
        // An unavailable signing key or rejected update must not cause a retry loop.
        val transient = if (failure is AppUpdateException) failure.problem == AppUpdateProblem.Network else failure is IOException
        if (transient && runAttemptCount < 2) Result.retry() else Result.failure()
    }
}
