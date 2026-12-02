namespace CodexMobile.Core.History;

/// <summary>A hard transport admission limit, never a message preview length.</summary>
public static class HistoryReadLimits
{
    public const int ResponseBytes = 16 * 1024 * 1024;
}
