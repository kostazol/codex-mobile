using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CodexMobile.Host;

internal static partial class Program
{
    private static async Task BridgeCompatibilityCatalogRegression()
    {
        CheckRepositoryCatalog();
        var directory = Directory.CreateTempSubdirectory("codex-compatibility-");
        var cacheFile = Path.Combine(directory.FullName, "windows-shared.json");
        var clock = new UpdateCheckClock();
        var identity = new BridgeCompatibilityIdentity("0.11.92-preview.4", "26.1209.5187.0", "0.177.4", new string('a', 64));
        var olderDesktop = identity with { DesktopVersion = "26.1209.4107.0" };
        var differentBuild = identity with { BridgeVersion = "0.11.92-preview.5" };
        const string evidence = "https://github.com/kostazol/codex-mobile/blob/7816da80716d2d99c2a0e30cdd8e6f69c80e6945/docs/desktop-compatibility.md#current-verification-record";
        const string firstTag = "W/\"catalog-one\"";
        const string correctedTag = "\"catalog-two\"";

        Dictionary<string, string> Row(BridgeCompatibilityIdentity value, string status) => new()
        {
            ["platform"] = "win-x64",
            ["mode"] = "shared",
            ["bridgeVersion"] = value.BridgeVersion,
            ["desktopVersion"] = value.DesktopVersion,
            ["appServerVersion"] = value.AppServerVersion,
            ["appServerSha256"] = value.AppServerSha256,
            ["status"] = status,
            ["verifiedOn"] = "2026-12-14",
            ["evidence"] = evidence
        };
        var verified = Row(identity, "verified");
        var incompatible = Row(olderDesktop, "incompatible");
        incompatible["fixedBridgeVersion"] = "0.11.93-preview.7";
        string Payload(params Dictionary<string, string>[] entries) => JsonSerializer.Serialize(new { schema = 1, entries });
        var canReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remote = new CatalogPeer(async (request, ct) =>
        {
            Check(!request.Headers.IfNoneMatch.Any(), "A first catalog request sent an ETag without a cache.");
            await canReply.Task.WaitAsync(ct);
            return CatalogResponse(Payload(verified, incompatible), firstTag);
        });

        try
        {
            using (var catalog = new BridgeCompatibilityCatalog(cacheFile, remote, clock))
            {
                Check(catalog.GetCached(identity) is null && remote.Requests == 0, "A cache-only lookup contacted GitHub.");
                var first = catalog.CheckAsync(identity);
                var second = catalog.LookupAsync(olderDesktop);
                var manual = catalog.RefreshNowAsync(identity);
                Check(remote.Requests == 1, "Concurrent cache misses did not coalesce.");
                canReply.SetResult();
                Check(await first is { Revalidated: true, RequestAttempted: true, Error: null, RetryAt: null,
                        Finding: { Status: BridgeCompatibilityStatus.Verified, FixedBridgeVersion: null } },
                    "The verified exact combination did not match.");
                Check(await second is { Status: BridgeCompatibilityStatus.Incompatible, FixedBridgeVersion: "0.11.93-preview.7" },
                    "The exact known failure lost its fixed version.");
                Check(await manual is { Revalidated: true, RequestAttempted: true, Error: null, Finding.Status: BridgeCompatibilityStatus.Verified },
                    "A manual check did not reuse the automatic request already in flight.");
                Check(await catalog.CheckAsync(differentBuild) is { Finding: null, Revalidated: false, RequestAttempted: false, Error: null, RetryAt: null },
                    "A fresh cache miss was reported as an attempted or failed download.");
                Check(await catalog.LookupAsync(differentBuild) is null &&
                    await catalog.LookupAsync(identity with { AppServerVersion = "0.177.5" }) is null &&
                    await catalog.LookupAsync(identity with { AppServerSha256 = new string('b', 64) }) is null &&
                    remote.Requests == 1, "A fresh catalog matched an unverified exact version or fetched again for each miss.");
            }

            await CheckCatalogDeadline(directory.FullName, identity, Payload(verified), firstTag);

            var conditionalPeer = new CatalogPeer((request, _) =>
            {
                var tag = request.Headers.IfNoneMatch.Single().ToString();
                Check(tag == firstTag, "The stored ETag was not used for a conditional refresh.");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            });
            using (var reopened = new BridgeCompatibilityCatalog(cacheFile, conditionalPeer, clock))
            {
                Check(reopened.GetCached(identity)?.Evidence.AbsoluteUri == evidence, "The last-good catalog was not persisted.");
                clock.Advance(TimeSpan.FromMinutes(29));
                Check(await reopened.LookupAsync(differentBuild) is null && conditionalPeer.Requests == 0,
                    "A missing result made a request before the thirty-minute interval.");
                clock.Advance(TimeSpan.FromMinutes(1));
                Check(await reopened.LookupAsync(identity) is not null && conditionalPeer.Requests == 0,
                    "A verified combination prompted an automatic refresh.");
                Check(await reopened.LookupAsync(differentBuild) is null && conditionalPeer.Requests == 1,
                    "A cache miss did not refresh after its lifetime.");
                Check(await reopened.LookupAsync(differentBuild) is null && conditionalPeer.Requests == 1,
                    "A 304 did not refresh the miss lifetime.");
                clock.Advance(TimeSpan.FromDays(30));
                Check(await reopened.LookupAsync(identity) is { Status: BridgeCompatibilityStatus.Verified } &&
                    conditionalPeer.Requests == 1, "A verified combination expired without a manual check.");
                Check(await reopened.LookupAsync(olderDesktop) is { Status: BridgeCompatibilityStatus.Incompatible } &&
                    conditionalPeer.Requests == 2, "A known incompatible combination did not refresh.");
                clock.Advance(TimeSpan.FromMinutes(29));
                Check(await reopened.LookupAsync(olderDesktop) is { Status: BridgeCompatibilityStatus.Incompatible } &&
                    conditionalPeer.Requests == 2, "A known incompatible combination retried before thirty minutes.");
                clock.Advance(TimeSpan.FromMinutes(1));
                Check(await reopened.LookupAsync(olderDesktop) is { Status: BridgeCompatibilityStatus.Incompatible } &&
                    conditionalPeer.Requests == 3, "A known incompatible combination did not retry after thirty minutes.");
            }

            // A new combination can be published minutes after a user checks for it.
            var manualCache = Path.Combine(directory.FullName, "manual-windows-shared.json");
            File.Copy(cacheFile, manualCache);
            var manualCanReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var manualPeer = new CatalogPeer(async (request, ct) =>
            {
                Check(request.Headers.IfNoneMatch.Single().ToString() == firstTag &&
                    request.Headers.CacheControl?.NoCache == true, "A manual check did not require conditional revalidation.");
                await manualCanReply.Task.WaitAsync(ct);
                return CatalogResponse(Payload(verified, incompatible, Row(differentBuild, "verified")), correctedTag);
            });
            using (var manual = new BridgeCompatibilityCatalog(manualCache, manualPeer, clock))
            {
                Check(await manual.LookupAsync(differentBuild) is null && manualPeer.Requests == 0,
                    "The automatic lookup ignored the fresh cache.");
                var first = manual.RefreshNowAsync(differentBuild);
                var second = manual.RefreshNowAsync(differentBuild);
                Check(manualPeer.Requests == 1, "Overlapping manual refreshes did not coalesce.");
                manualCanReply.SetResult();
                Check(await first is { Revalidated: true, Finding.Status: BridgeCompatibilityStatus.Verified } &&
                    await second is { Revalidated: true, Finding.Status: BridgeCompatibilityStatus.Verified },
                    "Check now did not replace the fresh missing entry using the updated catalog.");
                Check(await manual.LookupAsync(differentBuild) is { Status: BridgeCompatibilityStatus.Verified } &&
                    await manual.LookupAsync(differentBuild with { AppServerSha256 = new string('b', 64) }) is null &&
                    manualPeer.Requests == 1, "The updated match was lost or accepted a different executable.");
            }

            var foreignUrl = Row(identity, "verified");
            foreignUrl["evidence"] = "https://github.com.evil.example/kostazol/codex-mobile/commit/" + new string('a', 40);
            var olderFix = Row(identity, "incompatible");
            olderFix["fixedBridgeVersion"] = identity.BridgeVersion;
            var rejectingResponses = new Queue<Func<HttpResponseMessage>>([
                () => CatalogResponse(Payload(foreignUrl)),
                () => CatalogResponse(Payload(olderFix)),
                () => CatalogResponse(Payload(verified, verified)),
                () => CatalogResponse(new string(' ', BridgeCompatibilityCatalog.MaximumCatalogBytes + 1)),
                () => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(12)) }
                }
            ]);
            var rejectingPeer = new CatalogPeer((request, _) =>
            {
                Check(request.Headers.IfNoneMatch.Single().ToString() == firstTag, "A failed refresh changed the last-good ETag.");
                return Task.FromResult(rejectingResponses.Dequeue()());
            });
            using (var rejecting = new BridgeCompatibilityCatalog(cacheFile, rejectingPeer, clock))
            {
                clock.Advance(TimeSpan.FromDays(2));
                for (var attempt = 1; attempt <= 5; attempt++)
                {
                    var result = await rejecting.CheckAsync(differentBuild);
                    Check(result is { Finding: null, Revalidated: false, RequestAttempted: true } &&
                        result.Error == (attempt == 5 ? BridgeCatalogError.RateLimited : BridgeCatalogError.InvalidCatalog) &&
                        result.RetryAt > clock.GetUtcNow() && rejectingPeer.Requests == attempt,
                        "A rejected catalog did not report its actual refresh failure.");
                    Check(await rejecting.LookupAsync(identity) is { Status: BridgeCompatibilityStatus.Verified },
                        "A failed GitHub refresh replaced last-good compatibility.");
                    Check(await rejecting.CheckAsync(differentBuild) is { Finding: null, RequestAttempted: false, Error: BridgeCatalogError.Backoff } backedOff &&
                        backedOff.RetryAt == result.RetryAt && rejectingPeer.Requests == attempt,
                        "A failed GitHub refresh was retried immediately or lost its backoff deadline.");
                    if (attempt < 5) clock.Advance(TimeSpan.FromHours(4));
                }
                clock.Advance(TimeSpan.FromHours(8));
                Check(await rejecting.LookupAsync(differentBuild) is null && rejectingPeer.Requests == 5,
                    "A rate-limited response ignored Retry-After.");
                Check(await rejecting.RefreshNowAsync(identity) is
                    { Revalidated: false, RequestAttempted: false, Error: BridgeCatalogError.Backoff, Finding.Status: BridgeCompatibilityStatus.Verified } && rejectingPeer.Requests == 5,
                    "A manual request ignored Retry-After or reported stale data as fresh.");
            }

            var corrected = Row(identity, "incompatible");
            clock.Advance(TimeSpan.FromHours(4));
            var correctionPeer = new CatalogPeer((_, _) => Task.FromResult(CatalogResponse(Payload(corrected), correctedTag)));
            using (var correcting = new BridgeCompatibilityCatalog(cacheFile, correctionPeer, clock))
            {
                Check(await correcting.LookupAsync(identity) is { Status: BridgeCompatibilityStatus.Verified } &&
                    correctionPeer.Requests == 0, "A confirmed combination caused an automatic correction check.");
                Check(await correcting.RefreshNowAsync(identity) is
                    { Revalidated: true, Finding: { Status: BridgeCompatibilityStatus.Incompatible, FixedBridgeVersion: null } } &&
                    correcting.GetCached(olderDesktop) is null, "A valid correction did not replace the exact prior catalog.");
            }

            foreach (var (reply, expected) in new (Func<HttpResponseMessage>, BridgeCatalogError)[]
            {
                (() => new(HttpStatusCode.GatewayTimeout), BridgeCatalogError.Timeout),
                (() => throw new HttpRequestException("network", new TimeoutException()), BridgeCatalogError.Timeout),
                (() => new(HttpStatusCode.Forbidden) { Headers = { { "X-RateLimit-Remaining", "0" } } }, BridgeCatalogError.RateLimited)
            })
            {
                using var failed = new BridgeCompatibilityCatalog(cacheFile, new CatalogPeer((_, _) => Task.FromResult(reply())), clock);
                var result = await failed.RefreshNowAsync(identity);
                Check(result.Error == expected && result.Finding?.Status == BridgeCompatibilityStatus.Incompatible,
                    "A catalog transport error was misclassified or replaced the last valid result.");
            }
            var offlinePeer = new CatalogPeer((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("offline")));
            clock.Advance(TimeSpan.FromDays(2));
            using var offline = new BridgeCompatibilityCatalog(cacheFile, offlinePeer, clock);
            Check(await offline.CheckAsync(identity) is { Revalidated: false, RequestAttempted: true, Error: BridgeCatalogError.Unavailable,
                    Finding: { Status: BridgeCompatibilityStatus.Incompatible, FixedBridgeVersion: null } } &&
                await offline.LookupAsync(differentBuild) is null && offlinePeer.Requests == 1,
                "The persisted correction did not survive an offline restart.");
            Check(await offline.RefreshNowAsync(identity) is
                { Revalidated: false, RequestAttempted: false, Error: BridgeCatalogError.Backoff, Finding.Status: BridgeCompatibilityStatus.Incompatible } && offlinePeer.Requests == 1,
                "A failed refresh lost the last verified incompatibility or reported a successful check.");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task CheckCatalogDeadline(string directory, BridgeCompatibilityIdentity identity, string payload, string tag)
    {
        var cacheFile = Path.Combine(directory, "deadline-windows-shared.json");
        var clock = new UpdateCheckClock();
        var canReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowPeer = new CatalogPeer(async (_, ct) =>
        {
            await canReply.Task.WaitAsync(ct);
            return CatalogResponse(payload, tag);
        });
        using (var slow = new BridgeCompatibilityCatalog(cacheFile, slowPeer, clock))
        {
            var first = slow.CheckAsync(identity);
            var shared = slow.RefreshNowAsync(identity);
            clock.Advance(TimeSpan.FromSeconds(21));
            Check(!first.IsCompleted && !shared.IsCompleted && slowPeer.Requests == 1,
                "A slow valid response exceeded the catalog deadline or started a second request.");
            canReply.SetResult();
            Check(await first.WaitAsync(TimeSpan.FromSeconds(5)) is { Revalidated: true, RequestAttempted: true, Error: null, Finding.Status: BridgeCompatibilityStatus.Verified } &&
                await shared.WaitAsync(TimeSpan.FromSeconds(5)) is { Revalidated: true, RequestAttempted: true, Error: null, Finding.Status: BridgeCompatibilityStatus.Verified },
                "A catalog response arriving after twenty-one seconds did not settle both checks successfully.");
        }

        var saved = File.ReadAllBytes(cacheFile);
        var neverReply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var deadlinePeer = new CatalogPeer((request, ct) =>
        {
            Check(request.Headers.IfNoneMatch.Single().ToString() == tag, "A slow or failed check lost the stored ETag.");
            return ++attempts == 1 ? neverReply.Task.WaitAsync(ct) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
        });
        using var timingOut = new BridgeCompatibilityCatalog(cacheFile, deadlinePeer, clock);
        var manual = timingOut.RefreshNowAsync(identity);
        var concurrent = timingOut.CheckAsync(identity);
        clock.Advance(TimeSpan.FromSeconds(44));
        Check(!manual.IsCompleted && !concurrent.IsCompleted && deadlinePeer.Requests == 1,
            "The refresh or a shared waiter completed before the forty-five-second deadline.");
        clock.Advance(TimeSpan.FromSeconds(1));
        var timedOut = await manual.WaitAsync(TimeSpan.FromSeconds(5));
        var joined = await concurrent.WaitAsync(TimeSpan.FromSeconds(5));
        var retryAt = clock.GetUtcNow() + TimeSpan.FromMinutes(15);
        Check(timedOut is { Revalidated: false, RequestAttempted: true, Error: BridgeCatalogError.Timeout, Finding.Status: BridgeCompatibilityStatus.Verified } &&
            timedOut.RetryAt == retryAt && joined == timedOut && deadlinePeer.Requests == 1,
            "A catalog timeout failed to preserve the last-good finding, deadline or shared failure result.");
        Check(File.ReadAllBytes(cacheFile).SequenceEqual(saved), "A catalog timeout rewrote the validated cache.");
        Check(await timingOut.RefreshNowAsync(identity) is { Revalidated: false, RequestAttempted: false, Error: BridgeCatalogError.Backoff } backedOff &&
            backedOff.RetryAt == retryAt && deadlinePeer.Requests == 1,
            "A catalog timeout immediately retried or lost the retry deadline.");
        Check(await timingOut.CheckAsync(identity) is { Revalidated: false, RequestAttempted: false, Error: null, Finding.Status: BridgeCompatibilityStatus.Verified } &&
            deadlinePeer.Requests == 1, "A passive verified lookup reported a failed download even though it needed no refresh.");
        clock.Advance(TimeSpan.FromMinutes(15));
        Check(await timingOut.RefreshNowAsync(identity) is { Revalidated: true, RequestAttempted: true, Error: null, RetryAt: null, Finding.Status: BridgeCompatibilityStatus.Verified } &&
            deadlinePeer.Requests == 2, "A conditional refresh after backoff failed to settle the check and reset failure state.");
    }

    private static void CheckRepositoryCatalog()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (!File.Exists(Path.Combine(directory.FullName, "apps", "desktop", "core", "CodexMobile.Host.Core.csproj")))
                continue;
            var catalog = new FileInfo(Path.Combine(directory.FullName, "compatibility", "windows-shared.json"));
            Check(catalog.Exists && catalog.Length is > 0 and <= BridgeCompatibilityCatalog.MaximumCatalogBytes &&
                BridgeCompatibilityCatalog.Parse(File.ReadAllBytes(catalog.FullName)) is { Count: > 0 },
                "The checked-in Windows shared compatibility catalog could not be read by Bridge.");
            return;
        }
    }

    private static HttpResponseMessage CatalogResponse(string body, string? tag = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (tag is not null) response.Headers.ETag = EntityTagHeaderValue.Parse(tag);
        return response;
    }

    private sealed class CatalogPeer(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri == BridgeCompatibilityCatalog.Source &&
                request.Headers.Authorization is null && !request.Headers.Contains("Cookie"),
                "The compatibility catalog used a different URL, sent credentials or dispatched a write.");
            Requests++;
            return send(request, cancellationToken);
        }
    }

    private sealed class UpdateCheckClock(bool requireSingleDeadline = false) : TimeProvider
    {
        private readonly object gate = new();
        private readonly HashSet<DeadlineTimer> timers = [];
        private int timerCreations;
        private DateTimeOffset now = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() { lock (gate) return now; }
        public override long GetTimestamp() => GetUtcNow().Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (gate)
            {
                Check(!requireSingleDeadline || timerCreations == 0, "The release client rescheduled its entire operation deadline.");
                timerCreations++;
            }
            var timer = new DeadlineTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }
        public void Advance(TimeSpan interval)
        {
            DeadlineTimer[] pending;
            lock (gate) { now += interval; pending = timers.ToArray(); }
            foreach (var timer in pending) timer.FireIfDue();
        }

        private sealed class DeadlineTimer(UpdateCheckClock clock, TimerCallback callback, object? state) : ITimer
        {
            private DateTimeOffset? due;
            private bool disposed;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Check(period == Timeout.InfiniteTimeSpan, "An update deadline must be a one-shot timer.");
                lock (clock.gate)
                {
                    if (disposed) return false;
                    due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.now + dueTime;
                    clock.timers.Add(this);
                    return true;
                }
            }

            public void FireIfDue()
            {
                lock (clock.gate)
                {
                    if (disposed || due is not { } target || target > clock.now) return;
                    due = null;
                    clock.timers.Remove(this);
                }
                callback(state);
            }

            public void Dispose() { lock (clock.gate) { disposed = true; due = null; clock.timers.Remove(this); } }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
