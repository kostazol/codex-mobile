package dev.codex.mobile

import java.io.File
import java.io.IOException
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable

// WorkManager and the activity run in the same process. Hold this lock across
// release selection, publication and consumption so an install cannot change files.
internal val appUpdateLock = Mutex()

internal class AppUpdateCache(
    private val root: File,
    private val releases: AppUpdateReleases,
    private val installation: AppUpdateInstallation,
    private val installedVersion: String,
) {
    @Serializable private data class Receipt(val repository: String, val privateChannel: Boolean, val release: AppUpdateRelease)

    private val receipt = File(root, "release.json")
    private val apk = File(root, "update.apk")

    suspend fun clear() = withContext(Dispatchers.IO) {
        // Remove the receipt first. Only these files belong to the updater.
        for (file in listOf(receipt, apk)) if (file.exists() && !file.delete()) throw AppUpdateException(AppUpdateProblem.Storage)
        removePartials()
    }

    private fun removePartials() {
        root.listFiles()?.filter { it.name.startsWith("pending-") && (it.name.endsWith(".part") || it.name.endsWith(".apk")) }?.forEach { it.delete() }
    }

    suspend fun restore(): AppUpdateRelease? = withContext(Dispatchers.IO) {
        removePartials()
        val cached = try {
            if (receipt.length() !in 1..4096 || !apk.isFile) null else {
                val entry = WireJson.decodeFromString<Receipt>(receipt.readText())
                entry.release.takeIf {
                    entry.repository == releases.repository && entry.privateChannel == releases.privateChannel &&
                        (!it.privateRepository || releases.privateChannel) && it.validFor(installedVersion)
                }?.also { verify(apk, it) }
            }
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: IOException) {
            null
        } catch (_: IllegalArgumentException) {
            null
        }
        if (cached == null) clear()
        cached
    }

    // A worker might have replaced or withdrawn the advertised release since the last frame.
    suspend fun readyFile(release: AppUpdateRelease): File? = apk.takeIf { restore() == release }

    suspend fun prepare(release: AppUpdateRelease, token: String?): File = withContext(Dispatchers.IO) {
        val repository = releases.repository ?: throw AppUpdateException(AppUpdateProblem.ChannelUnavailable)
        if (!release.validFor(installedVersion) || release.privateRepository && !releases.privateChannel) invalid()
        if (restore() == release) return@withContext apk
        clear()
        if (!root.isDirectory && !root.mkdirs()) throw AppUpdateException(AppUpdateProblem.Storage)
        val pending = File.createTempFile("pending-", ".apk", root)
        try {
            releases.download(token, release, pending)
            verify(pending, release)
            currentCoroutineContext().ensureActive()
            // A crash between renames leaves no receipt and cannot expose partial bytes.
            Files.move(pending.toPath(), apk.toPath(), StandardCopyOption.ATOMIC_MOVE)
            val staged = File.createTempFile("pending-", ".part", root)
            try {
                staged.writeText(WireJson.encodeToString(Receipt(repository, releases.privateChannel, release)))
                Files.move(staged.toPath(), receipt.toPath(), StandardCopyOption.ATOMIC_MOVE)
            } finally { staged.delete() }
            apk
        } finally { pending.delete() }
    }

    private suspend fun verify(file: File, release: AppUpdateRelease) {
        if (file.length() != release.apk.size) invalid()
        val digest = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { input ->
            val buffer = ByteArray(32 * 1024)
            while (true) {
                currentCoroutineContext().ensureActive()
                val count = input.read(buffer)
                if (count < 0) break
                digest.update(buffer, 0, count)
            }
        }
        if (digest.digest().joinToString("") { "%02x".format(it) } != release.apk.sha256) invalid()
        installation.verify(file, release)
    }

    private fun invalid(): Nothing = throw AppUpdateException(AppUpdateProblem.InvalidRelease)
}
