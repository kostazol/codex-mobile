namespace CodexMobile.Core.Queues;

public static class NativeQueueClientId
{
    private const string Prefix = "cm1-";
    private const int UuidLength = 36;
    private const int UrnPrefixLength = 9;
    private const int UuidUrnLength = UuidLength + UrnPrefixLength;
    private const int AttemptSuffixLength = 33; // A separator and the random UUID in N format.

    public static string ForAppend(string operationId) => $"{Prefix}{operationId}-{Guid.NewGuid():N}";

    public static string OperationId(string nativeId)
    {
        var operationLength = nativeId.Length - Prefix.Length - AttemptSuffixLength;
        if (operationLength is not (UuidLength or UuidUrnLength) ||
            !nativeId.StartsWith(Prefix, StringComparison.Ordinal) || nativeId[^AttemptSuffixLength] != '-' ||
            !Guid.TryParseExact(nativeId.AsSpan(nativeId.Length - AttemptSuffixLength + 1), "N", out _)) return nativeId;
        var operationId = nativeId.Substring(Prefix.Length, operationLength);
        var uuid = operationId.AsSpan();
        if (uuid.StartsWith("urn:uuid:", StringComparison.OrdinalIgnoreCase)) uuid = uuid[UrnPrefixLength..];
        return uuid.Length == UuidLength && Guid.TryParseExact(uuid, "D", out _) ? operationId : nativeId;
    }
}
