package dev.codex.mobile

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.decodeFromString
import org.junit.Assert.*
import org.junit.Test

@Serializable private data class QueueContractCases(val schema: Int, val cases: List<QueueContractCase>)
@Serializable private data class QueueContractCase(val id: String, val page: QueuePage, val expectedEdit: Boolean)

@OptIn(ExperimentalCoroutinesApi::class)
class QueueCompatibilityTest {
    @Test fun onlyCurrentCodexQueuePagesAreAdmitted() {
        val current = WireJson.decodeFromString<QueuePage>(
            """{"schemaVersion":1,"threadId":"parent","source":"codex","items":[],"revision":"current","observedAt":1000}"""
        )
        validateQueuePage(current, "parent")
        val encoded = WireJson.encodeToString(current)
        assertFalse(encoded.contains("\"paused\""))
        assertFalse(encoded.contains("\"canPause\""))
        assertThrows(IllegalArgumentException::class.java) {
            validateQueuePage(current.copy(source = "mobile-pc"), "parent")
        }
        assertThrows(SerializationException::class.java) {
            WireJson.decodeFromString<QueuePage>("""{"schemaVersion":1,"threadId":"parent","items":[],"revision":"current","observedAt":1000}""")
        }
    }
    @Test fun adapterProducedRichQueuesKeepEditableTextAttachmentsAndIndependentDraft() = runTest {
        val resource = requireNotNull(javaClass.classLoader!!.getResourceAsStream("queue-compatibility.json")) { "Run scripts/mobile.ps1 android-test to generate actual adapter contract fixtures." }
        val cases = resource.bufferedReader().use { WireJson.decodeFromString<QueueContractCases>(it.readText()) }
        assertEquals(18, cases.cases.size)
        for (case in cases.cases) {
            assertTrue(case.id, case.expectedEdit)
            val page = case.page.copy(threadId = "parent")
            validateQueuePage(page, "parent")
            val api = SharedQueueApi().apply { this.page = page }
            api.beforeMutation = { request ->
                assertEquals(case.id, "edit", request.action)
                api.page = api.page.copy(items = api.page.items.map { it.copy(message = it.message.copy(text = request.text!!)) })
            }
            val controller = MobileController({ api }, SharedQueueStore(), backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent()
            val item = page.items.single()
            controller.beginQueueEdit(item.id); runCurrent()
            assertNotNull("${case.id}: Edit became unreachable", controller.state.value.queueEdit)
            assertEquals(item.message.text, controller.state.value.queueEdit!!.text)
            controller.queueEditText("Edited ${case.id}"); controller.saveQueueEdit(); runCurrent()
            assertEquals("Edited ${case.id}", controller.state.value.queue!!.items.single().message.text)
            assertEquals(item.previewAttachments, controller.state.value.queue!!.items.single().previewAttachments)
            assertEquals("Unrelated draft", controller.state.value.draft)
            assertNull(controller.state.value.queueEdit); assertEquals(1, api.mutations.size); assertEquals(0, api.sends)
            controller.background()
        }
    }
}
