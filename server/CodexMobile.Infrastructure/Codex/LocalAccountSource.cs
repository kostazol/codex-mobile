using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

// These objects are PC-only infrastructure. In particular, they are not API
// contracts or records whose generated ToString would disclose credentials.
public sealed class NativeAuthSnapshot(JsonElement account, JsonElement requirements, JsonElement auth)
{
    [JsonIgnore] public JsonElement Account { get; } = account.Clone();
    [JsonIgnore] public JsonElement Requirements { get; } = requirements.Clone();
    [JsonIgnore] public JsonElement Auth { get; } = auth.Clone();
    public override string ToString() => nameof(NativeAuthSnapshot);
}

public sealed class AccountSnapshot(NativeAuthSnapshot value, string revision)
{
    [JsonIgnore] public NativeAuthSnapshot Value { get; } = value;
    [JsonIgnore] public string Revision { get; } = revision;
    public override string ToString() => nameof(AccountSnapshot);
}

public interface IManagedAuthReader : IAsyncDisposable
{
    Task<NativeAuthSnapshot> ReadAsync(bool refresh, CancellationToken cancellationToken);
}

public interface ILocalAccountSource
{
    // A non-secret namespace identifies the native executable and managed store.
    string CacheKey { get; }
    Task<string> RevisionAsync(CancellationToken cancellationToken);
    Task<AccountSnapshot> CredentialsAsync(bool refresh, CancellationToken cancellationToken);
}

/// <summary>Fingerprints managed state; only an owned native reader loads tokens.</summary>
public sealed class LocalAccountSource : ILocalAccountSource, IAsyncDisposable
{
    private readonly string file;
    private readonly Func<string> selectExecutable;
    private readonly Func<string, IManagedAuthReader> create;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private IManagedAuthReader? reader;
    private string? stamp;
    private string? readerExecutable;
    private int disposed;
    public string CacheKey { get; }

    public LocalAccountSource(string file, string executable, Func<IManagedAuthReader> create)
        : this(file, executable, () => executable, _ => create()) { }

    public LocalAccountSource(string file, string executable, Func<string> selectExecutable, Func<string, IManagedAuthReader> create)
    {
        if (!Path.IsPathFullyQualified(file) || !Path.IsPathFullyQualified(executable))
            throw new ArgumentException("Explicit absolute managed-state and native executable paths are required.");
        this.file = Path.GetFullPath(file); this.selectExecutable = selectExecutable; this.create = create;
        var identity = Path.GetFullPath(executable) + "\0" + this.file;
        if (OperatingSystem.IsWindows()) identity = identity.ToUpperInvariant();
        CacheKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    public async Task<string> RevisionAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        var bytes = new byte[256 * 1024 + 1];
        try
        {
            // Read sharing includes replacement/deletion: a Desktop sign-in may
            // atomically replace its managed file while we inspect the old one.
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if ((File.GetAttributes(file) & FileAttributes.Directory) != 0) throw new IOException();
            var size = 0;
            while (size < bytes.Length)
            {
                var count = await stream.ReadAsync(bytes.AsMemory(size), cancellationToken).ConfigureAwait(false);
                if (count == 0) break;
                size += count;
            }
            if (size == bytes.Length) throw new IOException();
            return Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, size)));
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException) { return "missing"; }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException)
        { throw AuthUnavailable(); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public async Task<AccountSnapshot> CredentialsAsync(bool refresh, CancellationToken cancellationToken)
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await gate.WaitAsync(canceled.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var executable = selectExecutable();
                var before = await RevisionAsync(canceled.Token).ConfigureAwait(false);
                if (reader is null || stamp != before || readerExecutable != executable)
                {
                    var retired = reader;
                    reader = null;
                    if (retired is not null) await retired.DisposeAsync().ConfigureAwait(false);
                    reader = create(executable);
                    stamp = before;
                    readerExecutable = executable;
                }
                var value = await reader.ReadAsync(refresh && attempt == 0, canceled.Token).ConfigureAwait(false);
                if (await RevisionAsync(canceled.Token).ConfigureAwait(false) == before && selectExecutable() == executable)
                    return new(value, before);
            }
            throw SourceChanged();
        }
        finally { gate.Release(); }
    }

    internal static ApiFault AuthUnavailable() => new(503, "codex_auth_unavailable", "The current PC sign-in could not be validated. Retry.", true);
    internal static ApiFault SourceChanged() => new(409, "source_changed", "The PC sign-in changed during authorization. Retry.", true);
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await lifetime.CancelAsync().ConfigureAwait(false);
        await gate.WaitAsync().ConfigureAwait(false);
        try { if (reader is not null) await reader.DisposeAsync().ConfigureAwait(false); reader = null; stamp = null; readerExecutable = null; }
        finally { gate.Release(); }
    }
}

public sealed class NativeLogin
{
    [JsonIgnore] public string AccessToken { get; }
    [JsonIgnore] public string ChatgptAccountId { get; }
    [JsonIgnore] public string? ChatgptPlanType { get; }
    [JsonIgnore] public double ExpiresAtMilliseconds { get; }
    private NativeLogin(string token, string accountId, string? plan, double expiresAt)
    { AccessToken = token; ChatgptAccountId = accountId; ChatgptPlanType = plan; ExpiresAtMilliseconds = expiresAt; }
    public override string ToString() => nameof(NativeLogin);

    public static NativeLogin Validate(NativeAuthSnapshot value, TimeProvider clock)
    {
        static string? Text(JsonElement node, string name) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;
        if (JsonSerializer.SerializeToUtf8Bytes(new { account = value.Account, requirements = value.Requirements, auth = value.Auth }, ApiJson.Wire).Length > 1024 * 1024 ||
            value.Account.ValueKind != JsonValueKind.Object || !value.Account.TryGetProperty("account", out var account) || Text(account, "type") != "chatgpt" ||
            Text(value.Auth, "authMethod") is not ("chatgpt" or "chatgptAuthTokens") || Text(value.Auth, "authToken") is not { } token)
            throw new ApiFault(503, "codex_account_missing", "Sign in to ChatGPT on this PC and retry.", true);
        try
        {
            if (!value.Account.TryGetProperty("workspaceRouting", out var routing) || Text(routing, "chatgptAccountId") is not { Length: > 0 and <= 512 } accountId) throw new JsonException();
            var segments = token.Split('.');
            if (segments.Length != 3) throw new JsonException();
            var payload = segments[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
            var decoded = Convert.FromBase64String(payload);
            try
            {
                using var document = JsonDocument.Parse(decoded);
                var claims = document.RootElement;
                if (!claims.TryGetProperty("https://api.openai.com/auth", out var native) || Text(native, "chatgpt_account_id") != accountId ||
                    !claims.TryGetProperty("exp", out var expiration) || expiration.ValueKind != JsonValueKind.Number || !expiration.TryGetDouble(out var seconds) ||
                    !double.IsFinite(seconds * 1000) || seconds * 1000 <= clock.GetUtcNow().ToUnixTimeMilliseconds()) throw new JsonException();
                return new(token, accountId, Text(account, "planType"), seconds * 1000);
            }
            finally { CryptographicOperations.ZeroMemory(decoded); }
        }
        catch (Exception failure) when (failure is JsonException or FormatException or InvalidOperationException) { throw LocalAccountSource.AuthUnavailable(); }
    }
}
