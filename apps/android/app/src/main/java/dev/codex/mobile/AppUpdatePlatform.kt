package dev.codex.mobile

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageInstaller
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.content.ContextCompat
import androidx.core.content.IntentCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import java.io.File
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec

@Serializable
internal data class AppUpdatePreferences(val token: String? = null, val automatic: Boolean = true, val preload: Boolean = true) {
    override fun toString() = "AppUpdatePreferences"
}

internal fun validUpdateToken(token: String) = token.startsWith("github_pat_") && token.length in 12..512 &&
    token.all { it in 'a'..'z' || it in 'A'..'Z' || it in '0'..'9' || it == '_' }

internal interface AppUpdatePreferenceStore {
    suspend fun load(): AppUpdatePreferences
    suspend fun save(preferences: AppUpdatePreferences)
}

internal class AndroidAppUpdatePreferenceStore(context: Context) : AppUpdatePreferenceStore {
    private val file = AtomicPrivateFile(File(context.noBackupFilesDir, "app-update-v1.bin"))

    override suspend fun load(): AppUpdatePreferences = mutex.withLock { withContext(Dispatchers.IO) {
        val encrypted = file.openRead()?.use {
            if (it.channel.size() !in 29..4096) throw AppUpdateException(AppUpdateProblem.Storage)
            it.readBytes()
        } ?: return@withContext AppUpdatePreferences()
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, privateStateKey(KEY_ALIAS, create = false), GCMParameterSpec(128, encrypted, 0, 12))
        WireJson.decodeFromString<AppUpdatePreferences>(
            cipher.doFinal(encrypted, 12, encrypted.size - 12).toString(Charsets.UTF_8)
        ).also {
            if (it.token != null && !validUpdateToken(it.token)) throw AppUpdateException(AppUpdateProblem.Storage)
        }
    } }

    override suspend fun save(preferences: AppUpdatePreferences) = mutex.withLock { withContext(Dispatchers.IO) {
        val token = preferences.token
        if (token != null && !validUpdateToken(token)) throw AppUpdateException(AppUpdateProblem.Credentials)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, privateStateKey(KEY_ALIAS, create = true))
        val json = WireJson.encodeToString(preferences).toByteArray(Charsets.UTF_8)
        file.write(cipher.iv + cipher.doFinal(json))
    } }

    private companion object {
        const val KEY_ALIAS = "codex-mobile-app-update-v1"
        val mutex = Mutex()
    }
}

internal sealed interface AppUpdateInstallEvent {
    data class Confirm(val intent: Intent) : AppUpdateInstallEvent
    data object Cancelled : AppUpdateInstallEvent
    data object Installed : AppUpdateInstallEvent
}

internal interface AppUpdateInstallation {
    suspend fun verify(file: File, release: AppUpdateRelease)
    fun permissionGranted(): Boolean
    fun permissionSettings(): Intent
    fun install(file: File, release: AppUpdateRelease): Flow<AppUpdateInstallEvent>
}

internal class AndroidAppUpdateInstallation(private val context: Context) : AppUpdateInstallation {
    private val packageManager = context.packageManager
    private val installer get() = packageManager.packageInstaller

    override suspend fun verify(file: File, release: AppUpdateRelease) = withContext(Dispatchers.IO) {
        verifyIdentity(file, release.version)
    }

    override fun permissionGranted(): Boolean = packageManager.canRequestPackageInstalls()

    override fun permissionSettings(): Intent = Intent(
        Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.fromParts("package", context.packageName, null)
    )

    override fun install(file: File, release: AppUpdateRelease): Flow<AppUpdateInstallEvent> = flow {
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL).apply {
            setAppPackageName(context.packageName)
            setSize(release.apk.size)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_REQUIRED)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) setPackageSource(PackageInstaller.PACKAGE_SOURCE_DOWNLOADED_FILE)
        }
        verify(file, release)
        val id = installer.createSession(params)
        try {
            val action = "${context.packageName}.APP_UPDATE_RESULT.$id"
            val events = Channel<Intent>(Channel.UNLIMITED)
            val receiver = object : BroadcastReceiver() {
                override fun onReceive(context: Context, intent: Intent) {
                    if (intent.action == action && intent.getIntExtra(PackageInstaller.EXTRA_SESSION_ID, -1) == id) {
                        events.trySend(intent)
                    }
                }
            }
            ContextCompat.registerReceiver(context, receiver, IntentFilter(action), ContextCompat.RECEIVER_NOT_EXPORTED)
            val callback = PendingIntent.getBroadcast(context, id, Intent(action).setPackage(context.packageName), PendingIntent.FLAG_MUTABLE)
            try {
                withContext(Dispatchers.IO) {
                    val job = currentCoroutineContext()
                    installer.openSession(id).use { session ->
                        file.inputStream().use { input ->
                            session.openWrite("base.apk", 0, release.apk.size).use { output ->
                                val buffer = ByteArray(32 * 1024)
                                while (true) {
                                    job.ensureActive()
                                    val count = input.read(buffer)
                                    if (count < 0) break
                                    output.write(buffer, 0, count)
                                }
                                session.fsync(output)
                            }
                        }
                        job.ensureActive()
                        session.commit(callback.intentSender)
                    }
                }
                for (event in events) {
                    when (event.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
                        PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                            val confirmation = IntentCompat.getParcelableExtra(event, Intent.EXTRA_INTENT, Intent::class.java)
                                ?: throw AppUpdateException(AppUpdateProblem.Install)
                            emit(AppUpdateInstallEvent.Confirm(confirmation))
                        }
                        PackageInstaller.STATUS_SUCCESS -> {
                            emit(AppUpdateInstallEvent.Installed)
                            break
                        }
                        PackageInstaller.STATUS_FAILURE_ABORTED -> {
                            emit(AppUpdateInstallEvent.Cancelled)
                            break
                        }
                        else -> throw AppUpdateException(AppUpdateProblem.Install)
                    }
                }
            } finally {
                callback.cancel()
                context.unregisterReceiver(receiver)
                events.close()
            }
        } finally {
            runCatching { installer.abandonSession(id) }
        }
    }

    @Suppress("DEPRECATION")
    private fun verifyIdentity(apk: File, version: String) {
        val flags = PackageManager.GET_SIGNING_CERTIFICATES
        val installed = packageManager.getPackageInfo(context.packageName, flags)
        val candidate = packageManager.getPackageArchiveInfo(apk.absolutePath, flags)
            ?: throw AppUpdateException(AppUpdateProblem.InvalidRelease)
        val installedSigners = installed.signingInfo?.apkContentsSigners?.map { sha256(it.toByteArray()) }?.toSet().orEmpty()
        val candidateSigners = candidate.signingInfo?.apkContentsSigners?.map { sha256(it.toByteArray()) }?.toSet().orEmpty()
        if (candidate.packageName != installed.packageName || candidate.versionName != version ||
            candidate.longVersionCode <= installed.longVersionCode || installedSigners.isEmpty() || candidateSigners != installedSigners) {
            throw AppUpdateException(AppUpdateProblem.InvalidRelease)
        }
    }
}
