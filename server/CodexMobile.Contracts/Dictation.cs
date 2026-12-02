namespace CodexMobile.Contracts;

public sealed record DictationRequest(string OperationId, string AudioBase64, string? Language = null);
public sealed record DictationResult(string OperationId, string Text);
