using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

internal sealed class DesktopCompatibilityFault : ApiFault
{
    private const string RequiredChange = "PC server changes are required for this Desktop version.";
    internal int? StreamVersion { get; }
    private DesktopCompatibilityFault(int status, string message, int? streamVersion = null, bool retryable = false)
        : base(status, "desktop_incompatible", message, retryable)
    { StreamVersion = streamVersion; RequiredAction = "adapt_pc_server"; }

    internal static DesktopCompatibilityFault UnsupportedStream(int version) => new(503,
        "ChatGPT Desktop uses an unsupported local protocol. " + RequiredChange, version);
    internal static DesktopCompatibilityFault QueueHandler() => new(422,
        "ChatGPT Desktop no longer provides a compatible queue handler. " + RequiredChange + " No message was queued. Your draft has been kept.");
    internal static DesktopCompatibilityFault SpeedHandler() => new(422,
        "ChatGPT Desktop no longer provides a compatible speed handler. " + RequiredChange + " No speed command was accepted.");
    internal static DesktopCompatibilityFault ArchiveHandler() => new(422,
        "ChatGPT Desktop no longer provides a compatible archive handler. " + RequiredChange + " No archive command was accepted.");
    internal static DesktopCompatibilityFault ExternalOwner(int status = 503) => new(status,
        "ChatGPT Desktop is running this chat on a separate app server. " + RequiredChange);
    internal static DesktopCompatibilityFault ExternalQuestions() => new(503,
        "While this chat is active, check pending questions in ChatGPT Desktop. Mobile will check again as the chat updates.", retryable: true);
}
