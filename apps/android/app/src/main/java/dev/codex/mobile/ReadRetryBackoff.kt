package dev.codex.mobile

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
        val transient = error is ApiFailure && error.retryable &&
            (error.status == 0 || error.status == 408 || error.status == 429 || error.status in 500..599)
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
