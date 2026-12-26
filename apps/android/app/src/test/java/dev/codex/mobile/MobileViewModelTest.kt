package dev.codex.mobile

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.ViewModelStore
import java.io.IOException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Test

private class ViewModelDependencies(private val disk: PrivateStore) : ControllerDependencies {
    var creations = 0
    var preparations = 0
    var identityReads = 0
    var prepare: suspend () -> Unit = {}
    override fun create(scope: CoroutineScope): MobileController {
        creations++
        return MobileController({ object : WriteBoundaryApi(writeSession("vm")) {
            override suspend fun identity(token: String): Identity {
                identityReads++
                return super.identity(token)
            }
        } }, disk, scope)
    }
    override suspend fun prepare() { preparations++; prepare.invoke() }
}

private class ViewModelNetwork : NetworkAvailability {
    data class Subscription(val available: () -> Unit, var closes: Int = 0)
    val subscriptions = mutableListOf<Subscription>()
    override fun observe(available: () -> Unit): AutoCloseable {
        val subscription = Subscription(available); subscriptions += subscription
        return AutoCloseable { subscription.closes++ }
    }
}

private fun model(store: ViewModelStore, dependencies: ControllerDependencies, network: NetworkAvailability): MobileViewModel =
    ViewModelProvider(store, object : ViewModelProvider.Factory {
        override fun <T : ViewModel> create(modelClass: Class<T>): T {
            require(modelClass == MobileViewModel::class.java)
            @Suppress("UNCHECKED_CAST")
            return MobileViewModel(dependencies, network) as T
        }
    })[MobileViewModel::class.java]

@OptIn(ExperimentalCoroutinesApi::class)
class MobileViewModelTest {
    @Test fun viewModelRetainsItsControllerAndIgnoresNetworkCallbacksAfterClear() = runTest {
        Dispatchers.setMain(StandardTestDispatcher(testScheduler))
        val store = ViewModelStore(); val network = ViewModelNetwork()
        val dependencies = ViewModelDependencies(WriteBoundaryStore(SavedState(serverUrl = "https://vm.example.invalid", session = writeSession("vm"), selectedId = "shared-chat")))
        try {
            val first = model(store, dependencies, network)
            assertSame(first, model(store, dependencies, network)); runCurrent()
            assertEquals(1, dependencies.creations); assertEquals(1, dependencies.preparations)
            assertSame(first.controller.state, first.state); assertTrue(first.state.value.ready)
            first.controller.foreground(); runCurrent(); first.controller.openSessionStatus(); runCurrent()
            assertTrue(first.state.value.sessionStatusVisible)
            val subscription = network.subscriptions.single()
            val before = dependencies.identityReads
            subscription.available(); runCurrent()
            assertEquals(before + 1, dependencies.identityReads)
            assertTrue("A new network keeps the current status panel open", first.state.value.sessionStatusVisible)
            store.clear(); store.clear(); assertEquals(1, subscription.closes)
            val cleared = first.state.value
            subscription.available(); runCurrent()
            assertSame(cleared, first.state.value)
            assertEquals(before + 1, dependencies.identityReads)
            assertTrue("An already queued old callback cannot mutate cleared UI state", first.state.value.sessionStatusVisible)
        } finally { store.clear(); runCurrent(); Dispatchers.resetMain() }
    }

    @Test fun clearingAnOldViewModelCancelsItsLateRestoreWithoutRetiringTheNextSubscription() = runTest {
        Dispatchers.setMain(StandardTestDispatcher(testScheduler))
        val oldStore = ViewModelStore(); val freshStore = ViewModelStore(); val network = ViewModelNetwork()
        val release = CompletableDeferred<Unit>(); val entered = CompletableDeferred<Job>()
        val disk = object : PrivateStore {
            override suspend fun load(): SavedState {
                entered.complete(currentCoroutineContext()[Job]!!)
                return withContext(NonCancellable) { release.await(); SavedState(theme = "light", session = writeSession("old")) }
            }
            override suspend fun save(value: SavedState) { error("This read must never save") }
        }
        try {
            val old = model(oldStore, ViewModelDependencies(disk), network); runCurrent()
            val actualOldJob = entered.await(); assertFalse(old.state.value.ready)
            oldStore.clear(); assertEquals(1, network.subscriptions[0].closes); assertFalse(actualOldJob.isCompleted)
            val fresh = model(freshStore, ViewModelDependencies(WriteBoundaryStore(SavedState(theme = "light", session = writeSession("fresh")))), network)
            runCurrent(); assertEquals("fresh-server", fresh.state.value.session?.serverId)
            release.complete(Unit); runCurrent(); assertTrue(actualOldJob.isCompleted)
            assertFalse(old.state.value.ready); assertNull(old.state.value.session)
            assertEquals("fresh-server", fresh.state.value.session?.serverId); assertEquals("light", fresh.state.value.theme)
            assertEquals(0, network.subscriptions[1].closes)
            freshStore.clear(); assertEquals(1, network.subscriptions[1].closes)
        } finally { release.complete(Unit); oldStore.clear(); freshStore.clear(); runCurrent(); Dispatchers.resetMain() }
    }

    @Test fun optionalPreparationFailureKeepsPrivateRestoreAndNetworkObservationAvailable() = runTest {
        Dispatchers.setMain(StandardTestDispatcher(testScheduler))
        val store = ViewModelStore(); val network = ViewModelNetwork()
        val dependencies = ViewModelDependencies(WriteBoundaryStore(SavedState(theme = "light"))).apply { prepare = { throw IOException("Synthetic cache refusal") } }
        try {
            val vm = model(store, dependencies, network); runCurrent()
            assertTrue(vm.state.value.ready); assertEquals("light", vm.state.value.theme)
            assertEquals(1, dependencies.preparations); assertEquals(0, network.subscriptions.single().closes)
        } finally { store.clear(); runCurrent(); Dispatchers.resetMain() }
    }
}
