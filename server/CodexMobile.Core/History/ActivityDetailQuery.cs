using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;

namespace CodexMobile.Core.History;

public interface IActivityDetailSource
{
    Task<ActivityDetail> ActivityDetailAsync(string id, string turnId, string itemId, string expectedEpoch, CancellationToken cancellationToken);
}
public sealed class ActivityDetailQuery(IActivityDetailSource source)
{
    public static void Validate(string id, string turnId, string itemId)
    {
        static bool Identifier(string value) => value.Length is > 0 and <= 128 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
        if (!Identifier(id) || !Identifier(turnId) || itemId.EnumerateRunes().Count() is 0 or > 512) throw ApiFault.InvalidRequest();
    }
    public async Task<ActivityDetail> ReadAsync(string id, string turnId, string itemId, string epoch, CancellationToken ct)
    {
        Validate(id, turnId, itemId); var detail = await source.ActivityDetailAsync(id, turnId, itemId, epoch, ct).ConfigureAwait(false);
        if (detail.ThreadId != id || detail.TurnId != turnId || detail.ItemId != itemId || JsonSerializer.SerializeToUtf8Bytes(detail, ApiJson.Wire).Length > 65536)
            throw new ApiFault(502, "source_budget_exceeded", "Activity detail exceeded its response budget.");
        return detail;
    }
}
