using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexMobile.Host;

public sealed record BridgeCompatibilityIdentity(string BridgeVersion, string DesktopVersion, string AppServerVersion, string AppServerSha256);

public enum BridgeCompatibilityStatus { Verified, Incompatible }

public sealed record BridgeCompatibilityFinding(BridgeCompatibilityStatus Status, DateOnly VerifiedOn, Uri Evidence, string? FixedBridgeVersion);

public enum BridgeCatalogError { Timeout, Unavailable, InvalidCatalog, RateLimited, Backoff }

public sealed record BridgeCompatibilityCheckResult(BridgeCompatibilityFinding? Finding, bool Revalidated)
{
    public BridgeCatalogError? Error { get; init; }
    public DateTimeOffset? RetryAt { get; init; }
    public bool RequestAttempted { get; init; }
}

public sealed class BridgeCompatibilityCatalog : IDisposable
{
    internal static readonly Uri Source = new("https://raw.githubusercontent.com/kostazol/codex-mobile/main/compatibility/windows-shared.json");
    internal const int MaximumCatalogBytes = 96 * 1024;
    private const int MaximumCacheBytes = 132 * 1024;
    private const int MaximumEntries = 256;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan UnverifiedLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaximumBackoff = TimeSpan.FromHours(24);
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 5 };
    private const string Component = "(?:0|[1-9][0-9]{0,4})";
    private const string VersionTriplet = Component + @"\." + Component + @"\." + Component;
    private static readonly Regex BridgeVersion = Pattern(VersionTriplet + "(?:-preview\\." + Component + ")?");
    private static readonly Regex DesktopVersion = Pattern(VersionTriplet + @"\." + Component);
    private static readonly Regex AppServerVersion = Pattern(VersionTriplet);
    private static readonly Regex Digest = Pattern("[a-f0-9]{64}");
    private static readonly Regex EvidenceUrl = Pattern(
        @"https://github\.com/kostazol/codex-mobile/(?:commit/[a-f0-9]{40}|blob/[a-f0-9]{40}/[A-Za-z0-9_/-]+\.md(?:#[a-z0-9_-]+)?)");

    private readonly string cacheFile;
    private readonly TimeProvider clock;
    private readonly HttpClient http;
    private readonly object stateLock = new();
    private readonly SemaphoreSlim refresh = new(1, 1);
    private Snapshot? state;
    private bool loaded;
    private DateTimeOffset retryAt;
    private int failures;
    private long refreshSequence;
    private BridgeCatalogError? lastRefreshError;
    private bool refreshing;
    private int disposed;

    private sealed record Snapshot(DateTimeOffset CheckedAt, string? ETag, byte[] Body,
        Dictionary<BridgeCompatibilityIdentity, BridgeCompatibilityFinding> Findings);
    private sealed record CacheFile(int Schema, DateTimeOffset CheckedAt, string? ETag, byte[] Body);

    internal BridgeCompatibilityCatalog(string cacheFile, HttpMessageHandler handler, TimeProvider clock)
    {
        this.cacheFile = Path.GetFullPath(cacheFile);
        this.clock = clock;
        http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static BridgeCompatibilityCatalog CreateDefault() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodexMobile", "Updates", "compatibility", "windows-shared.json"),
        new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, MaxResponseHeadersLength = 16 }, TimeProvider.System);

    public BridgeCompatibilityFinding? GetCached(BridgeCompatibilityIdentity identity)
    {
        if (!ValidIdentity(identity)) return null;
        lock (stateLock) return ReadState()?.Findings.GetValueOrDefault(identity);
    }

    public async Task<BridgeCompatibilityFinding?> LookupAsync(BridgeCompatibilityIdentity identity, CancellationToken ct = default) =>
        (await CheckAsync(identity, ct).ConfigureAwait(false)).Finding;

    public Task<BridgeCompatibilityCheckResult> CheckAsync(BridgeCompatibilityIdentity identity, CancellationToken ct = default) =>
        CheckAsync(identity, manual: false, ct);

    public Task<BridgeCompatibilityCheckResult> RefreshNowAsync(BridgeCompatibilityIdentity identity, CancellationToken ct = default) =>
        CheckAsync(identity, manual: true, ct);

    private async Task<BridgeCompatibilityCheckResult> CheckAsync(BridgeCompatibilityIdentity identity, bool manual, CancellationToken ct)
    {
        if (!ValidIdentity(identity)) return new(null, false);
        long sequence;
        lock (stateLock)
        {
            if (!refreshing && CachedResult(identity, manual) is { } cached) return cached;
            sequence = refreshSequence;
        }

        await refresh.WaitAsync(ct).ConfigureAwait(false);
        var started = false;
        try
        {
            lock (stateLock)
            {
                // A timer or another manual request may already have checked the same catalog.
                if (refreshSequence != sequence) return RefreshResult(identity, lastRefreshError);
                if (CachedResult(identity, manual) is { } cached) return cached;
                refreshing = started = true;
            }

            var error = await RefreshAsync(manual, ct).ConfigureAwait(false);
            lock (stateLock)
            {
                refreshSequence++;
                lastRefreshError = error;
                refreshing = started = false;
                return RefreshResult(identity, error);
            }
        }
        finally
        {
            if (started) lock (stateLock) refreshing = false;
            refresh.Release();
        }
    }

    private Snapshot? ReadState()
    {
        if (!loaded)
        {
            state = ReadCache();
            loaded = true;
        }
        return state;
    }

    // Called with stateLock held.
    private BridgeCompatibilityCheckResult? CachedResult(BridgeCompatibilityIdentity identity, bool manual)
    {
        var now = clock.GetUtcNow();
        var snapshot = ReadState();
        var finding = snapshot?.Findings.GetValueOrDefault(identity);
        if (Volatile.Read(ref disposed) != 0) return new(finding, false) { Error = BridgeCatalogError.Unavailable };
        if (!manual && snapshot is not null &&
            (finding?.Status == BridgeCompatibilityStatus.Verified || now - snapshot.CheckedAt < UnverifiedLifetime)) return new(finding, false);
        if (now < retryAt) return new(finding, false) { Error = BridgeCatalogError.Backoff, RetryAt = retryAt };
        return null;
    }

    // Called with stateLock held, including when a waiting caller shares a completed refresh.
    private BridgeCompatibilityCheckResult RefreshResult(BridgeCompatibilityIdentity identity, BridgeCatalogError? error) =>
        new(ReadState()?.Findings.GetValueOrDefault(identity), error is null)
        {
            Error = error, RequestAttempted = true, RetryAt = error is null ? null : retryAt
        };

    private async Task<BridgeCatalogError?> RefreshAsync(bool manual, CancellationToken ct)
    {
        Snapshot? previous;
        lock (stateLock) previous = ReadState();
        using var request = new HttpRequestMessage(HttpMethod.Get, Source);
        if (previous?.ETag is { } tag) request.Headers.IfNoneMatch.ParseAdd(tag);
        if (manual) request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var timeout = new CancellationTokenSource(RequestTimeout, clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        TimeSpan? suggestedDelay = null;
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            suggestedDelay = DelayFrom(response.Headers.RetryAfter);
            if (BridgeUpdateHttp.IsRateLimited(response))
                return RecordFailure(BridgeCatalogError.RateLimited, suggestedDelay);
            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout)
                return RecordFailure(BridgeCatalogError.Timeout, suggestedDelay);
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NotModified))
                return RecordFailure(BridgeCatalogError.Unavailable, suggestedDelay);
            Snapshot? next = null;
            if (response.StatusCode == HttpStatusCode.NotModified && previous?.ETag is not null)
            {
                next = previous with { CheckedAt = clock.GetUtcNow() };
            }
            else if (response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentLength is not (<= 0 or > MaximumCatalogBytes))
            {
                await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                var buffer = new byte[MaximumCatalogBytes + 1];
                var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, deadline.Token).ConfigureAwait(false);
                if (length is > 0 and <= MaximumCatalogBytes && Parse(buffer.AsMemory(0, length)) is { } findings)
                    next = new(clock.GetUtcNow(), ValidTag(response.Headers.ETag?.ToString()), buffer[..length], findings);
            }
            deadline.Token.ThrowIfCancellationRequested();
            if (next is null) return RecordFailure(BridgeCatalogError.InvalidCatalog, suggestedDelay);

            lock (stateLock)
            {
                state = next;
                failures = 0;
                retryAt = default;
            }
            WriteCache(next);
            return null;
        }
        catch (JsonException)
        {
            return RecordFailure(BridgeCatalogError.InvalidCatalog, suggestedDelay);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or ObjectDisposedException or
            OperationCanceledException or TimeoutException or SocketException)
        {
            ct.ThrowIfCancellationRequested();
            return RecordFailure(timeout.IsCancellationRequested || BridgeUpdateHttp.IsTimeout(error)
                ? BridgeCatalogError.Timeout : BridgeCatalogError.Unavailable, suggestedDelay);
        }
    }

    private TimeSpan? DelayFrom(RetryConditionHeaderValue? retry) =>
        retry?.Delta ?? (retry?.Date is { } date ? date - clock.GetUtcNow() : null);

    private BridgeCatalogError RecordFailure(BridgeCatalogError error, TimeSpan? suggestedDelay)
    {
        lock (stateLock)
        {
            var defaultDelay = TimeSpan.FromMinutes(15 * (1 << failures));
            failures = Math.Min(5, failures + 1);
            var delay = suggestedDelay is { } retry && retry > defaultDelay ? retry : defaultDelay;
            retryAt = clock.GetUtcNow() + (delay < MaximumBackoff ? delay : MaximumBackoff);
        }
        return error;
    }

    private Snapshot? ReadCache()
    {
        try
        {
            CheckCachePath();
            using var stream = new FileStream(cacheFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is < 1 or > MaximumCacheBytes) return null;
            var buffer = new byte[checked((int)stream.Length + 1)];
            var length = stream.ReadAtLeast(buffer, buffer.Length, false);
            if (length != buffer.Length - 1) return null;
            var cached = JsonSerializer.Deserialize<CacheFile>(buffer.AsSpan(0, length), new JsonSerializerOptions { MaxDepth = 4 });
            if (cached is not { Schema: 1, Body.Length: > 0 and <= MaximumCatalogBytes } ||
                cached.CheckedAt == default || cached.CheckedAt > clock.GetUtcNow() + TimeSpan.FromMinutes(5) ||
                Parse(cached.Body) is not { } findings) return null;
            return new(cached.CheckedAt, ValidTag(cached.ETag), cached.Body, findings);
        }
        catch (Exception error) when (IsCacheFailure(error)) { return null; }
    }

    private void WriteCache(Snapshot snapshot)
    {
        var directory = Path.GetDirectoryName(cacheFile)!;
        var staging = Path.Combine(directory, ".catalog-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            CheckCachePath();
            Directory.CreateDirectory(directory);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new CacheFile(1, snapshot.CheckedAt, snapshot.ETag, snapshot.Body));
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(bytes);
            CheckCachePath();
            File.Move(staging, cacheFile, overwrite: true);
        }
        catch (Exception error) when (IsCacheFailure(error)) { }
        finally
        {
            try
            {
                HostSettings.RejectLinkedAncestors(directory);
                File.Delete(staging);
            }
            catch (Exception error) when (IsCacheFailure(error)) { }
        }
    }

    private void CheckCachePath()
    {
        HostSettings.RejectLinkedAncestors(Path.GetDirectoryName(cacheFile)!);
        if (new FileInfo(cacheFile) is { Exists: true, Attributes: var attributes } &&
            (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("The compatibility cache path is not a regular file.");
    }

    private static bool IsCacheFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException;

    private static string? ValidTag(string? tag) => tag is { Length: > 0 and <= 256 } &&
        tag.All(c => c is >= ' ' and <= '~') && tag != "*" && EntityTagHeaderValue.TryParse(tag, out _) ? tag : null;

    internal static Dictionary<BridgeCompatibilityIdentity, BridgeCompatibilityFinding>? Parse(ReadOnlyMemory<byte> body)
    {
        if (body.Length is < 1 or > MaximumCatalogBytes) return null;
        using var document = JsonDocument.Parse(body, JsonOptions);
        var root = document.RootElement;
        if (!HasFields(root, "schema", "entries") || root.GetProperty("schema") is not { ValueKind: JsonValueKind.Number } schema ||
            !schema.TryGetInt32(out var revision) || revision != 1 ||
            root.GetProperty("entries") is not { ValueKind: JsonValueKind.Array } entries || entries.GetArrayLength() > MaximumEntries)
            return null;

        var findings = new Dictionary<BridgeCompatibilityIdentity, BridgeCompatibilityFinding>();
        foreach (var row in entries.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) return null;
            var fields = new[] { "platform", "mode", "bridgeVersion", "desktopVersion", "appServerVersion", "appServerSha256",
                "status", "verifiedOn", "evidence" };
            var hasFix = row.TryGetProperty("fixedBridgeVersion", out _);
            if (!HasFields(row, hasFix ? [..fields, "fixedBridgeVersion"] : fields) ||
                ReadString(row, "platform") != "win-x64" || ReadString(row, "mode") != "shared" ||
                ReadString(row, "bridgeVersion") is not { } bridge || ReadString(row, "desktopVersion") is not { } desktop ||
                ReadString(row, "appServerVersion") is not { } appServer || ReadString(row, "appServerSha256") is not { } digest ||
                ReadString(row, "verifiedOn") is not { Length: 10 } date ||
                !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var verifiedOn) ||
                ReadString(row, "evidence") is not { Length: <= 256 } evidence || !EvidenceUrl.IsMatch(evidence))
                return null;

            var identity = new BridgeCompatibilityIdentity(bridge, desktop, appServer, digest);
            if (!ValidIdentity(identity)) return null;
            var status = ReadString(row, "status");
            if (status is not ("verified" or "incompatible")) return null;
            string? fixedBridgeVersion = null;
            if (hasFix)
            {
                fixedBridgeVersion = ReadString(row, "fixedBridgeVersion");
                if (status != "incompatible" || !Matches(fixedBridgeVersion, 31, BridgeVersion) ||
                    !BridgeReleaseClient.TryCompareVersions(fixedBridgeVersion!, bridge, out var order) || order <= 0)
                    return null;
            }

            if (!findings.TryAdd(identity, new(
                status == "verified" ? BridgeCompatibilityStatus.Verified : BridgeCompatibilityStatus.Incompatible,
                verifiedOn, new Uri(evidence), fixedBridgeVersion))) return null;
        }
        return findings;
    }

    private static bool ValidIdentity(BridgeCompatibilityIdentity identity) =>
        Matches(identity.BridgeVersion, 31, BridgeVersion) && Matches(identity.DesktopVersion, 23, DesktopVersion) &&
        Matches(identity.AppServerVersion, 17, AppServerVersion) && Matches(identity.AppServerSha256, 64, Digest);

    private static bool Matches(string? value, int maximumLength, Regex regex) =>
        value is not null && value.Length <= maximumLength && regex.IsMatch(value);

    private static Regex Pattern(string expression) =>
        new(@"\A(?:" + expression + @")\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static string? ReadString(JsonElement row, string name) =>
        row.GetProperty(name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool HasFields(JsonElement row, params string[] fields) =>
        row.ValueKind == JsonValueKind.Object &&
        row.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
            .SequenceEqual(fields.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) http.Dispose();
    }
}
