package dev.codex.mobile

/** Default destination and composer choice are scoped to a specific saved pairing. */
internal class NewChatPreferences(
    private val sessions: SessionRepository,
    private val persistence: PrivateStateRepository,
    private val now: () -> Long,
    private val scheduleSave: () -> Unit,
) {
    private var saved by persistence::value

    fun destination(origin: String?, projectFilter: String?, sourceChat: Chat?, projectName: String?,
        selectedChat: Chat?): NewChatDestination? {
        val remembered = saved.lastMobileDestinations.values.sortedByDescending { it.sentAt }.firstNotNullOfOrNull {
            saved.lastMobileDestination(it.destination.origin)
        }
        val targetOrigin = origin ?: remembered?.origin ?: saved.serverUrl.takeIf { saved.session != null }
            ?: saved.serverOrigins().singleOrNull() ?: return null
        val pairing = saved.newChatDestination(targetOrigin) ?: return null
        return when {
            sourceChat != null -> draftDestinationForChat(pairing, sourceChat, useSource = true)
            projectFilter != null -> pairing.withProject(projectFilter, projectName ?:
                saved.newChatProfile(targetOrigin)?.projects?.projects?.find { it.id == projectFilter }?.name)
            else -> saved.lastMobileDestination(targetOrigin) ?: if (origin == null && targetOrigin == saved.serverUrl)
                selectedChat?.let { draftDestinationForChat(pairing, it) } ?: pairing else pairing
        }
    }

    private fun draftDestinationForChat(pairing: NewChatDestination, chat: Chat, useSource: Boolean = false): NewChatDestination {
        val filter = chat.projectId ?: PROJECTLESS_FILTER.takeIf { chat.project == null && chat.projectMembershipKnown }
        return pairing.withProject(filter, chat.project, chat.id.takeIf { filter != null && useSource })
    }

    fun rememberMobileSendDestination(chat: Chat?) {
        val pairing = saved.newChatDestination(saved.serverUrl) ?: return
        val target = chat?.let { draftDestinationForChat(pairing, it) } ?: pairing
        saved = saved.recordMobileDestination(LastMobileDestination(target, now()))
        scheduleSave()
    }

    internal fun newChatDefault(origin: String): NewChatModelChoice? = saved.newChatDefaultChoice(origin)

    internal suspend fun newChatDefaultOptions(origin: String): NewChatDefaultOptions {
        val target = saved.newChatDestination(origin)
            ?: throw ApiFailure(503, "Choose a paired PC.")
        val source = sessions.captureServer(origin)
        val models = source.authorized { token ->
            newComposer(token).models.filter(ComposerModel::supportsDraftEffort).distinctBy(ComposerModel::id)
        }
        if (saved.newChatProfile(origin)?.let(target::matches) != true)
            throw ApiFailure(409, "The selected PC pairing changed.")
        return NewChatDefaultOptions(target, models)
    }

    internal fun setNewChatDefault(options: NewChatDefaultOptions, choice: NewChatModelChoice?): Boolean {
        val target = options.target
        val profile = saved.newChatProfile(target.origin)?.takeIf(target::matches) ?: return false
        if (choice != null && !ComposerOptions(models = options.models).supportsDraftChoice(choice)) return false
        val updated = choice?.let { NewChatDefault(target, it) }
        if (profile.newChatDefault == updated) return true
        saved = if (saved.serverUrl == target.origin && saved.session != null) saved.copy(newChatDefault = updated)
        else saved.copy(inactiveServers = saved.inactiveServers.map {
            if (target.matches(it)) it.copy(newChatDefault = updated) else it
        })
        scheduleSave()
        return true
    }
}
