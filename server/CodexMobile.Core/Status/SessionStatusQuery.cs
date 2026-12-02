using System.Text.Json;
using CodexMobile.Contracts;

namespace CodexMobile.Core.Status;

public interface ISessionStatusSource
{
    Task<SessionStatusPage> SessionStatusAsync(string threadId, string expectedEpoch, CancellationToken cancellationToken);
}

public sealed class SessionStatusQuery(ISessionStatusSource source)
{
    public async Task<SessionStatusPage> ReadAsync(string threadId, string expectedEpoch, CancellationToken cancellationToken)
    {
        if (threadId.Length is 0 or > 128 || threadId.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('_' or '-'))) throw ApiFault.InvalidRequest();
        var page = await source.SessionStatusAsync(threadId, expectedEpoch, cancellationToken).ConfigureAwait(false);
        if (page.ThreadId != threadId || JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > 16384)
            throw new ApiFault(502, "source_budget_exceeded", "The session status exceeded its bounded response contract.");
        return page;
    }
}
