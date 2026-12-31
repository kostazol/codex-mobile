using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Host;

internal static partial class Program
{
    private static async Task ReleaseDownloadProtocol()
    {
        const string repository = "sample-owner/bridge-preview";
        const string repositoryPath = "/repos/" + repository;
        const string expectedTag = "v0.11.104-preview.2";
        const string syntheticCredential = "github_synthetic_credential";
        var publishedSetup = "Synthetic Windows update bytes"u8.ToArray();
        var setupHash = Convert.ToHexStringLower(SHA256.HashData(publishedSetup));
        var source = new string('a', 40);
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1, kind = "codex-mobile-bridge-release", platform = "win-x64", version = expectedTag[1..], tag = expectedTag, source,
            asset = new { name = BridgeReleaseClient.SetupFileName, sha256 = setupHash, sizeBytes = publishedSetup.Length }
        });
        var manifestHash = Convert.ToHexStringLower(SHA256.HashData(manifest));
        var compatibility = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, version = "0.173.0", sha256 = new string('c', 64) });
        var compatibilityHash = Convert.ToHexStringLower(SHA256.HashData(compatibility));
        object Asset(long id, string name, int size, string sha256) => new { id, name, size, state = "uploaded", digest = "sha256:" + sha256 };
        object Release(string tag, bool draft, params object[] assets) => new { tag_name = tag, draft, assets };
        var releases = new[]
        {
            Release("v0.11.108-preview.1", false, Asset(3, "codex-mobile-0.11.108.apk", 1, setupHash)),
            Release("v0.11.105-preview.1", true, Asset(1, "bridge-release.json", manifest.Length, manifestHash)),
            Release(expectedTag, false, Asset(1, "bridge-release.json", manifest.Length, manifestHash),
                Asset(2, BridgeReleaseClient.SetupFileName, publishedSetup.Length, setupHash))
        };
        var downloadMode = "valid";
        var isPrivate = true;
        var remoteHash = setupHash;
        var advertiseAppServer = false;
        var corruptAppServer = false;
        var sends = 0;
        var redirects = 0;
        var credentialReads = 0;
        CancellationTokenSource? cancelSetupTransfer = null;
        HttpResponseMessage Reply(HttpRequestMessage request)
        {
            sends++;
            var uri = request.RequestUri!;
            if (uri.Host == "release-assets.githubusercontent.com")
            {
                redirects++;
                Check(request.Headers.Authorization is null && !request.Headers.Contains("X-GitHub-Api-Version"),
                    "GitHub API credentials reached the download host");
                Check(uri.Query == "?signed=synthetic", "The signed download URL changed.");
                var delivered = downloadMode == "mismatch" ? publishedSetup.Select(value => (byte)(value ^ 1)).ToArray() : publishedSetup;
                cancelSetupTransfer?.Cancel();
                return new(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(delivered)) };
            }
            Check(uri.Host == "api.github.com" && request.Headers.Contains("X-GitHub-Api-Version"), "Unexpected GitHub API request.");
            if (isPrivate && uri.AbsolutePath == repositoryPath && request.Headers.Authorization is null)
                return new(HttpStatusCode.NotFound);
            Check(isPrivate ? request.Headers.Authorization is { Scheme: "Bearer", Parameter: syntheticCredential }
                : request.Headers.Authorization is null, "The request did not use the exact channel authentication mode.");
            return uri.AbsolutePath switch
            {
                repositoryPath => Json(new { full_name = repository, @private = isPrivate }),
                repositoryPath + "/releases" => Json(remoteHash == setupHash && !advertiseAppServer ? releases : [
                    Release(expectedTag, false, [Asset(1, "bridge-release.json", manifest.Length, manifestHash),
                        Asset(2, BridgeReleaseClient.SetupFileName, publishedSetup.Length, remoteHash),
                        ..(advertiseAppServer ? new[] { Asset(4, AppServerCompatibility.FileName, compatibility.Length, compatibilityHash) }
                            : Array.Empty<object>())])
                ]),
                repositoryPath + "/releases/assets/1" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(manifest) },
                repositoryPath + "/releases/assets/2" => Redirect(downloadMode == "off-host"
                    ? "https://example.invalid/?should-not-follow=true" : "https://release-assets.githubusercontent.com/?signed=synthetic"),
                repositoryPath + "/releases/assets/4" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(corruptAppServer
                    ? new byte[compatibility.Length] : compatibility) },
                _ => throw new InvalidOperationException("The update made an unexpected GitHub request.")
            };
        }
        Task<string?> Credential(CancellationToken _)
        {
            credentialReads++;
            return Task.FromResult<string?>(syntheticCredential);
        }
        using var client = new BridgeReleaseClient(new ReleaseResponse(Reply), Credential, new(repository, true));
        var candidate = await client.FindLatestAsync() ?? throw new InvalidOperationException("The private release was missing.");
        Check(candidate.AssetId == 2 && candidate.Version == expectedTag[1..] && candidate.SourceCommit == source &&
            candidate.Sha256 == setupHash && candidate.Length == publishedSetup.Length,
            "The exact published Windows candidate was not selected.");
        Check(BridgeReleaseClient.TryCompareVersions("0.11.104-preview.10", candidate.Version, out var compared) && compared > 0 &&
            BridgeReleaseClient.TryCompareVersions("0.11.104", candidate.Version, out compared) && compared > 0 &&
            !BridgeReleaseClient.TryCompareVersions("custom-build", candidate.Version, out _),
            "Bridge releases did not compare numerically.");

        var folder = Directory.CreateTempSubdirectory("codex-bridge-release-fixture-").FullName;
        var destination = Path.Combine(folder, BridgeReleaseClient.SetupFileName);
        try
        {
            var beforeStaticCandidate = sends;
            await Fails(() => client.DownloadAsync(candidate with { AssetId = 0 }, destination), BridgeReleaseError.InvalidRelease);
            Check(sends == beforeStaticCandidate, "A legacy download accepted a static release candidate.");

            downloadMode = "off-host";
            await Fails(() => client.DownloadAsync(candidate, destination), BridgeReleaseError.InvalidDownload);
            Check(redirects == 0 && Directory.GetFileSystemEntries(folder).Length == 0, "An off-host redirect was followed or staged.");
            downloadMode = "mismatch";
            await Fails(() => client.DownloadAsync(candidate, destination), BridgeReleaseError.InvalidDownload);
            Check(redirects == 1 && Directory.GetFileSystemEntries(folder).Length == 0, "Invalid update bytes survived verification.");
            downloadMode = "valid";
            await client.DownloadAsync(candidate, destination);
            Check((await File.ReadAllBytesAsync(destination)).AsSpan().SequenceEqual(publishedSetup), "Verified update bytes were not staged.");
            await Fails(() => client.DownloadAsync(candidate, destination), BridgeReleaseError.DestinationUnavailable);
            Check(redirects == 2, "A reserved destination downloaded a second updater.");

            remoteHash = new string('b', 64);
            await Fails(() => client.FindLatestAsync(), BridgeReleaseError.InvalidRelease);
            remoteHash = setupHash;

            var beforePublicCredentials = credentialReads;
            isPrivate = false;
            Check(await client.FindLatestAsync() == candidate, "Public visibility did not expose the verified same-repository setup.");
            File.Delete(destination);
            await client.DownloadAsync(candidate, destination);
            Check(credentialReads == beforePublicCredentials && (await File.ReadAllBytesAsync(destination)).AsSpan().SequenceEqual(publishedSetup),
                "A same-repository transition used an old credential or failed to verify the public download.");

            advertiseAppServer = true;
            var paired = await client.FindLatestAsync();
            Check(paired?.AppServer == new AppServerCompatibility("0.173.0", new string('c', 64)) && candidate.AppServer is null,
                "Exact App Server compatibility was not read alongside the existing Bridge manifest.");
            corruptAppServer = true;
            await Fails(() => client.FindLatestAsync(), BridgeReleaseError.InvalidDownload);

            using var unconfigured = new BridgeReleaseClient(new ReleaseResponse(Reply), Credential, null);
            var beforeUnconfigured = sends;
            await Fails(() => unconfigured.FindLatestAsync(), BridgeReleaseError.Unavailable);
            Check(sends == beforeUnconfigured && credentialReads == beforePublicCredentials, "An unconfigured build accessed an update channel.");

            using var configuredChannel = JsonDocument.Parse("""{"schema":1,"repository":"sample-owner/bridge-preview","private":false}""");
            using var badChannel = JsonDocument.Parse("""{"schema":1,"repository":"sample-owner/../bridge-preview","private":true}""");
            Check(BridgeReleaseClient.ParseChannel(configuredChannel.RootElement) == new BridgeReleaseChannel(repository, false) &&
                BridgeReleaseClient.ParseChannel(badChannel.RootElement) is null, "The installed channel record did not enforce an exact slug.");

            var cacheFolder = Path.Combine(folder, "verified");
            var cache = new BridgeUpdateCache(cacheFolder, () => new(new ReleaseResponse(Reply), Credential, new(repository, true)));
            var beforePrefetch = redirects;
            var prepared = await Task.WhenAll(cache.GetOrDownloadAsync(candidate), cache.GetOrDownloadAsync(candidate));
            Check(prepared[0] == prepared[1] && redirects == beforePrefetch + 1,
                "A background prefetch and an install request downloaded the same Setup twice.");
            var offlineCache = new BridgeUpdateCache(cacheFolder, () => throw new InvalidOperationException("The update attempted a network request."));
            var beforeOffline = sends;
            Check(await offlineCache.GetOrDownloadAsync(candidate) == prepared[0] && sends == beforeOffline,
                "A restarted Bridge did not reuse its verified local Setup without a network request.");

            await File.WriteAllBytesAsync(prepared[0], new byte[publishedSetup.Length]);
            downloadMode = "mismatch";
            await Fails(() => cache.GetOrDownloadAsync(candidate), BridgeReleaseError.InvalidDownload);
            downloadMode = "valid";
            Check(await cache.GetOrDownloadAsync(candidate) == prepared[0] &&
                (await File.ReadAllBytesAsync(prepared[0])).AsSpan().SequenceEqual(publishedSetup),
                "A corrupted cached Setup was returned or could not be repaired.");

            var canceledFolder = Path.Combine(folder, "canceled");
            var canceledCache = new BridgeUpdateCache(canceledFolder, () => new(new ReleaseResponse(Reply), Credential, new(repository, true)));
            using var interrupted = new CancellationTokenSource();
            cancelSetupTransfer = interrupted;
            try
            {
                await canceledCache.GetOrDownloadAsync(candidate, interrupted.Token);
                throw new InvalidOperationException("A canceled prefetch reported a successful download.");
            }
            catch (OperationCanceledException) when (interrupted.IsCancellationRequested) { }
            finally { cancelSetupTransfer = null; }
            Check(!Directory.EnumerateFiles(canceledFolder, "*", SearchOption.AllDirectories).Any(),
                "A canceled prefetch left an executable or partial download behind.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        await StableReleasePromotionProtocol();
        await ReleaseCheckDeadlineProtocol();
        await ReleaseTransportFailureProtocol(candidate);
        await PublicStaticReleaseProtocol();
        await PublicStaticBootstrapProtocol();
        await PublicStaticDeadlineProtocol();
    }

    private static async Task StableReleasePromotionProtocol()
    {
        const string repository = "sample-owner/bridge-preview";
        const string repositoryPath = "/repos/" + repository;
        const string stableTag = "v0.11.122";
        const string previewTag = "v0.11.122-preview.1";
        var source = new string('b', 40);
        var setup = "Synthetic stable Windows updater"u8.ToArray();
        var setupHash = Convert.ToHexStringLower(SHA256.HashData(setup));
        byte[] Manifest(string tag) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1, kind = "codex-mobile-bridge-release", platform = "win-x64", version = tag[1..], tag, source,
            asset = new { name = BridgeReleaseClient.SetupFileName, sha256 = setupHash, sizeBytes = setup.Length }
        });
        var stableManifest = Manifest(stableTag);
        var previewManifest = Manifest(previewTag);
        object Asset(long id, string name, byte[] bytes) => new
        {
            id, name, size = bytes.Length, state = "uploaded", digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes))
        };
        object Release(string tag, bool prerelease, long manifestId, long setupId, byte[] manifest) => new
        {
            tag_name = tag, draft = false, prerelease,
            assets = new[] { Asset(manifestId, "bridge-release.json", manifest), Asset(setupId, BridgeReleaseClient.SetupFileName, setup) }
        };
        var releases = new[] { Release(previewTag, true, 11, 12, previewManifest), Release(stableTag, false, 21, 22, stableManifest) };
        using var client = new BridgeReleaseClient(new ReleaseResponse(request =>
        {
            var uri = request.RequestUri!;
            Check(uri.Host == "api.github.com" && request.Headers.Authorization is null,
                "Stable public updates must use the configured anonymous GitHub channel.");
            return uri.AbsolutePath switch
            {
                repositoryPath => Json(new { full_name = repository, @private = false }),
                repositoryPath + "/releases" => Json(releases),
                repositoryPath + "/releases/assets/21" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(stableManifest) },
                repositoryPath + "/releases/assets/22" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(setup) },
                _ => throw new InvalidOperationException("The updater did not select the stable release assets.")
            };
        }), NoReleaseCredential, new(repository, true));

        var stable = await client.FindLatestAsync();
        Check(stable is { Tag: stableTag, Version: "0.11.122", AssetId: 22 } &&
              stable.SourceCommit == source && stable.Sha256 == setupHash && stable.Length == setup.Length,
            "The stable release must supersede its preview and supply the matching manifest and Setup.");
        Check(BridgeReleaseClient.TryCompareVersions(previewTag[1..], stableTag[1..], out var compared) && compared < 0 &&
              BridgeReleaseClient.TryCompareVersions(stableTag[1..], "0.11.122-preview.99", out compared) && compared > 0 &&
              BridgeReleaseClient.TryCompareVersions(stableTag[1..], stableTag[1..], out compared) && compared == 0,
            "A stable installation was not ordered after its previews, or was offered its installed version again.");

        var folder = Directory.CreateTempSubdirectory("codex-bridge-stable-release-fixture-").FullName;
        try
        {
            var destination = Path.Combine(folder, BridgeReleaseClient.SetupFileName);
            await client.DownloadAsync(stable!, destination);
            Check((await File.ReadAllBytesAsync(destination)).AsSpan().SequenceEqual(setup), "Stable Setup bytes differed from the verified release.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task ReleaseCheckDeadlineProtocol()
    {
        const string repository = "sample-owner/bridge-preview";
        var clock = new UpdateCheckClock(requireSingleDeadline: true);
        var requests = 0;
        using (var client = new BridgeReleaseClient(new ReleaseResponse(request =>
        {
            requests++;
            clock.Advance(TimeSpan.FromSeconds(31));
            return request.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal)
                ? Json(Array.Empty<object>()) : Json(new { full_name = repository, @private = false });
        }), NoReleaseCredential, new(repository, true), clock))
            Check(await client.FindLatestAsync() is null && requests == 2,
                "A release check could not complete within the extended deadline.");

        clock = new UpdateCheckClock(requireSingleDeadline: true);
        requests = 0;
        using (var client = new BridgeReleaseClient(new ReleaseResponse(request =>
        {
            requests++;
            clock.Advance(TimeSpan.FromSeconds(requests == 1 ? 89 : 1));
            return request.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal)
                ? Json(Array.Empty<object>()) : Json(new { full_name = repository, @private = false });
        }), NoReleaseCredential, new(repository, true), clock))
            await Fails(() => client.FindLatestAsync(), BridgeReleaseError.Timeout);
        Check(requests == 2, "The full release lookup did not retain a single 90-second deadline.");

        using var caller = new CancellationTokenSource();
        using var canceled = new BridgeReleaseClient(new ReleaseResponse(_ =>
        {
            caller.Cancel();
            return Json(new { full_name = repository, @private = false });
        }), NoReleaseCredential, new(repository, true), new UpdateCheckClock(requireSingleDeadline: true));
        try
        {
            await canceled.FindLatestAsync(caller.Token);
            throw new InvalidOperationException("A canceled release check reported a successful result.");
        }
        catch (OperationCanceledException) when (caller.IsCancellationRequested) { }
    }

    private static async Task ReleaseTransportFailureProtocol(BridgeReleaseCandidate candidate)
    {
        const string repository = "sample-owner/bridge-preview";
        const string repositoryPath = "/repos/" + repository;
        const string setupPath = repositoryPath + "/releases/assets/2";
        HttpResponseMessage Reply(HttpRequestMessage request, Func<HttpResponseMessage> failure) =>
            request.RequestUri!.AbsolutePath == repositoryPath
                ? Json(new { full_name = repository, @private = false }) : failure();
        HttpResponseMessage Limited(HttpStatusCode status, string? header = null, string? value = null)
        {
            var response = new HttpResponseMessage(status);
            if (header is not null) response.Headers.Add(header, value);
            return response;
        }
        using (var anonymousLimited = new BridgeReleaseClient(new ReleaseResponse(_ => Limited(HttpStatusCode.TooManyRequests)),
            NoReleaseCredential, new(repository, true)))
            await Fails(() => anonymousLimited.FindLatestAsync(), BridgeReleaseError.RateLimited);

        using (var privateDenied = new BridgeReleaseClient(new ReleaseResponse(request =>
            request.Headers.Authorization is null ? Limited(HttpStatusCode.NotFound) :
                Limited(HttpStatusCode.Forbidden, "X-RateLimit-Remaining", "1")),
            _ => Task.FromResult<string?>("github_synthetic_credential"), new(repository, true)))
            await Fails(() => privateDenied.FindLatestAsync(), BridgeReleaseError.AuthenticationRequired);

        foreach (var (response, expected) in new (Func<HttpResponseMessage>, BridgeReleaseError)[]
        {
            (() => Limited(HttpStatusCode.TooManyRequests), BridgeReleaseError.RateLimited),
            (() => Limited(HttpStatusCode.Forbidden, "X-RateLimit-Remaining", "0"), BridgeReleaseError.RateLimited),
            (() => Limited(HttpStatusCode.Forbidden, "Retry-After", "60"), BridgeReleaseError.RateLimited),
            (() => Limited(HttpStatusCode.RequestTimeout), BridgeReleaseError.Timeout),
            (() => Limited(HttpStatusCode.GatewayTimeout), BridgeReleaseError.Timeout),
            (() => Limited(HttpStatusCode.ServiceUnavailable), BridgeReleaseError.Unavailable),
            (() => throw new HttpRequestException("Synthetic network failure."), BridgeReleaseError.Unavailable),
            (() => throw new HttpRequestException("Synthetic network timeout.", new TimeoutException()), BridgeReleaseError.Timeout),
            (() => new(HttpStatusCode.OK) { Content = new StreamContent(new BrokenReleaseStream((int)candidate.Length,
                new IOException("Synthetic interrupted response."))) }, BridgeReleaseError.Unavailable),
            (() => new(HttpStatusCode.OK) { Content = new StreamContent(new BrokenReleaseStream((int)candidate.Length,
                new IOException("Synthetic stream timeout.", new TimeoutException()))) }, BridgeReleaseError.Timeout)
        })
        {
            using var client = new BridgeReleaseClient(new ReleaseResponse(request => Reply(request, response)),
                NoReleaseCredential, new(repository, true));
            await Fails(() => client.FindLatestAsync(), expected);

            var folder = Directory.CreateTempSubdirectory("codex-bridge-transport-fixture-").FullName;
            try
            {
                await Fails(() => client.DownloadAsync(candidate, Path.Combine(folder, BridgeReleaseClient.SetupFileName)), expected);
                Check(Directory.GetFileSystemEntries(folder).Length == 0, "A failed transfer left a partial update behind.");
            }
            finally { Directory.Delete(folder); }
        }

        var deadlineFolder = Directory.CreateTempSubdirectory("codex-bridge-deadline-fixture-").FullName;
        try
        {
            var clock = new UpdateCheckClock(requireSingleDeadline: true);
            var destination = Path.Combine(deadlineFolder, BridgeReleaseClient.SetupFileName);
            using var client = new BridgeReleaseClient(new ReleaseResponse(request => Reply(request, () =>
            {
                Check(request.RequestUri!.AbsolutePath == setupPath, "The download requested an unexpected asset.");
                clock.Advance(TimeSpan.FromMinutes(4));
                return Limited(HttpStatusCode.OK);
            })), NoReleaseCredential, new(repository, true), clock);
            await Fails(() => client.DownloadAsync(candidate, destination), BridgeReleaseError.Timeout);
            Check(Directory.GetFileSystemEntries(deadlineFolder).Length == 0, "A timed out transfer left an executable or partial update behind.");

            using var expired = new BridgeReleaseClient(new ReleaseResponse(request => Reply(request, () =>
                request.RequestUri!.Host == "api.github.com" ? Redirect("https://release-assets.githubusercontent.com/?signed=expired") :
                    Limited(HttpStatusCode.Forbidden))), NoReleaseCredential, new(repository, true));
            await Fails(() => expired.DownloadAsync(candidate, destination), BridgeReleaseError.Unavailable);
            Check(Directory.GetFileSystemEntries(deadlineFolder).Length == 0, "A denied signed URL left a partial update behind.");
        }
        finally { Directory.Delete(deadlineFolder); }
    }

    private const string StaticReleaseRepository = "sample-owner/bridge-preview";
    private const string StaticReleaseTag = "v0.11.163";
    private const string StaticReleaseIndex = "https://raw.githubusercontent.com/" + StaticReleaseRepository + "/bridge-updates/bridge-release.json";
    private const string StaticReleaseBase = "https://github.com/" + StaticReleaseRepository + "/releases/";
    private const string StaticReleaseBootstrap = StaticReleaseBase + "latest/download/bridge-release.json";
    private const string StaticReleaseTaggedManifest = StaticReleaseBase + "download/" + StaticReleaseTag + "/bridge-release.json";
    private const string StaticReleaseSetup = StaticReleaseBase + "download/" + StaticReleaseTag + "/" + BridgeReleaseClient.SetupFileName;
    private static readonly string StaticReleaseSource = new('d', 40);

    private static byte[] StaticReleaseManifest(string tag, byte[] setup) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = 1,
        kind = "codex-mobile-bridge-release",
        platform = "win-x64",
        version = tag[1..],
        tag,
        source = StaticReleaseSource,
        asset = new { name = BridgeReleaseClient.SetupFileName, sha256 = Convert.ToHexStringLower(SHA256.HashData(setup)), sizeBytes = setup.Length }
    });

    private static BridgeReleaseClient StaticReleaseClient(Func<string, HttpResponseMessage> respond, TimeProvider? clock = null) =>
        new(new ReleaseResponse(request =>
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri!.Host != "api.github.com" &&
                request.Headers.Authorization is null && !request.Headers.Contains("X-GitHub-Api-Version"),
                "A public static update used GitHub REST or sent private credentials.");
            return respond(request.RequestUri!.AbsoluteUri);
        }), NoReleaseCredential, new(StaticReleaseRepository, false), clock);

    private static HttpResponseMessage StaticReleaseBytes(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static async Task PublicStaticReleaseProtocol()
    {
        const string cdnSetup = "https://release-assets.githubusercontent.com/setup?signed=synthetic";
        var setup = "Synthetic static-channel Setup"u8.ToArray();
        var manifest = StaticReleaseManifest(StaticReleaseTag, setup);
        var requested = new List<string>();
        var setupRedirect = cdnSetup;
        var delivered = setup;
        using var client = StaticReleaseClient(url =>
        {
            requested.Add(url);
            return url switch
            {
                StaticReleaseIndex => StaticReleaseBytes(manifest),
                StaticReleaseSetup => Redirect(setupRedirect),
                cdnSetup => new(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new MemoryStream(delivered)) { Headers = { ContentLength = null } }
                },
                _ => throw new InvalidOperationException("The public static updater requested an unexpected URL.")
            };
        });

        var candidate = await client.FindLatestAsync() ?? throw new InvalidOperationException("The public static release was missing.");
        Check(candidate is { Tag: StaticReleaseTag, Version: "0.11.163", AssetId: 0, AppServer: null } &&
            candidate.FileName == BridgeReleaseClient.SetupFileName && candidate.SourceCommit == StaticReleaseSource &&
            candidate.Sha256 == Convert.ToHexStringLower(SHA256.HashData(setup)) && candidate.Length == setup.Length &&
            requested.SequenceEqual(new[] { StaticReleaseIndex }), "Static discovery did not return the exact verified release manifest.");

        var folder = Directory.CreateTempSubdirectory("codex-bridge-static-release-fixture-").FullName;
        var destination = Path.Combine(folder, BridgeReleaseClient.SetupFileName);
        try
        {
            await Fails(() => client.DownloadAsync(candidate with { AssetId = 2 }, destination), BridgeReleaseError.InvalidRelease);
            Check(requested.Count == 1, "A public download accepted a legacy API asset ID.");

            setupRedirect = "https://release-assets.githubusercontent.com.evil.invalid/setup";
            await Fails(() => client.DownloadAsync(candidate, destination), BridgeReleaseError.InvalidDownload);
            Check(requested[^1] == StaticReleaseSetup && Directory.GetFileSystemEntries(folder).Length == 0,
                "An untrusted static Setup redirect was followed or staged.");
            setupRedirect = cdnSetup;

            foreach (var invalidSetup in new[] { setup[..^1], new byte[setup.Length + 1], new byte[setup.Length] })
            {
                delivered = invalidSetup;
                await Fails(() => client.DownloadAsync(candidate, destination), BridgeReleaseError.InvalidDownload);
                Check(Directory.GetFileSystemEntries(folder).Length == 0, "Unverified static Setup bytes survived staging.");
            }

            delivered = setup;
            requested.Clear();
            await client.DownloadAsync(candidate, destination);
            Check(requested.SequenceEqual(new[] { StaticReleaseSetup, cdnSetup }) &&
                (await File.ReadAllBytesAsync(destination)).AsSpan().SequenceEqual(setup),
                "The static Setup was not verified from the configured repository and manifest tag.");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static async Task PublicStaticBootstrapProtocol()
    {
        const string cdnManifest = "https://objects.githubusercontent.com/manifest?signed=synthetic";
        var setup = "Synthetic bootstrap Setup"u8.ToArray();
        var manifest = StaticReleaseManifest(StaticReleaseTag, setup);
        var requested = new List<string>();
        using (var client = StaticReleaseClient(url =>
        {
            requested.Add(url);
            return url switch
            {
                StaticReleaseIndex => new(HttpStatusCode.NotFound),
                StaticReleaseBootstrap => Redirect(StaticReleaseTaggedManifest),
                StaticReleaseTaggedManifest => Redirect(cdnManifest),
                cdnManifest => StaticReleaseBytes(manifest),
                _ => throw new InvalidOperationException("The public bootstrap requested an unexpected URL.")
            };
        }))
        {
            Check(await client.FindLatestAsync() is { Tag: StaticReleaseTag, AssetId: 0 } &&
                requested.SequenceEqual(new[] { StaticReleaseIndex, StaticReleaseBootstrap, StaticReleaseTaggedManifest, cdnManifest }),
                "A missing static index did not fall back through the exact GitHub release paths.");
            manifest = StaticReleaseManifest("v0.11.164", setup);
            await Fails(() => client.FindLatestAsync(), BridgeReleaseError.InvalidRelease);
        }

        const string previewTag = "v0.11.164-preview.2";
        using (var preview = StaticReleaseClient(url => url == StaticReleaseIndex
            ? StaticReleaseBytes(StaticReleaseManifest(previewTag, setup))
            : throw new InvalidOperationException("A static preview triggered a bootstrap request.")))
            Check(await preview.FindLatestAsync() is { Tag: previewTag, AssetId: 0 }, "The static index refused a valid preview release.");

        foreach (var location in new[]
        {
            "http://github.com/" + StaticReleaseRepository + "/releases/download/" + StaticReleaseTag + "/bridge-release.json",
            "https://github.com/sample-owner/other-bridge/releases/download/" + StaticReleaseTag + "/bridge-release.json",
            StaticReleaseBase + "download/not-a-bridge-tag/bridge-release.json",
            StaticReleaseBase + "download/" + StaticReleaseTag + "/other.json"
        })
        {
            using var invalid = StaticReleaseClient(url => url switch
            {
                StaticReleaseIndex => new(HttpStatusCode.NotFound),
                StaticReleaseBootstrap => Redirect(location),
                _ => throw new InvalidOperationException("A public bootstrap followed an invalid redirect.")
            });
            await Fails(() => invalid.FindLatestAsync(), BridgeReleaseError.InvalidRelease);
        }

        requested.Clear();
        using (var missing = StaticReleaseClient(url =>
        {
            requested.Add(url);
            return new(HttpStatusCode.NotFound);
        }))
        {
            Check(await missing.FindLatestAsync() is null && requested.SequenceEqual(new[] { StaticReleaseIndex, StaticReleaseBootstrap }),
                "An absent public release did not end after a single anonymous bootstrap attempt.");
        }

        using var throttled = StaticReleaseClient(url => url == StaticReleaseIndex ? new(HttpStatusCode.TooManyRequests)
            : throw new InvalidOperationException("A rate-limited static request triggered a fallback."));
        await Fails(() => throttled.FindLatestAsync(), BridgeReleaseError.RateLimited);

        var json = Encoding.UTF8.GetString(manifest);
        var duplicateField = Encoding.UTF8.GetBytes(json.Replace("\"schema\":1", "\"schema\":1,\"schema\":1", StringComparison.Ordinal));
        var oversized = Encoding.UTF8.GetBytes(json.PadRight(65537));
        foreach (var invalidManifest in new[] { duplicateField, oversized })
        {
            using var malformed = StaticReleaseClient(url => url == StaticReleaseIndex ? StaticReleaseBytes(invalidManifest)
                : throw new InvalidOperationException("An invalid static index triggered a fallback."));
            await Fails(() => malformed.FindLatestAsync(), BridgeReleaseError.InvalidRelease);
        }
    }

    private static async Task PublicStaticDeadlineProtocol()
    {
        var clock = new UpdateCheckClock(requireSingleDeadline: true);
        using (var client = StaticReleaseClient(url =>
        {
            clock.Advance(TimeSpan.FromSeconds(url == StaticReleaseIndex ? 89 : 1));
            return url switch
            {
                StaticReleaseIndex => new(HttpStatusCode.NotFound),
                StaticReleaseBootstrap => Redirect(StaticReleaseTaggedManifest),
                _ => throw new InvalidOperationException("A timed-out bootstrap followed another redirect.")
            };
        }, clock))
            await Fails(() => client.FindLatestAsync(), BridgeReleaseError.Timeout);

        using var caller = new CancellationTokenSource();
        using var canceled = StaticReleaseClient(url => url switch
        {
            StaticReleaseIndex => new(HttpStatusCode.NotFound),
            StaticReleaseBootstrap => CancelAtBootstrap(),
            _ => throw new InvalidOperationException("A canceled bootstrap followed another redirect.")
        });
        try
        {
            await canceled.FindLatestAsync(caller.Token);
            throw new InvalidOperationException("Canceled public release discovery reported a successful result.");
        }
        catch (OperationCanceledException) when (caller.IsCancellationRequested) { }

        HttpResponseMessage CancelAtBootstrap()
        {
            caller.Cancel();
            return Redirect(StaticReleaseTaggedManifest);
        }
    }

    private static Task<string?> NoReleaseCredential(CancellationToken _) =>
        throw new InvalidOperationException("An anonymous or rate-limited update requested credentials.");

    private sealed class BrokenReleaseStream(int length, Exception failure) : MemoryStream(new byte[length])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(failure);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromException<int>(failure);
    }

    private sealed class ReleaseResponse(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Redirect(string value)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(value);
        return response;
    }

    private static async Task Fails(Func<Task> action, BridgeReleaseError expected)
    {
        try { await action(); }
        catch (BridgeReleaseException error) when (error.Error == expected) { return; }
        throw new InvalidOperationException("The Bridge update did not report the expected refusal.");
    }
}
