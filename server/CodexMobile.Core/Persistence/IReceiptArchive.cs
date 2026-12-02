using System.Text.Json;

namespace CodexMobile.Core.Persistence;

/// <summary>Indexed, durable cold receipts; a required archive may never be recreated.</summary>
public interface IReceiptArchive : IAsyncDisposable
{
    Task VerifyAsync(CancellationToken cancellationToken = default);
    Task<JsonElement?> GetAsync(string key, CancellationToken cancellationToken = default);
    Task PutAsync(IReadOnlyDictionary<string, JsonElement> rows, bool required, CancellationToken cancellationToken = default);
}
