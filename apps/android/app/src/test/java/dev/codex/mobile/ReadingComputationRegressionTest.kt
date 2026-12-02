package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import kotlin.coroutines.CoroutineContext
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private class ReadingDispatcher(private val delegate: CoroutineDispatcher? = null) : CoroutineDispatcher() {
    val dispatches = AtomicInteger()
    private val held = ArrayDeque<Runnable>()
    override fun isDispatchNeeded(context: CoroutineContext) = true
    override fun dispatch(context: CoroutineContext, block: Runnable) {
        dispatches.incrementAndGet()
        if (delegate == null) held.addLast(block) else delegate.dispatch(context, block)
    }
    fun release() { while (held.isNotEmpty()) held.removeFirst().run() }
}

/** The baseline fallback keeps the regression executable before dispatcher injection exists. */
private fun readingHttp(origin: String, computation: CoroutineDispatcher): HttpApi {
    val injected = HttpApi::class.java.constructors.firstOrNull {
        it.parameterTypes.contentEquals(arrayOf(String::class.java, CoroutineDispatcher::class.java, CoroutineDispatcher::class.java))
    }
    return injected?.newInstance(origin, Dispatchers.IO, computation) as? HttpApi ?: HttpApi(origin, Dispatchers.IO)
}

private fun readingTimeline(scope: CoroutineScope, computation: CoroutineDispatcher, context: () -> TimelineContext): TimelineCoordinator {
    val sessions = object : AuthorizedSession {
        override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T = error("Outline admission must not read the network")
    }
    val storage = object : TimelineStorage {
        override fun latestTimeline(threadId: String?): TimelineSnapshot? = null
        override fun rememberTimeline(threadId: String, page: TimelinePage) = error("Outline admission must not persist a body")
    }
    val now = { 1L }
    val persist: suspend () -> Unit = { error("Outline admission must not persist") }
    val revoked: suspend (String?) -> Unit = { error("Outline admission must not revoke") }
    val changed: (TimelineState) -> Unit = {}
    val injected = TimelineCoordinator::class.java.declaredConstructors.firstOrNull {
        it.parameterTypes.size == 9 && it.parameterTypes.last() == CoroutineDispatcher::class.java
    }
    return injected?.newInstance(sessions, storage, scope, now, context, persist, revoked, changed, computation) as? TimelineCoordinator
        ?: TimelineCoordinator(sessions, storage, scope, now, context, persist, revoked, changed)
}

@OptIn(ExperimentalCoroutinesApi::class)
class ReadingComputationRegressionTest {
    private val completeText = "Full source \uD83D\uDE42 Русский текст\n".repeat(32000) + "EXACT_END"
    private fun outline() = TimelinePage(1, "chat", "turn", listOf(
        TimelineEvent("answer", "message", message = Message("answer", "assistant", completeText))
    ), revision = "large", observedAt = 1, grouped = true)
    private fun history() = HistoryPage(1, "chat", listOf(Turn("turn", "completed", messages = emptyList(), outline = outline())), revision = "large", observedAt = 1)
    private fun reading() = TimelineContext("chat", history(), null, HistoryPosition(), Capabilities(timeline = true), true)

    @Test fun largeHistoryTimelineAndGroupDecodeAndValidateOnInjectedComputation() = runBlocking<Unit> {
        val groupId = "a".repeat(64)
        val page = outline()
        val responses = listOf(WireJson.encodeToString(history()), WireJson.encodeToString(page),
            WireJson.encodeToString(page.copy(groupId = groupId)), WireJson.encodeToString(page.copy(threadId = "other")))
        assertTrue(responses.first().toByteArray().size > 1024 * 1024)
        val server = ServerSocket(0, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 10000 }
        val executor = Executors.newSingleThreadExecutor()
        val fixture = executor.submit {
            responses.forEach { payload ->
                server.accept().use { socket ->
                    socket.soTimeout = 10000
                    val headers = ByteArrayOutputStream()
                    val input = socket.getInputStream()
                    while (!headers.toString("US-ASCII").endsWith("\r\n\r\n")) {
                        val next = input.read(); require(next >= 0 && headers.size() < 8192); headers.write(next)
                    }
                    val bytes = payload.toByteArray(Charsets.UTF_8)
                    socket.getOutputStream().apply {
                        write("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: ${bytes.size}\r\n\r\n".toByteArray())
                        write(bytes); flush()
                    }
                }
            }
        }
        val computation = ReadingDispatcher(Dispatchers.Default)
        val api = readingHttp("http://127.0.0.1:${server.localPort}", computation)
        try {
            val history = api.history("synthetic", "chat").body!!
            assertEquals(completeText, history.turns.single().outline!!.events.single().message!!.text)
            val afterHistory = computation.dispatches.get()
            val timeline = api.timeline("synthetic", "chat", "turn").body!!
            assertEquals(completeText, timeline.events.single().message!!.text)
            val afterTimeline = computation.dispatches.get()
            val group = api.historyGroup("synthetic", "chat", "turn", groupId).body!!
            assertEquals(completeText, group.events.single().message!!.text)
            val afterGroup = computation.dispatches.get()
            val invalid = runCatching { api.timeline("synthetic", "chat", "turn") }.exceptionOrNull()
            assertTrue("Source validation must still reject another conversation", invalid is IllegalArgumentException)
            fixture.get(10, TimeUnit.SECONDS)
            assertTrue("Large history decoding/validation must leave the caller dispatcher", afterHistory > 0)
            assertTrue("Large event decoding/validation must use the injected dispatcher", afterTimeline > afterHistory)
            assertTrue("Large group decoding/validation must use the injected dispatcher", afterGroup > afterTimeline)
        } finally { server.close(); executor.shutdownNow() }
    }

    @Test fun largeOutlineAdmissionAndWindowSizingUseInjectedComputation() = runTest {
        val computation = ReadingDispatcher(StandardTestDispatcher(testScheduler))
        val reading = reading()
        val timeline = readingTimeline(backgroundScope, computation) { reading }
        try {
            timeline.installHistoryOutlines(reading.history!!)
            assertEquals(completeText, timeline.state.value.timelines.getValue("turn").page!!.events.single().message!!.text)
            assertEquals(WireJson.encodeToString(outline()).toByteArray(Charsets.UTF_8).size, timeline.windowBytes())
            assertTrue("Large outline validation and byte admission must leave the caller dispatcher", computation.dispatches.get() > 0)
        } finally { timeline.stop() }
    }

    @Test fun retiredOutlineComputationCannotPublishIntoTheReplacementReadingOwner() = runTest {
        val computation = ReadingDispatcher()
        var reading = reading()
        val timeline = readingTimeline(backgroundScope, computation) { reading }
        val pending = backgroundScope.launch { timeline.installHistoryOutlines(reading.history!!) }
        try {
            runCurrent()
            assertTrue("Outline processing must suspend on the injected computation dispatcher", computation.dispatches.get() > 0)
            assertTrue("No window may publish before computation completes", timeline.state.value.timelines.isEmpty())
            reading = reading.copy(threadId = "replacement", history = null)
            timeline.clear()
            computation.release(); runCurrent()
            assertTrue("A retired computation must not restore the former chat", timeline.state.value.timelines.isEmpty())
            assertTrue(timeline.state.value.historyGroups.isEmpty())
        } finally { pending.cancel(); computation.release(); timeline.stop(); runCurrent() }
    }

    @Test fun simultaneousOutlineAdmissionsRecomputeWithoutLosingAnotherCurrentWindow() = runTest {
        val computation = ReadingDispatcher()
        val first = history()
        val secondOutline = outline().copy(turnId = "second-turn", events = emptyList(), revision = "second")
        val second = first.copy(turns = listOf(Turn("second-turn", "completed", messages = emptyList(), outline = secondOutline)))
        val reading = reading().copy(history = first.copy(turns = first.turns + second.turns))
        val timeline = readingTimeline(backgroundScope, computation) { reading }
        val one = backgroundScope.launch { timeline.installHistoryOutlines(first) }
        val two = backgroundScope.launch { timeline.installHistoryOutlines(second) }
        try {
            runCurrent()
            assertEquals(2, computation.dispatches.get())
            computation.release(); runCurrent()
            assertTrue("A changed aggregate must trigger computation against the new window set", computation.dispatches.get() >= 3)
            computation.release(); runCurrent()
            assertTrue(one.isCompleted); assertTrue(two.isCompleted)
            assertEquals(setOf("turn", "second-turn"), timeline.state.value.timelines.keys)
            assertEquals(completeText, timeline.state.value.timelines.getValue("turn").page!!.events.single().message!!.text)
        } finally { one.cancel(); two.cancel(); computation.release(); timeline.stop(); runCurrent() }
    }
}
