using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Composer;

/// <summary>Samples the latest completed turn through the existing loaded native source.</summary>
public sealed class NativeComposerPredictions(NativeSourceContext context, TimeProvider clock) : IAsyncDisposable
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(35);
    private const string Prompt = """
        Predict the one most likely message the user would send next in this conversation.
        Write it from the user's perspective, in their language. Use the context of the latest exchange.
        Return only one plain-text line of at most 240 characters. If there is no clear follow-up, return NONE.
        """;
    private readonly NativeReadCache<ComposerPrediction> samples = new(context, clock, 2, TimeSpan.FromMinutes(5));

    public async Task<ComposerPrediction> PredictAsync(string id, string turnId, CommandContext authority, CancellationToken ct)
    {
        var empty = new ComposerPrediction(turnId, null);
        var scope = context.Capture(authority.Epoch);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(Budget);
        try
        {
            var sample = await samples.ReadAsync(id + "/" + turnId, scope.Epoch,
                (current, owned) => SampleAsync(id, empty, current, scope, authority.RequireDispatch, owned), budget.Token).ConfigureAwait(false);
            context.Check(scope);
            if (sample.Text is not null && !await EligibleAsync(id, turnId, scope, budget.Token).ConfigureAwait(false)) return empty;
            authority.Check();
            return sample;
        }
        catch (ApiFault failure) when (Unavailable(failure))
        {
            context.Check(scope);
            return empty;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            context.Check(scope);
            return empty;
        }
    }

    private async Task<NativeReadResult<ComposerPrediction>> SampleAsync(string id, ComposerPrediction empty, NativeReadScope scope,
        NativeReadScope admitted, Action authorize, CancellationToken ct)
    {
        context.Check(admitted);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(Budget);
        if (!await EligibleAsync(id, empty.TurnId, scope, budget.Token).ConfigureAwait(false)) return new(empty, Cacheable: false);
        try
        {
            var sample = await context.SampleComposerPredictionAsync(scope, id, empty.TurnId, Prompt, authorize, budget.Token).ConfigureAwait(false);
            var text = Text(Field(sample, "sourceTurnId")) == empty.TurnId ? Text(Field(sample, "text"))?.Trim() : null;
            return new(text is { Length: > 0 and <= 480 } && text != "NONE" && !text.Any(char.IsControl) ? empty with { Text = text } : empty);
        }
        catch (ApiFault failure) when (Unavailable(failure))
        {
            context.Check(scope);
            return new(empty, Cacheable: failure.Code != "source_busy");
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            context.Check(scope);
            return new(empty);
        }
    }

    private async Task<bool> EligibleAsync(string id, string turnId, NativeReadScope scope, CancellationToken ct)
    {
        var thread = await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false);
        if (!NativeThreadReads.QuietRuntime(thread, "idle") || SubagentProjection.IsSubagent(thread)) return false;
        var result = await context.ReadAsync(scope, "thread/turns/list",
            new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
        var data = Field(result, "data");
        return Bytes(result) <= 1024 * 1024 && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 1 &&
            Text(Field(data[0], "id")) == turnId && Text(Field(data[0], "status")) == "completed";
    }

    private static bool Unavailable(ApiFault failure) => failure.Code is
        "codex_read_failed" or "codex_disconnected" or "codex_protocol_error" or "source_busy" or "subagent_source_invalid";

    public ValueTask DisposeAsync() => samples.DisposeAsync();
}
