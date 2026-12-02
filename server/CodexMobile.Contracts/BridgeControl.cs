using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexMobile.Host;

public enum BridgePhase { Stopped, Starting, Ready, WaitingForCodex, Recovering, Conflict, Error }
public sealed record BridgeSnapshot(BridgePhase Phase, int? ProcessId = null, string? Error = null);
public sealed record BridgeControlRequest(string Command, string OperationId, string? ExpectedHost = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ThreadId = null);
public sealed record BridgeControlStatus(int Schema, string ProfileId, bool Preview, string HostInstance, int HostPid,
    string Address, BridgeSnapshot Backend, bool CodexRunning);
public sealed record BridgeControlReply(string OperationId, string? Error, BridgeControlStatus? Status);

public static class BridgeControlWire
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, MaxDepth = 8,
        Converters = { new JsonStringEnumConverter<BridgePhase>(JsonNamingPolicy.CamelCase) }
    };
    public static string PipeName(string stateDirectory)
    {
        var root = Path.GetFullPath(stateDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) root = root.ToUpperInvariant();
        return "codex-mobile-bridge-v2-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root)));
    }
    public static async Task<T> ReadAsync<T>(Stream pipe, CancellationToken ct)
    {
        var header = new byte[4]; await pipe.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is < 2 or > 8192) throw new InvalidDataException("Control frame exceeds its budget.");
        var bytes = new byte[size]; await pipe.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Invalid control frame.");
    }
    public static async Task WriteAsync<T>(Stream pipe, T value, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > 8192) throw new InvalidDataException("Control frame exceeds its budget.");
        var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await pipe.WriteAsync(header, ct).ConfigureAwait(false); await pipe.WriteAsync(bytes, ct).ConfigureAwait(false); await pipe.FlushAsync(ct).ConfigureAwait(false);
    }
}
