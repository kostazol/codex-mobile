namespace CodexMobile.Core.Commands;

public static class OperationIdentifier
{
    // AJV accepts an anchored UUID or UUID URN, retaining the supplied spelling.
    // Guid.TryParseExact alone would also accept surrounding whitespace.
    public static void Validate(string value)
    {
        var operation = value.StartsWith("urn:uuid:", StringComparison.OrdinalIgnoreCase) ? value[9..] : value;
        if (operation.Length != 36 || operation.Where((character, index) => index is 8 or 13 or 18 or 23 ? character != '-' : !char.IsAsciiHexDigit(character)).Any()) throw ApiFault.InvalidRequest();
    }
}
