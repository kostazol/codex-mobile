using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexMobile.Core.Authorization;

internal sealed record DeviceRecord(string Id, string Name, string AccessHash, string RefreshHash,
    long AccessExpiresAt, long RefreshExpiresAt, bool Revoked)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
internal sealed record EnrollmentRecord(string Hash, long ExpiresAt)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
internal sealed record AuthorizationState(int Schema, string ServerId, string AccountEpoch, DeviceRecord[] Devices,
    EnrollmentRecord[] Enrollments, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceEpoch = null)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
