package dev.codex.mobile

import android.app.DownloadManager
import android.content.Context
import android.net.Uri
import android.os.Build
import android.os.Environment
import java.io.File

/** Once queued, Android owns the transfer and its notification. */
internal object MessageDownloadSystem {
    val available: Boolean get() = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q

    fun enqueue(context: Context, download: SystemMessageDownloadRequest, mimeType: String?) {
        check(available)
        val name = downloadFileName(context, download.metadata.name)
        val manager = context.getSystemService(DownloadManager::class.java)
        val destination = availableName(manager, name)
        val request = DownloadManager.Request(Uri.parse(download.url))
            .addRequestHeader("Authorization", "Download ${download.ticket}")
            .addRequestHeader("Accept-Encoding", "identity")
            .setTitle(destination)
            .setMimeType(downloadMimeType(destination, mimeType))
            .setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, destination)
            .setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED)
        check(manager.enqueue(request) != -1L) { "Android did not queue the download." }
    }

    private fun availableName(manager: DownloadManager, name: String): String {
        val directory = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS)
        val occupied = mutableSetOf<String>()
        manager.query(DownloadManager.Query().setFilterByStatus(
            DownloadManager.STATUS_PENDING or DownloadManager.STATUS_RUNNING or DownloadManager.STATUS_PAUSED
        ))?.use { cursor ->
            val column = cursor.getColumnIndexOrThrow(DownloadManager.COLUMN_TITLE)
            while (cursor.moveToNext()) cursor.getString(column)?.let(occupied::add)
        }
        val original = File(name)
        val extension = original.extension.takeIf { it.isNotEmpty() }?.let { ".$it" }.orEmpty()
        var candidate = name
        var suffix = 1
        while (candidate in occupied || File(directory, candidate).exists()) {
            candidate = "${original.nameWithoutExtension} (${suffix++})$extension"
        }
        return candidate
    }
}
