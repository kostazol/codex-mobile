package dev.codex.mobile

import android.annotation.SuppressLint
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import androidx.annotation.StringRes
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import java.io.OutputStream
import java.util.UUID
import java.util.concurrent.atomic.AtomicLong

internal const val MESSAGE_DOWNLOAD_CHANNEL = "message-downloads"

/** Count completed writes on the transfer thread and render progress on the UI thread. */
internal class MessageDownloadNotification(private val context: Context, private val metadata: AttachmentDownloadMetadata) {
    private val tag = UUID.randomUUID().toString()
    private val written = AtomicLong()
    private var lastPostedBytes = -1L

    fun track(destination: OutputStream): OutputStream = object : OutputStream() {
        override fun write(value: Int) {
            destination.write(value)
            written.incrementAndGet()
        }

        override fun write(buffer: ByteArray, offset: Int, length: Int) {
            destination.write(buffer, offset, length)
            written.addAndGet(length.toLong())
        }

        override fun flush() = destination.flush()
        override fun close() = destination.close()
    }

    fun start() {
        runCatching {
            context.getSystemService(NotificationManager::class.java).createNotificationChannel(
                NotificationChannel(MESSAGE_DOWNLOAD_CHANNEL, context.getString(R.string.file_download_channel), NotificationManager.IMPORTANCE_LOW)
            )
        }
        updateProgress()
    }

    fun updateProgress() {
        val bytes = written.get()
        if (bytes == lastPostedBytes) return
        val hasSize = metadata.sizeBytes > 0
        // The destination still has to close successfully after the last write.
        val percent = if (hasSize) (bytes.toDouble() / metadata.sizeBytes * 100).toInt().coerceIn(0, 99) else 0
        val title = if (hasSize) context.getString(R.string.file_download_progress, percent)
            else context.getString(R.string.file_download_saving)
        post(base(title, android.R.drawable.stat_sys_download)
            .setOngoing(true).setProgress(100, percent, !hasSize).setTimeoutAfter(120_000L))
        lastPostedBytes = bytes
    }

    fun finish(@StringRes status: Int) {
        val icon = if (status == R.string.file_download_saved) android.R.drawable.stat_sys_download_done
            else android.R.drawable.stat_notify_error
        post(base(context.getString(status), icon))
    }

    private fun base(title: String, icon: Int) = NotificationCompat.Builder(context, MESSAGE_DOWNLOAD_CHANNEL)
        .setContentTitle(title)
        .setContentText(metadata.name)
        .setSmallIcon(icon)
        .setOnlyAlertOnce(true)
        .setSilent(true)
        .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)

    @SuppressLint("MissingPermission") // A permission change during notify must not fail the save.
    private fun post(notice: NotificationCompat.Builder) {
        runCatching {
            val manager = NotificationManagerCompat.from(context)
            if (manager.areNotificationsEnabled()) manager.notify(tag, 1, notice.build())
        }
    }
}
