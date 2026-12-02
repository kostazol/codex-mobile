using CodexMobile.Contracts;

namespace CodexMobile.Core;

public class ApiFault(int status, string code, string message, bool retryable = false, Exception? inner = null) : Exception(message, inner)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
    public string? OwnerDiagnostic { get; init; }
    public string? RequiredAction { get; init; }
    public ApiError Body => new(Code, Message, Retryable) { RequiredAction = RequiredAction };
    public static ApiFault InvalidRequest() => new(400, "invalid_request", "Check the request fields.");
    public static ApiFault SourceChanged() => new(409, "source_changed", "Codex changed while this request was running. Refresh and try again.", true);
}
