package dev.codex.mobile

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.Uri
import android.os.Build
import android.os.IBinder
import androidx.annotation.MainThread
import androidx.core.app.NotificationCompat
import java.util.UUID
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.withTimeoutOrNull

/** Gives an explicitly started capture microphone access while the activity is in the background. */
class DictationRecordingService : Service() {
    private var recording: Recording? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            START -> if (recording == null) promote(startId)
            STOP -> {
                val current = recording
                if (current == null) stopSelfResult(startId)
                else if (intent.data == current.stopUri) current.onStop()
            }
            else -> if (recording == null) stopSelfResult(startId)
        }
        return START_NOT_STICKY
    }

    private fun promote(startId: Int) {
        val request = active
        // Even a cancelled start must acknowledge Android's foreground promotion request.
        val promoted = try {
            val notice = notification(request?.stopUri)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                startForeground(NOTIFICATION_ID, notice, ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE)
            } else {
                startForeground(NOTIFICATION_ID, notice)
            }
            true
        } catch (_: RuntimeException) {
            false
        }
        if (promoted && request != null) {
            recording = request
            request.service = this
        } else {
            if (promoted) stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelfResult(startId)
        }
        request?.promoted?.complete(promoted)
    }

    private fun notification(stopUri: Uri?): Notification {
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CHANNEL_ID, getString(R.string.dictation_notification_channel), NotificationManager.IMPORTANCE_LOW)
        )
        val open = Intent(this, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
        val notice = NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_dictation_notification)
            .setContentTitle(getString(R.string.dictation_notification_recording))
            .setContentIntent(PendingIntent.getActivity(this, NOTIFICATION_ID, open, PendingIntent.FLAG_IMMUTABLE))
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setUsesChronometer(true)
            .setOngoing(true)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
        if (stopUri != null) {
            val stop = Intent(this, DictationRecordingService::class.java).setAction(STOP).setData(stopUri)
            notice.addAction(0, getString(R.string.dictation_notification_stop),
                PendingIntent.getService(this, NOTIFICATION_ID, stop, PendingIntent.FLAG_IMMUTABLE))
        }
        return notice.build()
    }

    private fun release(request: Recording) {
        if (recording !== request) return
        recording = null
        request.service = null
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    override fun onDestroy() {
        val interrupted = recording
        recording = null
        interrupted?.service = null
        super.onDestroy()
        if (interrupted != null && active === interrupted) interrupted.onInterrupted()
    }

    private class Recording(val onStop: () -> Unit, val onInterrupted: () -> Unit) : AutoCloseable {
        val stopUri: Uri = Uri.parse("codex-mobile://dictation/${UUID.randomUUID()}")
        val promoted = CompletableDeferred<Boolean>()
        var service: DictationRecordingService? = null

        override fun close() {
            if (active !== this) return
            active = null
            service?.release(this)
        }
    }

    companion object {
        internal const val CHANNEL_ID = "dictation-recording"
        private const val NOTIFICATION_ID = 27001
        private const val START = "dev.codex.mobile.dictation.START"
        private const val STOP = "dev.codex.mobile.dictation.STOP"

        // Service callbacks, acquisition and lease release run on Android's main thread.
        private var active: Recording? = null

        @MainThread
        internal suspend fun start(context: Context, onStop: () -> Unit, onInterrupted: () -> Unit): AutoCloseable {
            dictationCaptureCheck(active == null, DictationProblemKind.MicrophoneUnavailable) {
                "A dictation recording is already using the microphone."
            }
            val request = Recording(onStop, onInterrupted)
            active = request
            var acquired = false
            try {
                val app = context.applicationContext
                val intent = Intent(app, DictationRecordingService::class.java).setAction(START)
                val requested = try {
                    app.startForegroundService(intent) != null
                } catch (_: RuntimeException) {
                    false
                }
                val ready = requested && withTimeoutOrNull(5_000) { request.promoted.await() } == true
                dictationCaptureCheck(ready, DictationProblemKind.MicrophoneStart) {
                    "Android could not start recording. Open Codex Mobile and try again."
                }
                acquired = true
                return request
            } finally {
                if (!acquired) request.close()
            }
        }
    }
}
