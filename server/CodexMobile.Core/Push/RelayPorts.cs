namespace CodexMobile.Core.Push;

public enum PushDelivery { Accepted, Invalid, Retry }
public interface IPushTransport
{
    Task<PushDelivery> SendAsync(string token, IReadOnlyDictionary<string, string> data, CancellationToken ct);
}
public sealed class FcmFailure(string stage, int status, bool rejected = false, Exception? inner = null) : Exception("Firebase operation failed.", inner)
{
    public string Stage { get; } = stage;
    public int Status { get; } = status;
    public bool Rejected { get; } = stage == "authorization" || rejected;
}
public sealed class RelayStorageFailure() : IOException("Push storage is unavailable.");
public sealed record RelayBinding(string Id, string Host, string Token, long Updated);
public sealed record RelayChallenge(string Token, string Proof);
public sealed record RelayDelivery(string Digest, string State);

/// <summary>Atomic durable statements; no transport call is made while a DB transaction is held.</summary>
public interface IRelayStore
{
    Task<long> IncrementRateAsync(string id, long expires, CancellationToken ct);
    Task<bool> ReserveRequestAsync(string id, long expires, CancellationToken ct);
    Task<RelayBinding?> BindingAsync(string id, string host, long cutoff, CancellationToken ct);
    Task<long> BindingCountAsync(string host, CancellationToken ct);
    Task SetChallengeAsync(string id, string host, string token, string proof, long expires, CancellationToken ct);
    Task<RelayChallenge?> ChallengeAsync(string id, string host, long now, CancellationToken ct);
    Task<bool> ConfirmAsync(string id, string host, string proof, long now, CancellationToken ct);
    Task RemoveChallengeAsync(string id, string proof, CancellationToken ct);
    Task RevokeAsync(string id, string host, CancellationToken ct);
    Task<RelayDelivery?> DeliveryAsync(string id, CancellationToken ct);
    Task<bool> ReserveDeliveryAsync(string id, string digest, long expires, CancellationToken ct);
    Task RemoveBindingTokenAsync(string id, string token, CancellationToken ct);
    Task RemoveDeliveryAsync(string id, CancellationToken ct);
    Task AcceptDeliveryAsync(string id, CancellationToken ct);
    Task TouchBindingAsync(string id, string token, long now, CancellationToken ct);
    Task SweepAsync(long now, CancellationToken ct);
}
