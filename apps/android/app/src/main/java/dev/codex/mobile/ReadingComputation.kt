package dev.codex.mobile

import java.lang.ref.WeakReference
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext

/** Pure reading work; weak size entries cannot retain disposable reading windows. */
internal class ReadingComputation(private val dispatcher: CoroutineDispatcher) {
    private data class Size(val page: WeakReference<Any>, val bytes: Int)
    private val sizes = ArrayDeque<Size>()

    suspend fun <T> calculate(block: ReadingComputation.() -> T): T = withContext(dispatcher) {
        ensureActive()
        block(this@ReadingComputation).also { ensureActive() }
    }

    fun bytes(page: TimelinePage): Int = measured(page) { WireJson.encodeToString(page) }
    fun bytes(page: HistoryPage): Int = measured(page) { WireJson.encodeToString(page) }

    private fun measured(page: Any, encode: () -> String): Int {
        synchronized(sizes) { sizes.firstOrNull { it.page.get() === page }?.let { return it.bytes } }
        val bytes = encode().toByteArray(Charsets.UTF_8).size
        synchronized(sizes) {
            sizes.removeAll { it.page.get() == null }
            if (sizes.size >= 64) sizes.removeFirst()
            sizes.addLast(Size(WeakReference(page), bytes))
        }
        return bytes
    }
}
