using System.Text;

namespace CodexMobile.Core;

public static class CursorRules
{
    // API v1/AJV maxLength counts a valid UTF-16 pair as one character.
    // Transport request-line and complete response byte limits stay separate.
    public static bool WithinBudget(string value) => value.Length > 0 && value.EnumerateRunes().Count() <= 4096;
    public static void Validate(string? value) { if (value is not null && !WithinBudget(value)) throw ApiFault.InvalidRequest(); }
}
