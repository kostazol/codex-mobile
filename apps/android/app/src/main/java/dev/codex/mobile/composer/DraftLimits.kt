package dev.codex.mobile

// The Android draft store and queue reader budget UTF-16 units. The server
// counts Unicode scalars, so a valid local draft also fits its text limit.
private const val MAX_DRAFT_UNITS = 16_000

internal enum class DraftProblem { TooLong, IncompleteCharacter }

internal fun String.draftProblem(): DraftProblem? {
    if (length > MAX_DRAFT_UNITS) return DraftProblem.TooLong
    var index = 0
    while (index < length) {
        val next = this[index++]
        if (next.isHighSurrogate()) {
            if (index == length || !this[index++].isLowSurrogate()) return DraftProblem.IncompleteCharacter
        } else if (next.isLowSurrogate()) return DraftProblem.IncompleteCharacter
    }
    return null
}
