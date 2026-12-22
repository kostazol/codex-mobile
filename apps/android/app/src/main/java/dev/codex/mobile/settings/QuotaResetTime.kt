package dev.codex.mobile

internal enum class QuotaResetUnit { UNKNOWN, PENDING, REMAINING }
internal data class QuotaResetTime(val unit: QuotaResetUnit, val days: Long = 0, val hours: Int = 0, val minutes: Int = 0)

/** Advance server observation time using elapsed device time, independent of wall-clock skew. */
internal fun statusObservationNow(observedAt: Long, receivedNanos: Long, currentNanos: Long): Long {
    val elapsed = (currentNanos - receivedNanos).coerceAtLeast(0) / 1_000_000
    val base = observedAt.coerceAtLeast(0)
    return if (Long.MAX_VALUE - base < elapsed) Long.MAX_VALUE else base + elapsed
}

/** Round only the final partial minute, then retain every larger component. Never restore quota. */
internal fun quotaResetTime(resetsAt: Long?, now: Long): QuotaResetTime {
    if (resetsAt == null || resetsAt <= 0) return QuotaResetTime(QuotaResetUnit.UNKNOWN)
    val current = now.coerceAtLeast(0)
    if (resetsAt <= current) return QuotaResetTime(QuotaResetUnit.PENDING)
    val remaining = resetsAt - current
    val minutes = remaining / 60_000 + if (remaining % 60_000 == 0L) 0 else 1
    return QuotaResetTime(QuotaResetUnit.REMAINING, minutes / 1440, (minutes % 1440 / 60).toInt(), (minutes % 60).toInt())
}
