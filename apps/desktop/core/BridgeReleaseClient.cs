using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexMobile.Host;

public sealed record BridgeReleaseCandidate(string Version, string Tag, string SourceCommit, string FileName,
    string Sha256, long Length, long AssetId, AppServerCompatibility? AppServer = null);

public enum BridgeReleaseError
{
    AuthenticationRequired, Unavailable, InvalidRelease, InvalidDownload, DestinationUnavailable, Timeout, RateLimited
}
internal sealed record BridgeReleaseChannel(string Repository, bool AllowPrivateAccess);

internal static class BridgeUpdateHttp
{
    public static bool IsTimeout(Exception error)
    {
        for (Exception? detail = error; detail is not null; detail = detail.InnerException)
            if (detail is TimeoutException or SocketException { SocketErrorCode: SocketError.TimedOut })
                return true;
        return false;
    }

    public static bool IsRateLimited(HttpResponseMessage response, bool githubApi = true) =>
        response.StatusCode == HttpStatusCode.TooManyRequests ||
        githubApi && response.StatusCode == HttpStatusCode.Forbidden &&
            (response.Headers.RetryAfter is not null ||
             response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Any(value => value.Trim() == "0"));
}

public sealed class BridgeReleaseException(BridgeReleaseError error) : IOException(error.ToString())
{
    public BridgeReleaseError Error { get; } = error;
}

public sealed class BridgeReleaseClient : IDisposable
{
    public const string SetupFileName = "CodexMobileSetup.exe";
    private const string ChannelFileName = "bridge-update-channel.json";
    private const string ManifestFileName = "bridge-release.json";
    private const int PageSize = 30;
    private const int MaximumPages = 3;
    private const int MaximumJson = 2 * 1024 * 1024;
    private const int MaximumManifest = 65536;
    private const int MaximumSetup = 128 * 1024 * 1024;
    private const string JsonType = "application/vnd.github+json";
    private const string PublicJsonType = "application/json";
    private const string BinaryType = "application/octet-stream";
    private static readonly Regex RepositoryName = new(@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ReleaseTag = new(
        @"\Av(?<product>[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})(?:-preview\.(?<preview>[0-9]{1,5}))?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly HttpClient http;
    private readonly Func<CancellationToken, Task<string?>> credential;
    private readonly BridgeReleaseChannel? channel;
    private readonly Uri? apiRoot;
    private readonly TimeProvider clock;

    private sealed record Asset(long Id, string Name, long Length, string Sha256);
    private sealed record Release(string Tag, (Version Product, int Preview) Order, Asset Manifest, Asset Setup, Asset? AppServer);

    internal BridgeReleaseClient(HttpMessageHandler handler, Func<CancellationToken, Task<string?>> credential,
        BridgeReleaseChannel? channel, TimeProvider? timeProvider = null)
    {
        http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        this.credential = credential;
        this.channel = channel;
        clock = timeProvider ?? TimeProvider.System;
        if (channel is not null)
        {
            if (!ValidRepository(channel.Repository)) throw new ArgumentException("Invalid update repository.", nameof(channel));
            if (channel.AllowPrivateAccess) apiRoot = new Uri("https://api.github.com/repos/" + channel.Repository + "/");
        }
    }

    public static bool HasInstalledChannel => ReadInstalledChannel() is not null;

    public static BridgeReleaseClient CreateDefault()
    {
        var channel = ReadInstalledChannel();
        return new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxResponseHeadersLength = 32
        }, ct => channel is null ? Task.FromResult<string?>(null) : BridgeGitHubCredential.ReadAsync(channel.Repository, ct), channel);
    }

    private static BridgeReleaseChannel? ReadInstalledChannel()
    {
        try
        {
            var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, ChannelFileName));
            if (!file.Exists || file.Length is < 1 or > 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            using var stream = file.OpenRead();
            if (stream.Length is < 1 or > 1024) return null;
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4 });
            return ParseChannel(document.RootElement);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static BridgeReleaseChannel? ParseChannel(JsonElement value)
    {
        var visibility = Field(value, "private").ValueKind;
        return ExactFields(value, "schema", "repository", "private") && Number(value, "schema") == 1 &&
            String(value, "repository") is { } repository && ValidRepository(repository) &&
            visibility is JsonValueKind.True or JsonValueKind.False ? new(repository, visibility == JsonValueKind.True) : null;
    }

    private static bool ValidRepository(string value) => RepositoryName.IsMatch(value) &&
        !value.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && value[(value.IndexOf('/') + 1)..] is not ("." or "..");

    public static bool TryCompareVersions(string left, string right, out int comparison)
    {
        comparison = 0;
        if (VersionOrder("v" + left) is not { } a || VersionOrder("v" + right) is not { } b) return false;
        comparison = a.CompareTo(b);
        return true;
    }

    public async Task<BridgeReleaseCandidate?> FindLatestAsync(CancellationToken ct = default)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90), clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            if (channel is { AllowPrivateAccess: false })
                return await FindPublicReleaseAsync(channel.Repository, deadline.Token).ConfigureAwait(false);

            var token = await VerifyRepositoryAsync(deadline.Token).ConfigureAwait(false);

            Release? latest = null;
            for (var page = 1; page <= MaximumPages; page++)
            {
                using var index = await ReadJsonAsync(new Uri(apiRoot!, $"releases?per_page={PageSize}&page={page}"),
                    token, deadline.Token).ConfigureAwait(false);
                var rows = index.RootElement;
                if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > PageSize)
                    throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
                foreach (var row in rows.EnumerateArray())
                {
                    if (Field(row, "draft").ValueKind != JsonValueKind.False ||
                        String(row, "tag_name") is not { } tag || VersionOrder(tag) is not { } order ||
                        latest is not null && order.CompareTo(latest.Order) <= 0) continue;
                    var assets = Field(row, "assets");
                    if (assets.ValueKind != JsonValueKind.Array || !assets.EnumerateArray().Any(asset => String(asset, "name") == ManifestFileName))
                        continue;
                    latest = new(tag, order, RequireAsset(assets, ManifestFileName, MaximumManifest),
                        RequireAsset(assets, SetupFileName, MaximumSetup),
                        assets.EnumerateArray().Any(asset => String(asset, "name") == AppServerCompatibility.FileName)
                            ? RequireAsset(assets, AppServerCompatibility.FileName, AppServerCompatibility.MaximumBytes) : null);
                }
                if (rows.GetArrayLength() < PageSize) break;
            }

            deadline.Token.ThrowIfCancellationRequested();
            if (latest is null) return null;
            using var manifest = new MemoryStream((int)latest.Manifest.Length);
            await TransferAsync(latest.Manifest, token, manifest, deadline.Token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(manifest.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
            var candidate = ReadManifest(document.RootElement, latest.Setup.Id);
            if (candidate.Tag != latest.Tag || candidate.Length != latest.Setup.Length || candidate.Sha256 != latest.Setup.Sha256)
                throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
            deadline.Token.ThrowIfCancellationRequested();
            if (latest.AppServer is not { } native) return candidate;
            using var compatibility = new MemoryStream((int)native.Length);
            await TransferAsync(native, token, compatibility, deadline.Token).ConfigureAwait(false);
            using var nativeDocument = JsonDocument.Parse(compatibility.ToArray(), new JsonDocumentOptions { MaxDepth = 4 });
            var appServer = AppServerCompatibility.Parse(nativeDocument.RootElement)
                ?? throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
            deadline.Token.ThrowIfCancellationRequested();
            return candidate with { AppServer = appServer };
        }
        catch (OperationCanceledException error) when (!ct.IsCancellationRequested)
        { throw new BridgeReleaseException(timeout.IsCancellationRequested ? BridgeReleaseError.Timeout : NetworkError(error)); }
        catch (JsonException)
        { throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease); }
    }

    private async Task<BridgeReleaseCandidate?> FindPublicReleaseAsync(string repository, CancellationToken ct)
    {
        var index = new Uri($"https://raw.githubusercontent.com/{repository}/bridge-updates/{ManifestFileName}");
        using var response = await SendAsync(index, PublicJsonType, null, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotFound)
            return await ReadPublicManifestAsync(response, null, ct).ConfigureAwait(false);

        // The latest stable release asset bootstraps the channel before its first index publication.
        var latest = new Uri($"https://github.com/{repository}/releases/latest/download/{ManifestFileName}");
        using var bootstrap = await SendAsync(latest, PublicJsonType, null, ct).ConfigureAwait(false);
        if (bootstrap.StatusCode == HttpStatusCode.NotFound) return null;
        if (bootstrap.StatusCode != HttpStatusCode.Found)
            return await ReadPublicManifestAsync(bootstrap, null, ct).ConfigureAwait(false);

        var location = RedirectLocation(bootstrap, BridgeReleaseError.InvalidRelease, latest);
        if (location.Host != "github.com")
        {
            using var asset = await SendAsync(RequireAssetHost(location, BridgeReleaseError.InvalidRelease), BinaryType, null, ct).ConfigureAwait(false);
            return await ReadPublicManifestAsync(asset, null, ct).ConfigureAwait(false);
        }

        var prefix = $"/{repository}/releases/download/";
        var suffix = "/" + ManifestFileName;
        var path = location.AbsolutePath;
        if (location.Query.Length != 0 || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(suffix, StringComparison.Ordinal) || path.Length <= prefix.Length + suffix.Length)
            throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
        var tag = path[prefix.Length..^suffix.Length];
        if (VersionOrder(tag) is null)
            throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);

        using var tagged = await SendAsync(location, PublicJsonType, null, ct).ConfigureAwait(false);
        if (tagged.StatusCode != HttpStatusCode.Found)
            return await ReadPublicManifestAsync(tagged, tag, ct).ConfigureAwait(false);
        var assetLocation = RequireAssetHost(RedirectLocation(tagged, BridgeReleaseError.InvalidRelease), BridgeReleaseError.InvalidRelease);
        using var redirected = await SendAsync(assetLocation, BinaryType, null, ct).ConfigureAwait(false);
        return await ReadPublicManifestAsync(redirected, tag, ct).ConfigureAwait(false);
    }

    private static async Task<BridgeReleaseCandidate> ReadPublicManifestAsync(HttpResponseMessage response, string? expectedTag, CancellationToken ct)
    {
        RequireOk(response, githubApi: false);
        using var bytes = new MemoryStream();
        try { await CopyAsync(response, bytes, MaximumManifest, null, ct).ConfigureAwait(false); }
        catch (BridgeReleaseException error) when (error.Error == BridgeReleaseError.InvalidDownload)
        { throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease); }
        ct.ThrowIfCancellationRequested();
        using var document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        var candidate = ReadManifest(document.RootElement, 0);
        if (expectedTag is not null && candidate.Tag != expectedTag)
            throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
        return candidate;
    }

    internal static void ValidateSetupCandidate(BridgeReleaseCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.AssetId < 0 || candidate.Length is < 1 or > MaximumSetup || !Hex(candidate.Sha256, 64) ||
            candidate.FileName != SetupFileName || VersionOrder(candidate.Tag) is null || candidate.Version != candidate.Tag[1..] ||
            !Hex(candidate.SourceCommit, 40))
            throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
    }

    public async Task DownloadAsync(BridgeReleaseCandidate candidate, string destination, CancellationToken ct = default)
    {
        ValidateSetupCandidate(candidate);
        if (!Path.IsPathFullyQualified(destination) || Path.GetFileName(destination) != SetupFileName)
            throw new BridgeReleaseException(BridgeReleaseError.DestinationUnavailable);
        if (channel is null) throw new BridgeReleaseException(BridgeReleaseError.Unavailable);
        var publicChannel = !channel.AllowPrivateAccess;
        if (publicChannel != (candidate.AssetId == 0))
            throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4), clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var staging = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        var created = false;
        try
        {
            var parent = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            if (!parent.Exists) throw new BridgeReleaseException(BridgeReleaseError.DestinationUnavailable);
            for (var directory = parent; directory is not null; directory = directory.Parent)
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new BridgeReleaseException(BridgeReleaseError.DestinationUnavailable);
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new BridgeReleaseException(BridgeReleaseError.DestinationUnavailable);

            var token = publicChannel ? null : await VerifyRepositoryAsync(deadline.Token).ConfigureAwait(false);
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                var asset = new Asset(candidate.AssetId, candidate.FileName, candidate.Length, candidate.Sha256);
                if (publicChannel)
                {
                    var location = new Uri($"https://github.com/{channel.Repository}/releases/download/{candidate.Tag}/{SetupFileName}");
                    await TransferAssetAsync(location, asset, null, file, deadline.Token).ConfigureAwait(false);
                }
                else await TransferAsync(asset, token, file, deadline.Token).ConfigureAwait(false);
                await file.FlushAsync(deadline.Token).ConfigureAwait(false);
            }
            deadline.Token.ThrowIfCancellationRequested();
            File.Move(staging, destination);
            created = false;
        }
        catch (OperationCanceledException error) when (!ct.IsCancellationRequested)
        { throw new BridgeReleaseException(timeout.IsCancellationRequested ? BridgeReleaseError.Timeout : NetworkError(error)); }
        catch (Exception error) when (error is IOException and not BridgeReleaseException or UnauthorizedAccessException)
        { throw new BridgeReleaseException(BridgeReleaseError.DestinationUnavailable); }
        finally
        {
            if (created)
                try { File.Delete(staging); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task<string?> VerifyRepositoryAsync(CancellationToken ct)
    {
        if (channel is null || apiRoot is null) throw new BridgeReleaseException(BridgeReleaseError.Unavailable);
        var location = new Uri(apiRoot.AbsoluteUri.TrimEnd('/'));
        using var anonymous = await SendAsync(location, JsonType, null, ct).ConfigureAwait(false);
        if (anonymous.StatusCode == HttpStatusCode.OK)
        {
            using var repository = await ReadJsonAsync(anonymous, ct).ConfigureAwait(false);
            RequireRepository(repository.RootElement, channel, JsonValueKind.False);
            return null;
        }
        if (anonymous.StatusCode != HttpStatusCode.NotFound) RequireOk(anonymous);
        if (!channel.AllowPrivateAccess) throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);

        var token = await credential(ct).ConfigureAwait(false);
        if (!BridgeGitHubCredential.IsToken(token)) throw new BridgeReleaseException(BridgeReleaseError.AuthenticationRequired);
        using var authenticated = await ReadJsonAsync(location, token, ct).ConfigureAwait(false);
        RequireRepository(authenticated.RootElement, channel, JsonValueKind.True);
        return token;
    }

    private static void RequireRepository(JsonElement value, BridgeReleaseChannel channel, JsonValueKind visibility)
    {
        if (!string.Equals(String(value, "full_name"), channel.Repository, StringComparison.OrdinalIgnoreCase) ||
            Field(value, "private").ValueKind != visibility)
            throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
    }

    private async Task<JsonDocument> ReadJsonAsync(Uri location, string? token, CancellationToken ct)
    {
        using var response = await SendAsync(location, JsonType, token, ct).ConfigureAwait(false);
        return await ReadJsonAsync(response, ct).ConfigureAwait(false);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        RequireOk(response);
        using var output = new MemoryStream();
        await CopyAsync(response, output, MaximumJson, null, ct).ConfigureAwait(false);
        return JsonDocument.Parse(output.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
    }

    private Task TransferAsync(Asset asset, string? token, Stream target, CancellationToken ct) =>
        TransferAssetAsync(new Uri(apiRoot!, $"releases/assets/{asset.Id}"), asset, token, target, ct);

    private async Task TransferAssetAsync(Uri location, Asset asset, string? token, Stream target, CancellationToken ct)
    {
        using var response = await SendAsync(location, BinaryType, token, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Found)
        {
            await VerifyAssetAsync(response, asset, target, ct, githubApi: location.Host == "api.github.com").ConfigureAwait(false);
            return;
        }
        var redirectedLocation = RequireAssetHost(RedirectLocation(response, BridgeReleaseError.InvalidDownload), BridgeReleaseError.InvalidDownload);
        using var redirected = await SendAsync(redirectedLocation, BinaryType, null, ct).ConfigureAwait(false);
        await VerifyAssetAsync(redirected, asset, target, ct, githubApi: false).ConfigureAwait(false);
    }

    private static Uri RedirectLocation(HttpResponseMessage response, BridgeReleaseError error, Uri? relativeTo = null)
    {
        var location = response.Headers.Location;
        if (location is { IsAbsoluteUri: false } && relativeTo is not null)
            Uri.TryCreate(relativeTo, location, out location);
        if (location is not { IsAbsoluteUri: true } || location.Scheme != Uri.UriSchemeHttps ||
            !location.IsDefaultPort || location.UserInfo.Length != 0 || location.Fragment.Length != 0)
            throw new BridgeReleaseException(error);
        return location;
    }

    private static Uri RequireAssetHost(Uri location, BridgeReleaseError error)
    {
        if (location.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
            throw new BridgeReleaseException(error);
        return location;
    }

    private static async Task VerifyAssetAsync(HttpResponseMessage response, Asset asset, Stream target, CancellationToken ct,
        bool githubApi = true)
    {
        RequireOk(response, githubApi);
        if (response.Content.Headers.ContentLength is long length && length != asset.Length ||
            response.Content.Headers.ContentEncoding.Count != 0)
            throw new BridgeReleaseException(BridgeReleaseError.InvalidDownload);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var copied = await CopyAsync(response, target, asset.Length, hash, ct).ConfigureAwait(false);
        if (copied != asset.Length || Convert.ToHexStringLower(hash.GetHashAndReset()) != asset.Sha256)
            throw new BridgeReleaseException(BridgeReleaseError.InvalidDownload);
    }

    private async Task<HttpResponseMessage> SendAsync(Uri location, string accepts, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, location);
        request.Headers.UserAgent.ParseAdd("CodexMobileBridge/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accepts));
        if (location.Host == "api.github.com") request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                response.Dispose();
                ct.ThrowIfCancellationRequested();
            }
            return response;
        }
        catch (Exception error) when (IsTransportFailure(error)) { throw TransportFailure(error, ct); }
    }

    private static async Task<long> CopyAsync(HttpResponseMessage response, Stream target, long limit, IncrementalHash? hash, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > limit)
            throw new BridgeReleaseException(BridgeReleaseError.InvalidDownload);
        await using var stream = await OpenResponseStreamAsync(response, ct).ConfigureAwait(false);
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long total = 0;
            int count;
            while ((count = await ReadResponseAsync(stream, buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) != 0)
            {
                total += count;
                if (total > limit) throw new BridgeReleaseException(BridgeReleaseError.InvalidDownload);
                hash?.AppendData(buffer, 0, count);
                await target.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            }
            return total;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static async Task<Stream> OpenResponseStreamAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try { return await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false); }
        catch (Exception error) when (IsTransportFailure(error)) { throw TransportFailure(error, ct); }
    }

    private static async ValueTask<int> ReadResponseAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        try { return await stream.ReadAsync(buffer, ct).ConfigureAwait(false); }
        catch (Exception error) when (IsTransportFailure(error)) { throw TransportFailure(error, ct); }
    }

    private static bool IsTransportFailure(Exception error) =>
        error is HttpRequestException or SocketException or TimeoutException or IOException and not BridgeReleaseException;

    private static BridgeReleaseException TransportFailure(Exception error, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return new BridgeReleaseException(NetworkError(error));
    }

    private static BridgeReleaseError NetworkError(Exception error) =>
        BridgeUpdateHttp.IsTimeout(error) ? BridgeReleaseError.Timeout : BridgeReleaseError.Unavailable;

    private static void RequireOk(HttpResponseMessage response, bool githubApi = true)
    {
        if (response.StatusCode == HttpStatusCode.OK) return;
        if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout)
            throw new BridgeReleaseException(BridgeReleaseError.Timeout);
        if (BridgeUpdateHttp.IsRateLimited(response, githubApi))
            throw new BridgeReleaseException(BridgeReleaseError.RateLimited);
        throw new BridgeReleaseException(githubApi && (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            ? BridgeReleaseError.AuthenticationRequired : BridgeReleaseError.Unavailable);
    }

    private static Asset RequireAsset(JsonElement assets, string name, long maximum)
    {
        var matching = assets.EnumerateArray().Where(asset => String(asset, "name") == name).ToArray();
        if (matching.Length != 1) throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
        var row = matching[0];
        if (String(row, "state") != "uploaded" || Number(row, "id") is not long id || id <= 0 ||
            Number(row, "size") is not long length || length < 1 || length > maximum ||
            String(row, "digest") is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            !Hex(digest[7..], 64))
            throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
        return new(id, name, length, digest[7..]);
    }

    private static BridgeReleaseCandidate ReadManifest(JsonElement document, long assetId)
    {
        var asset = Field(document, "asset");
        if (!ExactFields(document, "schema", "kind", "platform", "version", "tag", "source", "asset") ||
            Number(document, "schema") != 1 || String(document, "kind") != "codex-mobile-bridge-release" ||
            String(document, "platform") != "win-x64" || String(document, "tag") is not { } tag ||
            String(document, "version") is not { } version || String(document, "source") is not { } source ||
            !ExactFields(asset, "name", "sha256", "sizeBytes") || String(asset, "name") is not { } name ||
            String(asset, "sha256") is not { } digest || Number(asset, "sizeBytes") is not { } length)
            throw new BridgeReleaseException(BridgeReleaseError.InvalidRelease);
        var candidate = new BridgeReleaseCandidate(version, tag, source, name, digest, length, assetId);
        ValidateSetupCandidate(candidate);
        return candidate;
    }

    private static (Version Product, int Preview)? VersionOrder(string tag)
    {
        if (tag.Length > 31) return null;
        var match = ReleaseTag.Match(tag);
        if (!match.Success || !Version.TryParse(match.Groups["product"].Value, out var version)) return null;
        var preview = match.Groups["preview"].Value;
        return preview.Length == 0 ? (version, int.MaxValue) : int.TryParse(preview, out var value) && value > 0 ? (version, value) : null;
    }

    private static bool ExactFields(JsonElement document, params string[] names) =>
        document.ValueKind == JsonValueKind.Object &&
        document.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal));

    private static bool Hex(string value, int length) =>
        value.Length == length && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static JsonElement Field(JsonElement document, string name) =>
        document.ValueKind == JsonValueKind.Object && document.TryGetProperty(name, out var value) ? value : default;
    private static string? String(JsonElement document, string name) =>
        Field(document, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static long? Number(JsonElement document, string name) =>
        Field(document, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : null;

    public void Dispose() => http.Dispose();
}
