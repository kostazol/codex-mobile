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
    val effortChosen: Boolean = false,
    val submittedAt: Long? = null,
) {
    val hasContent get() = text.isNotBlank() || files.isNotEmpty() || creation != null || thread != null || message != null
    val hasPayload get() = text.isNotBlank() || files.isNotEmpty()
    val destinationLocked get() = creation != null || thread != null || message != null
    val hasSubmission get() = submittedAt != null || destinationLocked
    internal val previewTitle get() = text.lineSequence().firstOrNull { it.isNotBlank() }?.trim()?.take(160)
        ?: files.firstOrNull()?.name?.take(160).orEmpty()
    internal val modelChoice: NewChatModelChoice?
        get() {
            val model = selection.model?.takeIf { it.isNotBlank() } ?: return null
            val effort = selection.effort?.takeIf { effortChosen && it.isNotBlank() } ?: return null
            return NewChatModelChoice(model, effort)
        }

    internal fun withModelChoice(choice: NewChatModelChoice?) =
        copy(selection = selection.copy(model = choice?.model, effort = choice?.effort), effortChosen = choice != null)
}

@Serializable
data class NewChatModelChoice(val model: String, val effort: String)

// A late creation receipt must not replace a choice already made in the child.
internal fun SavedState.rememberCreatedChatChoice(id: String, choice: NewChatModelChoice?, pending: Boolean = false): SavedState {
    if (choice == null) return this
    val current = composerSelections[id] ?: ComposerSelection()
    if (current.model != null || current.effort != null) return this
    val selected = current.copy(model = choice.model, effort = choice.effort, pendingModelChoice = pending)
    return copy(composerSelections = composerSelections + (id to selected))
}

@Serializable
data class NewChatDefault(val target: NewChatDestination, val choice: NewChatModelChoice)

internal data class NewChatDefaultOptions(val target: NewChatDestination, val models: List<ComposerModel>)

@Serializable
data class LastMobileDestination(
    val destination: NewChatDestination, val sentAt: Long, val modelChoice: NewChatModelChoice? = null,
    val modelChoiceProject: String? = null,
)

/** A confirmed first send stays reachable until the source catalog includes its thread. */
@Serializable
data class NewChatShortcut(val destination: NewChatDestination, val chat: Chat)

internal data class NewChatDraftState(
    val drafts: Map<String, NewChatDraft> = emptyMap(), val activeId: String? = null,
    val options: ComposerOptions? = null, val optionsBusy: Boolean = false, val editorBusy: Boolean = false,
    val editorError: String? = null, val recording: RecordedDictationState? = null,
    // Only the active editor holds an edit that cannot fit in the private store.
    val unsavedText: String? = null,
    val submittingIds: Set<String> = emptySet(),
    val submissionErrors: Map<String, String> = emptyMap(),
    val shortcuts: Map<String, NewChatShortcut> = emptyMap(),
) {
    val active get() = drafts[activeId]
    val editorText get() = unsavedText ?: active?.text.orEmpty()
    val submitting get() = activeId?.let { it in submittingIds } == true
    val busy get() = editorBusy || submitting
    val error get() = editorError ?: submissionErrors[activeId]
}

private fun NewChatDestination.matchesFeed(origin: String?, project: String?) =
    (origin == null || this.origin == origin) && (project == null || projectFilter == project)

internal fun NewChatDraftState.matchingDrafts(origin: String?, project: String?, query: String,
    serverNames: Map<String, String>): List<NewChatDraft> = drafts.values.filter { draft ->
    val target = draft.destination
    val label = serverNames[target.origin] ?: target.origin
    draft.hasContent && target.matchesFeed(origin, project) && (query.isBlank() ||
        listOf(draft.text, draft.thread?.title.orEmpty(), target.projectName.orEmpty(), label, draft.files.joinToString { it.name })
            .any { it.contains(query.trim(), ignoreCase = true) })
}.sortedByDescending { it.updatedAt }

internal fun NewChatDraftState.matchingShortcuts(origin: String?, project: String?, query: String,
    serverNames: Map<String, String>, visibleSourceChats: Set<Pair<String, String>>): List<Map.Entry<String, NewChatShortcut>> =
    shortcuts.entries.filter { (_, shortcut) ->
        val target = shortcut.destination
        target.matchesFeed(origin, project) && (target.origin to shortcut.chat.id) !in visibleSourceChats &&
            (shortcut.chat.matchesCatalogQuery(query.trim()) ||
                (serverNames[target.origin] ?: target.origin).contains(query.trim(), ignoreCase = true))
    }.sortedByDescending { it.value.chat.updatedAt }

internal fun SavedState.newChatProfile(origin: String): SavedState? =
    takeIf { serverUrl == origin && session != null } ?: inactiveServers.find { it.serverUrl == origin && it.session != null }

internal fun SavedState.newChatDestination(origin: String): NewChatDestination? {
    val pairing = newChatProfile(origin)?.session ?: return null
    return NewChatDestination(origin, pairing.serverId, pairing.accountEpoch, pairing.deviceId)
}

internal fun SavedState.lastMobileDestination(origin: String): NewChatDestination? =
    lastMobileSend(origin)?.destination

internal fun SavedState.lastMobileSend(origin: String): LastMobileDestination? =
    lastMobileDestinations[origin]?.takeIf { record -> newChatProfile(origin)?.let(record.destination::matches) == true }

internal fun SavedState.newChatDefaultChoice(origin: String): NewChatModelChoice? {
    val profile = newChatProfile(origin) ?: return null
    return profile.newChatDefault?.takeIf { it.target.matches(profile) }?.choice
}

internal fun SavedState.recordMobileDestination(record: LastMobileDestination): SavedState {
    val origin = record.destination.origin
    val previous = lastMobileSend(origin)?.takeIf {
        it.modelChoiceProject != null && it.modelChoiceProject == record.destination.projectFilter
    }
    val next = if (record.modelChoice != null || previous == null) record else
        record.copy(modelChoice = previous.modelChoice, modelChoiceProject = previous.modelChoiceProject)
    return copy(lastMobileDestinations = lastMobileDestinations + (origin to next))
}

internal fun ComposerOptions.supportsDraftChoice(choice: NewChatModelChoice?): Boolean =
    choice != null && choice.model.isNotBlank() && choice.effort.isNotBlank() &&
        models.any { it.id == choice.model && choice.effort in it.efforts }

internal fun ComposerModel.supportsDraftEffort(): Boolean = id.isNotBlank() && efforts.any { it.isNotBlank() }

private val reasoningEffortOrder = listOf("none", "minimal", "low", "medium", "high", "xhigh", "max", "ultra", "persist")

/** Preserve a supported effort; otherwise prefer the highest supported level below it. */
internal fun ComposerModel.effortForModelChange(previous: String?): String? {
    if (id.isBlank()) return null
    if (!previous.isNullOrBlank() && previous in efforts) return previous
    val rank = previous?.let(reasoningEffortOrder::indexOf) ?: -1
    if (rank >= 0) {
        reasoningEffortOrder.take(rank).lastOrNull { it in efforts }?.let { return it }
        reasoningEffortOrder.drop(rank + 1).firstOrNull { it in efforts }?.let { return it }
    }
    return defaultDraftChoice()?.effort
}

internal fun ComposerModel.defaultDraftChoice(): NewChatModelChoice? {
    if (id.isBlank()) return null
    val effort = defaultEffort?.takeIf { it.isNotBlank() && it in efforts } ?: efforts.firstOrNull { it.isNotBlank() }
    return effort?.let { NewChatModelChoice(id, it) }
}

internal fun ComposerOptions.observedDraftChoice(): NewChatModelChoice? =
    completeDraftChoice(selectedModel, selectedEffort)
        ?: lastSavedDesktopSettings?.let { completeDraftChoice(it.model, it.effort) }

internal fun completeDraftChoice(model: String?, effort: String?): NewChatModelChoice? =
    if (model.isNullOrBlank() || effort.isNullOrBlank()) null else NewChatModelChoice(model, effort)

internal fun NewChatDestination.withProject(filter: String?, name: String?, threadId: String? = null) =
    copy(projectFilter = filter, projectName = name.takeUnless { filter == PROJECTLESS_FILTER }, sourceThreadId = threadId)
