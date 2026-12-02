using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Commands;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Observation;

public interface IActivitySource { Task<ActivitySnapshot> ActivityAsync(string id, string epoch, CancellationToken ct); }
public interface IQuestionSource
{
    Task<QuestionPage> QuestionsAsync(string id, string epoch, CancellationToken ct);
    Task ObserveQuestionsAsync(string id, string turnId, CommandContext authority, CancellationToken ct) =>
        Task.FromException(new ApiFault(501, "not_supported", "Native question observation is unavailable."));
}

public sealed class ActivityQuery(IActivitySource source)
{
    public static void Validate(string id) => HistoryQuery.Validate(id, null);
    public async Task<ActivitySnapshot> ReadAsync(string id, string epoch, CancellationToken ct)
    {
        Validate(id); var page = await source.ActivityAsync(id, epoch, ct).ConfigureAwait(false);
        if (page.ThreadId != id) throw new ApiFault(502, "source_budget_exceeded", "Activity exceeded its response budget.");
        page = page with { Items = [], Truncated = false };
        var data = JsonSerializer.SerializeToNode(page, ApiJson.Wire)!.AsObject(); data.Remove("revision"); data.Remove("observedAt");
        using var document = JsonDocument.Parse(LegacyJson.Stringify(data), new JsonDocumentOptions { MaxDepth = 128 });
        page = page with { Revision = LegacyJson.Revision(document.RootElement) };
        if (JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > 65536) throw new ApiFault(502, "source_budget_exceeded", "Activity exceeded its response budget.");
        return page;
    }
}
public sealed class QuestionQuery(IQuestionSource source)
{
    public static void Validate(string id) => HistoryQuery.Validate(id, null);
    public async Task<QuestionPage> ReadAsync(string id, string epoch, CancellationToken ct)
    {
        Validate(id); var page = await source.QuestionsAsync(id, epoch, ct).ConfigureAwait(false);
        if (page.ThreadId != id || page.Questions.Length > 12 || JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > 65536) throw new ApiFault(502, "source_budget_exceeded", "Questions exceeded their mobile response budget.");
        return page;
    }
}
