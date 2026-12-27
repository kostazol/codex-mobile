package dev.codex.mobile

internal enum class HistorySetting { Model, Effort, Speed }
internal data class HistorySettingChange(val setting: HistorySetting, val from: String, val to: String)

private fun turnChanges(previous: Turn, current: Turn, observed: List<ChatSpeedChange>): List<HistorySettingChange> {
    val from = previous.settings ?: return emptyList()
    val to = current.settings ?: return emptyList()
    return buildList {
        if (from.model != to.model && from.model.isNotBlank() && to.model.isNotBlank())
            add(HistorySettingChange(HistorySetting.Model, from.model, to.model))
        if (from.effort != to.effort && from.effort.isNotBlank() && to.effort.isNotBlank())
            add(HistorySettingChange(HistorySetting.Effort, from.effort, to.effort))
        val before = from.serviceTier?.let(::canonicalSpeedTier)
        val after = to.serviceTier?.let(::canonicalSpeedTier)
        if (before != null && after != null && before != after && observed.lastOrNull()?.to != after)
            add(HistorySettingChange(HistorySetting.Speed, before, after))
    }
}

/** Decorate only the final visible rows. A collapsed message cannot anchor a speed change. */
internal fun historySettingsRows(turns: List<Turn>, rows: List<ConversationRow>,
    speedChanges: List<ChatSpeedChange>): List<ConversationRow> {
    if (rows.isEmpty() || (speedChanges.isEmpty() && turns.none { it.settings != null })) return rows
    val observed = speedChanges.mapNotNull { change ->
        val from = canonicalSpeedTier(change.from) ?: return@mapNotNull null
        val to = canonicalSpeedTier(change.to) ?: return@mapNotNull null
        if (from == to) null else change.copy(from = from, to = to)
    }.distinctBy { it.turnId to it.id }.groupBy { it.turnId }
    val previousByTurn = turns.zipWithNext().associate { (previous, current) -> current.id to previous }
    return buildList {
        var start = 0
        while (start < rows.size) {
            val turn = rows[start].turn
            var end = start + 1
            while (end < rows.size && rows[end].turn.id == turn.id) end++
            val previous = previousByTurn[turn.id]
            // A hidden or unloaded intervening turn breaks continuity, even if its neighbors have settings.
            if (previous != null && rows.getOrNull(start - 1)?.turn?.id == previous.id) {
                val changes = turnChanges(previous, turn, observed[previous.id].orEmpty())
                if (changes.isNotEmpty()) add(ConversationRow("turn-settings:${turn.id}", turn,
                    showCopy = false, settingsChanges = changes))
            }
            val source = rows.subList(start, end)
            val events = observed[turn.id]
            if (events == null) addAll(source) else appendSpeedChanges(source, events)
            start = end
        }
    }
}

private fun MutableList<ConversationRow>.appendSpeedChanges(source: List<ConversationRow>, changes: List<ChatSpeedChange>) {
    val messageIndices = buildMap {
        source.forEachIndexed { index, row -> row.event?.message?.let { put(it.id, index) } }
    }
    val after = changes.groupBy { messageIndices[it.afterMessageId] ?: source.lastIndex }
    source.forEachIndexed { index, row ->
        add(row)
        for (change in after[index].orEmpty()) {
            add(ConversationRow("speed-change:${row.turn.id}:${change.id}", row.turn, showCopy = false,
                settingsChanges = listOf(HistorySettingChange(HistorySetting.Speed, change.from, change.to))))
        }
    }
}
