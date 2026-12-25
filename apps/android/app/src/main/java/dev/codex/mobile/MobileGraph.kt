package dev.codex.mobile

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.os.Handler
import android.os.Looper
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext

/** Application-scoped platform construction; controller jobs retain ViewModel scope. */
internal class MobileGraph(context: Context, val execution: MobileExecution = MobileExecution()) : ControllerDependencies {
    private val app = context.applicationContext
    private val sessionOwner = MobileSessionOwner({ origin -> HttpApi(origin, execution.io, execution.computation) },
        EncryptedStore(app, execution.io), System::currentTimeMillis, execution.computation,
        activeConnectionChanged = { PushRuntime.connectionsChanged(app) },
        pairingRemoved = { removed -> removed.pushUiBinding()?.let { PushRuntime.forget(app, it) } })
    private val availability: NetworkAvailability = AndroidNetworkAvailability(app)
    private val dictationProviderStore = DictationProviderStore(app, execution.io)
    private val dictationProviderClient = DictationProviderClient()
    val viewModelFactory: ViewModelProvider.Factory = object : ViewModelProvider.Factory {
        override fun <T : ViewModel> create(modelClass: Class<T>): T {
            require(modelClass == MobileViewModel::class.java)
            @Suppress("UNCHECKED_CAST")
            return MobileViewModel(this@MobileGraph, availability) as T
        }
    }

    override fun create(scope: CoroutineScope) = MobileController(scope, execution.computation,
        { AndroidPcmCapture(app, execution.io) }, System::currentTimeMillis, sessionOwner,
        startRecordingService = { finish -> DictationRecordingService.start(app, finish, finish) },
        dictationProviderStore = dictationProviderStore, dictationProviderClient = dictationProviderClient,
        newChatFiles = NewChatFiles(java.io.File(app.noBackupFilesDir, "new-chat-files"), execution.io),
        draftAttachmentPreviews = DraftAttachmentPreviews(java.io.File(app.cacheDir, "draft-attachment-previews"), execution.io),
        conversationNotifications = ConversationNotificationActions(
            historyViewed = { binding, epoch, page -> PushRuntime.historyViewed(app, binding, epoch, page) },
            questionsObserved = { binding, epoch, page -> PushRuntime.questionsObserved(app, binding, epoch, page) },
            questionAnswered = { binding, epoch, id, question, turn -> PushRuntime.questionAnswered(app, binding, epoch, id, question, turn) },
            messageAccepted = { binding, epoch, id, completed -> PushRuntime.messageAccepted(app, binding, epoch, id, completed) },
        ))

    suspend fun <T> authorizedPush(expected: PushRecord, current: (PushRecord) -> Boolean,
        block: suspend HttpApi.(String) -> T): T = withContext(Dispatchers.Main.immediate) {
        suspend fun verify(stored: StoredSession) {
            val session = stored.session
            if (stored.origin != expected.serverUrl || session == null || session.serverId != expected.serverId ||
                session.deviceId != expected.deviceId) throw PushAuthorityChanged()
            if (!withContext(execution.io) { current(PushStore.read(app, expected.profileId)) }) throw PushAuthorityChanged()
        }
        try {
            sessionOwner.restore()
            sessionOwner.sessions.authorizedPushOn(expected.serverUrl, ::verify) { token -> (this as HttpApi).block(token) }
        } catch (error: CancellationException) {
            currentCoroutineContext().ensureActive()
            throw PushAuthorityChanged()
        }
    }

    suspend fun pushClientConfiguration(binding: PushUiBinding): PushFirebaseConfig? {
        val target = PushRecord(serverUrl = binding.serverUrl, serverId = binding.serverId, deviceId = binding.deviceId)
        return authorizedPush(target, { it == PushRecord() || it.matchesBinding(binding) }) { pushClientConfiguration(it) }
    }

    override suspend fun prepare() {
        withContext(execution.io) { DictationFiles.prepare(app.cacheDir) }
    }
}

private class AndroidNetworkAvailability(context: Context) : NetworkAvailability {
    private val connectivity = context.getSystemService(ConnectivityManager::class.java)
    override fun observe(available: () -> Unit): AutoCloseable {
        val active = AtomicBoolean(true)
        val callback = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) { if (active.get()) available() }
        }
        connectivity.registerDefaultNetworkCallback(callback, Handler(Looper.getMainLooper()))
        return AutoCloseable { if (active.compareAndSet(true, false)) connectivity.unregisterNetworkCallback(callback) }
    }
}
