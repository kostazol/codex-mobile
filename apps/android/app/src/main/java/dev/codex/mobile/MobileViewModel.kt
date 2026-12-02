package dev.codex.mobile

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch

internal interface ControllerDependencies {
    fun create(scope: CoroutineScope): MobileController
    suspend fun prepare()
}

/** Callbacks run on the state owner's thread; closing retires this subscription only. */
internal fun interface NetworkAvailability {
    fun observe(available: () -> Unit): AutoCloseable
}

/** Contains no Android context, platform construction or system-service lookup. */
class MobileViewModel internal constructor(dependencies: ControllerDependencies, network: NetworkAvailability) : ViewModel() {
    val controller = dependencies.create(viewModelScope)
    val state = controller.state
    private var cleared = false
    private val connection = network.observe { if (!cleared) controller.networkAvailable() }

    init {
        viewModelScope.launch {
            try {
                dependencies.prepare()
            } catch (failure: CancellationException) {
                throw failure
            } catch (_: Exception) {
                // Preserve deferred capture recovery if optional cache cleanup fails.
            }
        }
    }

    override fun onCleared() {
        cleared = true
        try {
            connection.close()
        } finally {
            controller.cancelRecordedDictation()
            super.onCleared()
        }
    }
}
