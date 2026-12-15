package dev.codex.mobile

import kotlinx.serialization.Serializable

@Serializable
data class NewChatDestination(
    val origin: String, val serverId: String, val accountEpoch: String, val deviceId: String,
    val projectFilter: String? = null, val projectName: String? = null, val sourceThreadId: String? = null,
) {
    internal fun matches(profile: SavedState) = profile.serverUrl == origin && profile.session?.let {
        it.serverId == serverId && it.accountEpoch == accountEpoch && it.deviceId == deviceId
    } == true

    internal fun request(operationId: String) = CreateThreadRequest(
        operationId,
        projectId = checkNotNull(projectFilter).takeUnless { it == PROJECTLESS_FILTER },
        fromThreadId = sourceThreadId,
        projectless = projectFilter == PROJECTLESS_FILTER,
    )
}

@Serializable
data class NewChatLocalFile(val id: String, val name: String, val mimeType: String, val size: Long)

@Serializable
data class NewChatDraft(
    val id: String, val destination: NewChatDestination, val updatedAt: Long,
    val text: String = "", val files: List<NewChatLocalFile> = emptyList(),
    val selection: ComposerSelection = ComposerSelection(),
    val creation: CreateThreadRequest? = null, val thread: Chat? = null, val message: MessageRequest? = null,
    val uploads: Map<String, Attachment> = emptyMap(),
    val uploadOperations: Map<String, String> = emptyMap(),
) {
    val hasContent get() = text.isNotBlank() || files.isNotEmpty() || creation != null || thread != null || message != null
    val hasPayload get() = text.isNotBlank() || files.isNotEmpty()
    val destinationLocked get() = creation != null || thread != null || message != null
}

@Serializable
data class LastMobileDestination(val destination: NewChatDestination, val sentAt: Long)

internal data class NewChatDraftState(
    val drafts: Map<String, NewChatDraft> = emptyMap(), val activeId: String? = null,
    val options: ComposerOptions? = null, val optionsBusy: Boolean = false, val busy: Boolean = false,
    val error: String? = null, val recording: RecordedDictationState? = null,
) {
    val active get() = drafts[activeId]
}

internal fun SavedState.newChatProfile(origin: String): SavedState? =
    takeIf { serverUrl == origin && session != null } ?: inactiveServers.find { it.serverUrl == origin && it.session != null }

internal fun SavedState.newChatDestination(origin: String): NewChatDestination? {
    val pairing = newChatProfile(origin)?.session ?: return null
    return NewChatDestination(origin, pairing.serverId, pairing.accountEpoch, pairing.deviceId)
}

internal fun SavedState.lastMobileDestination(origin: String): NewChatDestination? =
    lastMobileDestinations[origin]?.destination?.takeIf { target -> newChatProfile(origin)?.let(target::matches) == true }

internal fun NewChatDestination.withProject(filter: String?, name: String?, threadId: String? = null) =
    copy(projectFilter = filter, projectName = name.takeUnless { filter == PROJECTLESS_FILTER }, sourceThreadId = threadId)
