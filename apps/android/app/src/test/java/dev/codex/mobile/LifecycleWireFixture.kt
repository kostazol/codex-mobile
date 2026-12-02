package dev.codex.mobile

import kotlinx.serialization.Serializable
import kotlinx.serialization.decodeFromString

@Serializable internal data class CSharpLifecycleFixture(
    val capabilities: Capabilities,
    val create: CreateThreadResult,
    val rename: CommandResult,
    val branch: CreateThreadResult
)

internal fun lifecycleWireFixture(): CSharpLifecycleFixture = requireNotNull(
    CSharpLifecycleFixture::class.java.classLoader!!.getResourceAsStream("csharp-lifecycle.json")
).bufferedReader().use { WireJson.decodeFromString(it.readText()) }
