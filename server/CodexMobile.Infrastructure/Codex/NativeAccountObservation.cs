using System.Text.Json.Serialization;

namespace CodexMobile.Infrastructure.Codex;

public readonly record struct NativeConnectionState(long Generation, bool Available);

public sealed class NativeAccountObservation(string epoch, string? accountId, long generation, Func<bool> isCurrent)
{
    [JsonIgnore] public string Epoch { get; } = epoch;
    [JsonIgnore] public string? AccountId { get; } = accountId;
    [JsonIgnore] public long Generation { get; } = generation;
    [JsonIgnore] public bool IsCurrent => isCurrent();
    [JsonIgnore] internal bool VerifiedLocalCodexLb { get; init; }
    [JsonIgnore] internal Uri? CodexLbBaseUri { get; init; }
    [JsonIgnore] internal bool AllProviderCatalog { get; init; }
    public override string ToString() => nameof(NativeAccountObservation);
}
