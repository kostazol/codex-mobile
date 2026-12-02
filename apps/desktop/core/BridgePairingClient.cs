using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using static CodexMobile.Host.BridgeLocalAdmin;

namespace CodexMobile.Host;

public enum BridgePairingError { InvalidOrigin, PublicUnavailable, PublicTls, PublicRoutes, PublicInternalRoute, BridgeNotReady, LocalOwner, EnrollmentUnavailable }

public sealed class BridgePairingException(BridgePairingError error) : IOException(error.ToString())
{
    public BridgePairingError Error { get; } = error;
}

public sealed class BridgePairingInvitation
{
    internal BridgePairingInvitation(string origin, string code, DateTimeOffset expiresAt, bool localIngressOnly)
    { Origin = origin; Code = code; ExpiresAt = expiresAt; LocalIngressOnly = localIngressOnly; }

    public string Origin { get; }
    public string Code { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool LocalIngressOnly { get; }
    public string Link => "codexmobile://pair?v=1&origin=" + Uri.EscapeDataString(Origin) + "&secret=" + Uri.EscapeDataString(Code);
}

/// <summary>Issues one short-lived invitation through the exact installed loopback Bridge.</summary>
public sealed class BridgePairingClient(HostSettings settings, string settingsFile, string bridgeExecutable)
{
    private const int MaximumResponseBytes = 8192;
    private static BridgePairingException Fail(BridgePairingError error) => new(error);

    public static string NormalizeOrigin(string value)
    {
        value = value.Trim();
        if (value.Length is < 9 or > 2048 || !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            value[8..].TrimEnd('/').Contains('/') || value.EndsWith("//", StringComparison.Ordinal) ||
            value.IndexOfAny(['?', '#', '@', '\\']) >= 0 || value.Any(char.IsWhiteSpace) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Host.Length == 0 || uri.Port <= 0 || uri.AbsolutePath != "/")
            throw Fail(BridgePairingError.InvalidOrigin);
        return uri.GetLeftPart(UriPartial.Authority);
    }

    public string? ReadConfiguredOrigin()
    {
        try
        {
            var descriptor = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsFile))!, "launch.json");
            using var data = ReadLocalFile(descriptor, 32768);
            var root = data.RootElement;
            if (Number(root, "schema") != 1 || !SamePath(Text(root, "settings"), settingsFile) ||
                !SamePath(Text(root, "stateDirectory"), settings.StateDirectory)) return null;
            return Text(root, "origin") is { Length: > 0 } value ? NormalizeOrigin(value) : null;
        }
        catch (Exception error) when (IsExpected(error)) { return null; }
    }

    public async Task<BridgePairingInvitation> IssueAsync(string address, CancellationToken ct = default)
    {
        var origin = NormalizeOrigin(address);
        var localIngressOnly = await CheckPublicIngressAsync(origin, ct).ConfigureAwait(false);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            using var local = await OpenAsync(settings, bridgeExecutable, requireReadySource: true,
                MaximumResponseBytes, deadline.Token).ConfigureAwait(false);
            using var readinessRequest = new HttpRequestMessage(HttpMethod.Get, "/internal/readiness");
            using var readiness = await local.SendAsync(readinessRequest, deadline.Token).ConfigureAwait(false);
            if (readiness.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable)) throw Fail(BridgePairingError.BridgeNotReady);
            using var health = await ReadBodyAsync(readiness, deadline.Token).ConfigureAwait(false);
            if (Text(health.RootElement, "source") != "ready" || Text(health.RootElement, "storage") != "ready")
                throw Fail(BridgePairingError.BridgeNotReady);
            using var enrollmentRequest = new HttpRequestMessage(HttpMethod.Post, "/internal/pair");
            using var issued = await local.SendAsync(enrollmentRequest, deadline.Token).ConfigureAwait(false);
            if (issued.StatusCode != HttpStatusCode.OK) throw Fail(BridgePairingError.EnrollmentUnavailable);
            using var enrollment = await ReadBodyAsync(issued, deadline.Token).ConfigureAwait(false);
            return ParseInvitation(origin, enrollment.RootElement, DateTimeOffset.UtcNow, localIngressOnly);
        }
        catch (BridgePairingException) { throw; }
        catch (BridgeLocalNotReadyException) { throw Fail(BridgePairingError.BridgeNotReady); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Fail(BridgePairingError.BridgeNotReady); }
        catch (Exception error) when (IsExpected(error)) { throw Fail(BridgePairingError.LocalOwner); }
    }

    private static HttpClient CreateClient(HttpMessageHandler handler) => new(handler, disposeHandler: false)
    { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = MaximumResponseBytes };

    private static async Task<bool> CheckPublicIngressAsync(string origin, CancellationToken ct)
    {
        var uri = new Uri(origin);
        var receivedPublicResponse = false;
        try
        {
            using var handler = OriginHandler(uri);
            using var client = CreateClient(handler);
            await VerifyPublicRoutesAsync(client, origin, ct, () => receivedPublicResponse = true).ConfigureAwait(false);
            return false;
        }
        catch (HttpRequestException error) when (!receivedPublicResponse && WasOriginConnectionFailure(error))
        { return await CheckLocalIngressAsync(uri, ct).ConfigureAwait(false); }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.SecureConnectionError)
        { throw Fail(BridgePairingError.PublicTls); }
        catch (BridgePairingException) { throw; }
        catch (JsonException) { throw Fail(BridgePairingError.PublicRoutes); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Fail(BridgePairingError.PublicUnavailable); }
        catch (Exception error) when (IsExpected(error)) { throw Fail(BridgePairingError.PublicUnavailable); }
    }

    private static async Task<bool> CheckLocalIngressAsync(Uri uri, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            foreach (var address in LocalIngressAddresses())
            {
                if (budget.IsCancellationRequested) break;
                using var probe = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                probe.CancelAfter(TimeSpan.FromSeconds(3));
                using var handler = OriginHandler(uri, address);
                using var client = CreateClient(handler);
                try
                {
                    await VerifyPublicRoutesAsync(client, uri.GetLeftPart(UriPartial.Authority), probe.Token).ConfigureAwait(false);
                    return true;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (Exception error) when (IsExpected(error)) { }
            }
        }
        catch (NetworkInformationException) { }
        ct.ThrowIfCancellationRequested();
        throw Fail(BridgePairingError.PublicUnavailable);
    }

    private static IEnumerable<IPAddress> LocalIngressAddresses()
    {
        yield return IPAddress.Loopback;
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .Where(address => !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.Any) &&
                !address.Equals(IPAddress.IPv6Any) && !address.IsIPv6Multicast)
            .Distinct().OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1);
        foreach (var address in addresses) yield return address;
        if (Socket.OSSupportsIPv6) yield return IPAddress.IPv6Loopback;
    }

    private sealed class OriginConnectionFailure : IOException;

    private static bool WasOriginConnectionFailure(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
            if (cause is OriginConnectionFailure) return true;
        return false;
    }

    // The HTTPS URI remains the same for either transport, so TLS still uses
    // its original SNI, hostname and Windows certificate trust.
    private static SocketsHttpHandler OriginHandler(Uri origin, IPAddress? localAddress = null) => new()
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        ConnectCallback = async (context, ct) =>
        {
            if (!string.Equals(context.DnsEndPoint.Host.Trim('[', ']'), origin.IdnHost.Trim('[', ']'), StringComparison.OrdinalIgnoreCase) ||
                context.DnsEndPoint.Port != origin.Port) throw Fail(BridgePairingError.PublicRoutes);

            var socket = localAddress is null ? new Socket(SocketType.Stream, ProtocolType.Tcp) :
                new Socket(localAddress.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            using var connection = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connection.CancelAfter(TimeSpan.FromSeconds(localAddress is null ? 4 : 2));
            try
            {
                EndPoint endpoint = localAddress is null ? context.DnsEndPoint : new IPEndPoint(localAddress, origin.Port);
                await socket.ConnectAsync(endpoint, connection.Token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { socket.Dispose(); throw new OriginConnectionFailure(); }
            catch (SocketException) { socket.Dispose(); throw new OriginConnectionFailure(); }
            catch { socket.Dispose(); throw; }
        }
    };

    internal static async Task VerifyPublicRoutesAsync(HttpClient client, string origin, CancellationToken ct, Action? responseReceived = null)
    {
        using var health = await client.GetAsync(origin + "/healthz", ct).ConfigureAwait(false);
        responseReceived?.Invoke();
        using var session = await client.GetAsync(origin + "/v1/session", ct).ConfigureAwait(false);
        using var local = await client.GetAsync(origin + "/internal/readiness",
            HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (local.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.NotFound)) throw Fail(BridgePairingError.PublicInternalRoute);
        if (health.StatusCode != HttpStatusCode.OK || session.StatusCode != HttpStatusCode.Unauthorized)
            throw Fail(BridgePairingError.PublicRoutes);
        using var healthData = await ReadBodyAsync(health, ct).ConfigureAwait(false);
        using var sessionData = await ReadBodyAsync(session, ct).ConfigureAwait(false);
        if (Field(healthData.RootElement, "ok").ValueKind != JsonValueKind.True || Number(healthData.RootElement, "apiVersion") != 1 ||
            Text(sessionData.RootElement, "error") != "unauthorized") throw Fail(BridgePairingError.PublicRoutes);
    }

    private static async Task<JsonDocument> ReadBodyAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), new JsonDocumentOptions { MaxDepth = 16 });

    internal static BridgePairingInvitation ParseInvitation(string origin, JsonElement data, DateTimeOffset now, bool localIngressOnly = false)
    {
        var code = Text(data, "secret");
        var expiry = Number(data, "expiresAt");
        var milliseconds = now.ToUnixTimeMilliseconds();
        if (code is not { Length: 43 } || code.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('-' or '_')) ||
            expiry <= milliseconds || expiry > milliseconds + 300_000)
            throw Fail(BridgePairingError.EnrollmentUnavailable);
        return new(origin, code, DateTimeOffset.FromUnixTimeMilliseconds(expiry), localIngressOnly);
    }

    private static JsonElement Field(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var property) ? property : default;
    private static string? Text(JsonElement value, string key) => Field(value, key) is { ValueKind: JsonValueKind.String } property ? property.GetString() : null;
    private static long Number(JsonElement value, string key) => Field(value, key) is { ValueKind: JsonValueKind.Number } property && property.TryGetInt64(out var number) ? number : 0;
}
