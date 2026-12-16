package dev.codex.mobile

internal fun Exception.isTransientReadFailure(): Boolean = this is ApiFailure && retryable &&
    (status == 0 || status == 408 || status == 429 || status in 500..599)

/** Foreground read recovery only. Never use this policy to replay a command. */
internal class ReadRetryBackoff {
    private var failures = 0
    private var retryAt = 0L
    private var stopped = false

    fun reset() { failures = 0; retryAt = 0; stopped = false }
    fun canRead(now: Long) = !stopped && now >= retryAt

    /** Null means explicit recovery is required for this failure. */
    fun failed(error: Exception, now: Long = 0): Long? {
        failures = (failures + 1).coerceAtMost(6)
        val transient = error.isTransientReadFailure()
        if (error is ApiFailure && !error.retryable || !transient && failures >= 3) {
            stopped = true
            return null
        }
        val wait = if (error is ApiFailure && error.status == 429) 60_000L
            else (1000L shl (failures - 1)).coerceAtMost(30_000L)
        retryAt = now + wait
        return wait
    }
}
