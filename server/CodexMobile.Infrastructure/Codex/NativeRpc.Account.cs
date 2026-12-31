using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Infrastructure.Codex;

public enum NativeRpcMode { Shared, ManagedAccountReader }

public sealed partial class NativeRpc
{
    private const string AccountRefreshMethod = "account/chatgptAuthTokens/refresh";
    private long nextServerRequest;

    /// <summary>Local proxies follow this PC; remote shared connections own their login.</summary>
    public async Task SynchronizeAccountAsync(CancellationToken cancellationToken)
    {
        if (LocalCodexLbOnly || localAccount is null || mode != NativeRpcMode.Shared) return;
        var connection = await ConnectedAsync(cancellationToken).ConfigureAwait(false);
        if (localCodexLb is { FollowAccountMode: true })
            await ReadAccountAsync(connection, cancellationToken).ConfigureAwait(false);
        else
            await SynchronizeAccountAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    // All waiters must know whether this check involved credentials, including
    // a token refresh that leaves the on-disk account revision unchanged.
    private async Task<bool> SynchronizeAccountAsync(Connection connection, CancellationToken cancellationToken)
    {
        Task<bool> task;
        lock (lifecycle)
        {
            AssertCurrent(connection);
            if (connection.AccountSync is null)
            {
                connection.AccountSync = Task.Run(() => SynchronizeAccountCoreAsync(connection));
                _ = connection.AccountSync.ContinueWith(failed => _ = failed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            task = connection.AccountSync;
        }
        try { return await task.WaitAsync(cancellationToken).ConfigureAwait(false); }
        finally { lock (lifecycle) if (ReferenceEquals(connection.AccountSync, task) && task.IsCompleted) connection.AccountSync = null; }
    }

    private async Task<bool> SynchronizeAccountCoreAsync(Connection connection)
    {
        var source = localAccount!.Source;
        try
        {
            lock (lifecycle) { AssertCurrent(connection); phase = "account-sync"; }
            var stamp = await source.RevisionAsync(connection.Abort.Token).ConfigureAwait(false);
            AssertCurrent(connection);
            var refresh = stamp == connection.AccountRevision && clock.GetUtcNow().ToUnixTimeMilliseconds() >= connection.RefreshAfter;
            if (stamp == connection.AccountRevision && !refresh) return false;
            var snapshot = await source.CredentialsAsync(refresh, connection.Abort.Token).ConfigureAwait(false);
            var credential = NativeLogin.Validate(snapshot.Value, clock);
            AssertCurrent(connection);
            var currentAuth = await DispatchAsync(connection, "getAuthStatus", new { includeToken = true, refreshToken = false }, false, connection.Abort.Token, admission: Admission.Identity).ConfigureAwait(false);
            if (await source.RevisionAsync(connection.Abort.Token).ConfigureAwait(false) != snapshot.Revision) throw LocalAccountSource.SourceChanged();
            AssertCurrent(connection);
            if (!currentAuth.TryGetProperty("authToken", out var token) || token.ValueKind != JsonValueKind.String || token.GetString() != credential.AccessToken)
            {
                await DispatchAsync(connection, "account/login/start", LoginParameters(credential, true), true, connection.Abort.Token, admission: Admission.Identity).ConfigureAwait(false);
                var confirmed = await DispatchAsync(connection, "account/read", new { refreshToken = false }, false, connection.Abort.Token, admission: Admission.Identity).ConfigureAwait(false);
                if (!confirmed.TryGetProperty("workspaceRouting", out var routing) || routing.ValueKind != JsonValueKind.Object ||
                    !routing.TryGetProperty("chatgptAccountId", out var selected) || selected.ValueKind != JsonValueKind.String || selected.GetString() != credential.ChatgptAccountId)
                    throw LocalAccountSource.AuthUnavailable();
            }
            if (await source.RevisionAsync(connection.Abort.Token).ConfigureAwait(false) != snapshot.Revision) throw LocalAccountSource.SourceChanged();
            lock (lifecycle)
            {
                AssertCurrent(connection);
                connection.AccountRevision = snapshot.Revision;
                connection.RefreshAfter = credential.ExpiresAtMilliseconds - 60000;
            }
            return true;
        }
        catch (OperationCanceledException) when (connection.Abort.IsCancellationRequested) { throw Unavailable(); }
        finally
        {
            lock (lifecycle)
            {
                // Completion owns the slot even if every caller canceled its
                // wait. A retired task must not swallow the next account change.
                connection.AccountSync = null;
                if (!closed && ReferenceEquals(current, connection)) phase = "ready";
            }
        }
    }

    private void AssertCurrent(Connection connection)
    {
        lock (lifecycle) if (closed || !ReferenceEquals(current, connection) || connection.Abort.IsCancellationRequested) throw Unavailable();
    }

    // Fixed native-only operations. There is deliberately no public arbitrary
    // method or credential endpoint, nor a credential method in ReadMethods.
    internal async Task<NativeAuthSnapshot> ManagedAuthAsync(bool refresh, CancellationToken cancellationToken)
    {
        if (mode != NativeRpcMode.ManagedAccountReader || localCodexLb is not null) throw new InvalidOperationException("A managed sign-in reader is required.");
        var connection = await ConnectedAsync(cancellationToken).ConfigureAwait(false);
        if (refresh) await DispatchAsync(connection, "account/read", new { refreshToken = true }, false, cancellationToken).ConfigureAwait(false);
        var account = DispatchAsync(connection, "account/read", new { refreshToken = false }, false, cancellationToken);
        var requirements = DispatchAsync(connection, "configRequirements/read", new { }, false, cancellationToken);
        var auth = DispatchAsync(connection, "getAuthStatus", new { includeToken = true, refreshToken = false }, false, cancellationToken);
        await Task.WhenAll(account, requirements, auth).ConfigureAwait(false);
        AssertCurrent(connection);
        return new(await account.ConfigureAwait(false), await requirements.ConfigureAwait(false), await auth.ConfigureAwait(false));
    }

    private void StartServerRequest(Connection connection, string method, JsonElement id, JsonElement? parameters)
    {
        lock (lifecycle)
        {
            AssertCurrent(connection);
            if (connection.ServerRequests.Count >= 16) throw new ApiFault(503, "source_busy", "Too many native requests are pending.", true);
            var key = Interlocked.Increment(ref nextServerRequest);
            // Publish the task before it can remove itself, including a
            // synchronously failing refresh source.
            var task = Task.Run(async () =>
            {
                try { await HandleServerRequestAsync(connection, method, id, parameters).ConfigureAwait(false); }
                finally { lock (lifecycle) connection.ServerRequests.TryRemove(key, out _); }
            });
            connection.ServerRequests.TryAdd(key, task);
        }
    }

    private async Task HandleServerRequestAsync(Connection connection, string method, JsonElement id, JsonElement? parameters)
    {
        object reply;
        var returnsCredentials = false;
        try
        {
            if (UsesLocalCodexLb(connection) || localAccount is null || mode != NativeRpcMode.Shared || method != AccountRefreshMethod ||
                id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number) || id.GetRawText().Length > 128) throw LocalAccountSource.AuthUnavailable();
            string? previous = null;
            if (parameters is { } input)
            {
                if (input.ValueKind != JsonValueKind.Object) throw LocalAccountSource.AuthUnavailable();
                if (input.TryGetProperty("previousAccountId", out var previousNode) && previousNode.ValueKind != JsonValueKind.Null)
                {
                    if (previousNode.ValueKind != JsonValueKind.String || previousNode.GetString() is not { Length: > 0 and <= 512 } value) throw LocalAccountSource.AuthUnavailable();
                    previous = value;
                }
            }
            var snapshot = await localAccount.Refreshes.GetAsync(localAccount.Source, id, previous, connection.Abort.Token).ConfigureAwait(false);
            var credential = NativeLogin.Validate(snapshot.Value, clock);
            if (await localAccount.Source.RevisionAsync(connection.Abort.Token).ConfigureAwait(false) != snapshot.Revision || previous is not null && previous != credential.ChatgptAccountId) throw LocalAccountSource.SourceChanged();
            reply = new { id, result = LoginParameters(credential, false) };
            returnsCredentials = true;
        }
        catch { reply = new { id, error = new { code = -32000, message = "PC sign-in changed or is unavailable; refresh the source before retrying." } }; }
        try
        {
            await WriteAsync(connection, JsonSerializer.SerializeToUtf8Bytes(reply, ApiJson.Wire), connection.Abort.Token, () =>
            {
                AssertCurrent(connection);
                if (returnsCredentials && UsesLocalCodexLb(connection)) throw LocalAccountSource.SourceChanged();
            }).ConfigureAwait(false);
        }
        catch { /* a retired generation must never answer on its replacement */ }
    }

    private static Dictionary<string, object> LoginParameters(NativeLogin login, bool includeType)
    {
        var result = new Dictionary<string, object> { ["accessToken"] = login.AccessToken, ["chatgptAccountId"] = login.ChatgptAccountId };
        if (includeType) result["type"] = "chatgptAuthTokens";
        if (login.ChatgptPlanType is not null) result["chatgptPlanType"] = login.ChatgptPlanType;
        return result;
    }

    public async Task<string> IdentityAsync(CancellationToken cancellationToken) => (await ReadAccountAsync(cancellationToken).ConfigureAwait(false)).Epoch;

    public async Task<NativeAccountObservation> ReadAccountAsync(CancellationToken cancellationToken)
    {
        var connection = await ConnectedAsync(cancellationToken).ConfigureAwait(false);
        return await ReadAccountAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    private async Task<NativeAccountObservation> ReadAccountAsync(Connection connection, CancellationToken cancellationToken)
    {
        if (LocalCodexLbOnly) return await ReadLocalCodexLbAsync(connection, cancellationToken).ConfigureAwait(false);
        Task<JsonElement> ReadNativeAccount(Admission admission) =>
            DispatchAsync(connection, "account/read", new { refreshToken = false }, false, cancellationToken, admission: admission);

        // A signed-out provider may coexist with a retained OAuth file. Select
        // authority from the active App Server before reading or applying tokens.
        JsonElement account = default;
        if (localCodexLb is { FollowAccountMode: true })
        {
            account = await ReadNativeAccount(Admission.IdentityRead).ConfigureAwait(false);
            if (IsAccountlessProvider(account))
                return await ReadLocalCodexLbAsync(connection, cancellationToken, Admission.Identity).ConfigureAwait(false);
        }

        var synchronized = localAccount is not null && mode == NativeRpcMode.Shared &&
            await SynchronizeAccountAsync(connection, cancellationToken).ConfigureAwait(false);
        // A transition of the managed credentials must complete its own confirmation.
        if (synchronized || account.ValueKind == JsonValueKind.Undefined)
            account = await ReadNativeAccount(synchronized ? Admission.Identity : Admission.IdentityRead).ConfigureAwait(false);
        if (localAccount is not null && await localAccount.Source.RevisionAsync(cancellationToken).ConfigureAwait(false) != connection.AccountRevision)
            throw LocalAccountSource.SourceChanged();
        var selectedAccount = AccountIdentity(account);
        return ObserveAccount(connection, selectedAccount.Epoch, selectedAccount.AccountId, providerOnly: false);
    }

    private NativeAccountObservation ObserveAccount(Connection connection, string epoch, string? accountId, bool providerOnly, Uri? codexLbBaseUri = null)
    {
        AccountRoute route;
        lock (lifecycle)
        {
            AssertCurrent(connection);
            var prior = connection.AccountRoute;
            if (prior is not null && prior.Epoch == epoch && prior.ProviderOnly == providerOnly)
                route = prior;
            else
            {
                route = new(epoch, providerOnly);
                Volatile.Write(ref connection.AccountRoute, route);
                if (providerOnly) connection.AccountRevision = null;
            }
        }
        return new(epoch, accountId, connection.Generation, () =>
        {
            var state = CaptureState();
            return state.Available && state.Generation == connection.Generation &&
                ReferenceEquals(Volatile.Read(ref connection.AccountRoute), route);
        })
        {
            VerifiedLocalCodexLb = providerOnly,
            CodexLbBaseUri = codexLbBaseUri,
            AllProviderCatalog = connection.LocalCodexLbHomeVerified && localCodexLb is { FollowAccountMode: true }
                && (providerOnly || !string.IsNullOrEmpty(accountId))
        };
    }
    internal static (string Epoch, string? AccountId) AccountIdentity(JsonElement account)
    {
        if (!account.TryGetProperty("account", out var identity) || identity.ValueKind != JsonValueKind.Object)
            throw new ApiFault(503, "codex_account_missing", "Sign in to Codex on this PC before using mobile access.", true);
        static JsonNode? Text(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? JsonValue.Create(element.GetString()) : null;
        var id = Text(identity, "id"); var email = Text(identity, "email");
        if (id is null && email is null) throw new ApiFault(503, "codex_identity_unavailable", "The Codex account has no audited stable identity.", true);
        var value = new JsonObject();
        if (Text(identity, "type") is { } type) value["type"] = type;
        var selected = account.TryGetProperty("workspaceRouting", out var routing) ? Text(routing, "chatgptAccountId") : null;
        if ((selected ?? id) is { } stable) value["id"] = stable;
        if (email is not null) value["email"] = email;
        var epoch = LegacyJson.Revision(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
        return (epoch, (selected ?? id)?.GetValue<string>());
    }
}
