using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

public sealed record MobileMetrics(long Requests, long ResponseBytes, long NotModified);
public sealed record SourceMetrics(long RpcBytes, long IpcBytes, long Reads, double RpcMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? IpcProjectionPeakBytes = null);
public sealed record GroupedHistoryMetrics(long Builds, long SourcePages, long GroupReads, long Hits);
public sealed record HistoryCacheMetrics(int Entries, long Bytes);
public sealed record DiagnosticsPage(int ApiVersion, MobileMetrics Mobile, SourceMetrics Source,
    GroupedHistoryMetrics GroupedHistory, HistoryCacheMetrics Cache, Capabilities Capabilities, StorageSnapshot Storage);
