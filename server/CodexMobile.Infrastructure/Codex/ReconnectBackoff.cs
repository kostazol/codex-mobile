namespace CodexMobile.Infrastructure.Codex;

/// <summary>Monotonic admission; callers do not create sleeping retry loops.</summary>
public sealed class ReconnectBackoff(TimeProvider clock, Func<double>? jitter = null)
{
    private int failures;
    private long failedAt;
    private TimeSpan delay;
    public bool Allowed => failures == 0 || clock.GetElapsedTime(failedAt) >= delay;
    public void Reset() { failures = 0; delay = TimeSpan.Zero; }
    public void Failed()
    {
        failures = Math.Min(failures + 1, 7); failedAt = clock.GetTimestamp();
        var milliseconds = Math.Min(30000, 750 * Math.Pow(2, failures - 1));
        delay = TimeSpan.FromMilliseconds(Math.Min(30000, milliseconds + (jitter ?? Random.Shared.NextDouble)() * Math.Min(milliseconds / 3, 250)));
    }
}
