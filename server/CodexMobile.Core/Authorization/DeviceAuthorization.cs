using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Authorization;

/// <summary>Permanent host/device credentials, independent of the current Codex login.</summary>
public sealed class DeviceAuthorization(IPrivateDocuments documents, TimeProvider clock, TimeProvider? rateClock = null)
{
    public const long PermanentDeviceExpiry = 253402300799999;
    public const long AccessLifetimeMs = 300000;
    public const long EnrollmentLifetimeMs = 300000;
    public const int RateWindowMs = 60000;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> denied = new(StringComparer.Ordinal);
    private readonly byte[] unrecognizedAddressProofKey = RandomNumberGenerator.GetBytes(32);
    private readonly Dictionary<string, CachedSession> replies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RateWindow> rates = new(StringComparer.Ordinal);
    private readonly object replyLock = new(), rateLock = new();
    private AuthorizationState? current;
    private sealed record CachedSession(string Hash, long ExpiresAt, DeviceSession Session);
    private sealed record RateWindow(int Count, long Until);
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private AuthorizationState State => Volatile.Read(ref current) ?? throw new InvalidOperationException("Authorization is not initialized.");
    public HostIdentity Identity => new(1, State.ServerId, State.AccountEpoch);
    public string SourceEpoch => State.SourceEpoch ?? State.AccountEpoch;
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Token() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static bool Digest(string value) => value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool SameHash(string first, string second) => Digest(first) && Digest(second) && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(first), Convert.FromHexString(second));

    public async Task InitializeAsync(string? sourceEpoch = null, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var bytes = await documents.ReadAsync("devices.json", 1024 * 1024, cancellationToken).ConfigureAwait(false);
            var next = bytes is null ? new AuthorizationState(1, Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), [], [], sourceEpoch)
                : JsonSerializer.Deserialize<AuthorizationState>(bytes, ApiJson.Wire) ?? throw new InvalidDataException("Invalid authorization state.");
            ValidateState(next);
            next = next with { Devices = next.Devices.Select(device => device.Revoked ? device : device with { RefreshExpiresAt = PermanentDeviceExpiry }).ToArray() };
            await SaveAsync(next, cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private static void ValidateState(AuthorizationState state)
    {
        static bool Identifier(string value) => !string.IsNullOrEmpty(value);
        static bool Timestamp(long value) => value is >= 0 and <= 9007199254740991;
        if (state.Schema != 1 || !Identifier(state.ServerId) || !Identifier(state.AccountEpoch) || state.SourceEpoch is not null && !Identifier(state.SourceEpoch)
            || state.Devices is null || state.Enrollments is null
            || state.Devices.Any(d => d is null || !Identifier(d.Id) || d.Name is null || !Digest(d.AccessHash) || !Digest(d.RefreshHash) || !Timestamp(d.AccessExpiresAt) || !Timestamp(d.RefreshExpiresAt))
            || state.Enrollments.Any(e => e is null || !Digest(e.Hash) || !Timestamp(e.ExpiresAt)))
            throw new InvalidDataException("Unsupported or invalid authorization state; preserve it for explicit recovery.");
    }
    private async Task SaveAsync(AuthorizationState next, CancellationToken cancellationToken)
    {
        try { await documents.WriteAsync("devices.json", JsonSerializer.SerializeToUtf8Bytes(next, ApiJson.Wire), cancellationToken).ConfigureAwait(false); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        { throw new ApiFault(503, "auth_storage_unavailable", "The PC could not save device authorization. Check disk storage and retry. Existing pairing keys were kept.", true, failure); }
        Volatile.Write(ref current, next);
    }
    public async Task SetSourceEpochAsync(string epoch, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(epoch)) throw new ArgumentException("Source epoch is required.", nameof(epoch));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { if (State.SourceEpoch != epoch) await SaveAsync(State with { SourceEpoch = epoch }, cancellationToken).ConfigureAwait(false); }
        finally { gate.Release(); }
    }
    public void Rate(string key, int maximum = 10)
    {
        lock (rateLock)
        {
            var now = (rateClock ?? clock).GetUtcNow().ToUnixTimeMilliseconds();
            foreach (var expired in rates.Where(row => row.Value.Until <= now).Select(row => row.Key).ToArray()) rates.Remove(expired);
            var previous = rates.GetValueOrDefault(key) ?? new RateWindow(0, now + RateWindowMs);
            var next = previous with { Count = previous.Count + 1 }; rates[key] = next;
            if (next.Count > maximum) throw new ApiFault(429, "rate_limited", "Wait one minute before retrying.", true);
        }
    }
    private bool Available(DeviceRecord device) => !device.Revoked && !denied.ContainsKey(device.Id);
    public string Authorize(string? accessToken)
    {
        if (string.IsNullOrEmpty(accessToken)) throw new ApiFault(401, "unauthorized", "A valid device access token is required.");
        var digest = Hash(accessToken); var device = State.Devices.FirstOrDefault(d => SameHash(d.AccessHash, digest));
        if (device is null) throw new ApiFault(401, "unauthorized", "A valid device access token is required.");
        if (!Available(device)) throw new ApiFault(401, "device_revoked", "This device was explicitly revoked. Pair again to restore access.");
        if (device.AccessExpiresAt <= Now) throw new ApiFault(401, "access_expired", "Refresh the device access token.");
        return device.Id;
    }
    private DeviceSession? Cached(string operation, string requestHash)
    {
        lock (replyLock)
        {
            foreach (var expired in replies.Where(row => row.Value.ExpiresAt <= Now).Select(row => row.Key).ToArray()) replies.Remove(expired);
            if (!replies.TryGetValue(operation, out var reply)) return null;
            if (!SameHash(reply.Hash, requestHash)) throw new ApiFault(409, "operation_conflict", "Operation ID was already used with different input.");
            return State.Devices.Any(d => d.Id == reply.Session.DeviceId && Available(d) && SameHash(d.AccessHash, Hash(reply.Session.AccessToken)) && d.AccessExpiresAt > Now) ? reply.Session : null;
        }
    }
    private void Remember(string operation, string requestHash, DeviceSession session)
    {
        lock (replyLock)
        {
            if (replies.Count >= 256) replies.Remove(replies.Keys.First());
            replies[operation] = new(requestHash, Now + 30000, session);
        }
    }
    private static string PairHash(PairRequest request) => Hash(JsonSerializer.Serialize(new[] { request.Secret, request.DeviceName }, ApiJson.Wire));
    public void AdmitPair(string peer, PairRequest request)
    {
        DeviceSession? prior;
        try { prior = Cached("pair:" + request.OperationId, PairHash(request)); }
        catch (ApiFault) { Rate("login-failed:" + peer); throw; }
        if (prior is not null) { Rate("login-device:" + prior.DeviceId); return; }
        var key = Hash(request.Secret);
        if (!State.Enrollments.Any(e => SameHash(e.Hash, key) && e.ExpiresAt > Now))
        { Rate("login-failed:" + peer); throw new ApiFault(401, "enrollment_invalid", "Registration secret is invalid, used or expired."); }
        Rate("login-enrollment:" + key);
    }
    public void AdmitRefresh(string peer, RefreshRequest request)
    {
        var key = Hash(request.RefreshToken); DeviceSession? prior;
        try { prior = Cached("refresh:" + request.OperationId, key); }
        catch (ApiFault) { Rate("login-failed:" + peer); throw; }
        if (prior is not null) { Rate("login-device:" + prior.DeviceId); return; }
        var device = State.Devices.FirstOrDefault(d => SameHash(d.RefreshHash, key));
        if (device is null) { Rate("login-failed:" + peer); throw new ApiFault(401, "refresh_invalid", "The server does not recognize this device credential."); }
        if (!Available(device)) throw new ApiFault(401, "device_revoked", "This device was explicitly revoked. Pair again to restore access.");
        Rate("login-device:" + device.Id);
    }
    public async Task<Enrollment> EnrollmentAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secret = Token(); var until = Now + EnrollmentLifetimeMs;
            var enrollments = State.Enrollments.Where(e => e.ExpiresAt > Now).TakeLast(3).Append(new EnrollmentRecord(Hash(secret), until)).ToArray();
            await SaveAsync(State with { Enrollments = enrollments }, cancellationToken).ConfigureAwait(false);
            return new(secret, until);
        }
        finally { gate.Release(); }
    }
    private (DeviceRecord Device, DeviceSession Session) Issue(DeviceRecord device, string refreshToken, Identity identity)
    {
        var access = Token(); var issued = device with { AccessHash = Hash(access), AccessExpiresAt = Now + AccessLifetimeMs };
        return (issued, new(1, identity.ServerId, identity.AccountEpoch, identity.Capabilities, issued.Id, access, refreshToken, issued.AccessExpiresAt, issued.RefreshExpiresAt));
    }
    public async Task<DeviceSession> PairAsync(PairRequest request, Identity identity, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var hash = PairHash(request); var operation = "pair:" + request.OperationId;
            var previous = Cached(operation, hash); if (previous is not null) return previous;
            var enrollmentHash = Hash(request.Secret);
            var enrollment = State.Enrollments.FirstOrDefault(e => SameHash(e.Hash, enrollmentHash) && e.ExpiresAt > Now)
                ?? throw new ApiFault(401, "enrollment_invalid", "Registration secret is invalid, used or expired.");
            var devices = State.Devices.Where(d => !d.Revoked).ToArray();
            if (devices.Length >= 32) throw new ApiFault(409, "device_limit", "Revoke an unused device on the PC first.");
            var refresh = Token(); var device = new DeviceRecord(Guid.NewGuid().ToString(), request.DeviceName, "", Hash(refresh), 0, PermanentDeviceExpiry, false);
            var issued = Issue(device, refresh, identity);
            await SaveAsync(State with { Devices = [.. devices, issued.Device], Enrollments = State.Enrollments.Where(e => !ReferenceEquals(e, enrollment)).ToArray() }, cancellationToken).ConfigureAwait(false);
            Remember(operation, hash, issued.Session); return issued.Session;
        }
        finally { gate.Release(); }
    }
    public async Task<DeviceSession> RefreshAsync(RefreshRequest request, Identity identity, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var hash = Hash(request.RefreshToken); var operation = "refresh:" + request.OperationId;
            var previous = Cached(operation, hash); if (previous is not null) return previous;
            var device = State.Devices.FirstOrDefault(d => SameHash(d.RefreshHash, hash))
                ?? throw new ApiFault(401, "refresh_invalid", "The server does not recognize this device credential.");
            if (!Available(device)) throw new ApiFault(401, "device_revoked", "This device was explicitly revoked. Pair again to restore access.");
            var issued = Issue(device, request.RefreshToken, identity);
            await SaveAsync(State with { Devices = State.Devices.Select(d => d.Id == device.Id ? issued.Device : d).ToArray() }, cancellationToken).ConfigureAwait(false);
            Remember(operation, hash, issued.Session); return issued.Session;
        }
        finally { gate.Release(); }
    }

    public AddressProof ProveAddress(AddressProofRequest request, string configuredOrigin)
    {
        var state = State;
        var device = state.Devices.FirstOrDefault(value => value.Id == request.DeviceId && Available(value));
        // Keep the response shape the same for unknown and revoked devices.
        var key = device is null ? unrecognizedAddressProofKey : Convert.FromHexString(device.RefreshHash);
        try
        {
            var message = string.Join('\n', "codex-mobile/address-proof/v1", configuredOrigin, state.ServerId,
                state.AccountEpoch, request.DeviceId, request.Challenge);
            return new(Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message))));
        }
        finally
        {
            if (device is not null) CryptographicOperations.ZeroMemory(key);
        }
    }

    public DeviceInfo[] Devices() => State.Devices.Where(Available).Select(d => new DeviceInfo(d.Id, d.Name, d.RefreshExpiresAt)).ToArray();
    public async Task RevokeAsync(string id, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var next = State with { Devices = State.Devices.Select(d => d.Id == id ? d with { Revoked = true } : d).ToArray() };
            if (State.Devices.Any(d => d.Id == id)) denied[id] = 0;
            await SaveAsync(next, cancellationToken).ConfigureAwait(false); denied.TryRemove(id, out _);
        }
        finally { gate.Release(); }
    }
}
