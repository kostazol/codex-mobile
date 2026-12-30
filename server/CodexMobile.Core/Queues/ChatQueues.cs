using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;
using System.Text.Json.Nodes;

namespace CodexMobile.Core.Queues;

/// <summary>Source/device authority and attachment retention wrap shared queue operations, never an HTTP request lifetime.</summary>
public sealed class ChatQueues(ICodexSource source, SharedQueue shared, ChatMessages messages, AttachmentStore store, AttachmentDispatch attachments) : IAsyncDisposable
{
    private readonly QueueWork work = new();
    private SharedQueueHost Host(CommandContext context, bool pcRecovery = false)
    {
        if (!source.Capabilities.MessageQueue || source is not IChatQueueSource native)
            throw new ApiFault(501, "not_supported", "The Codex queue is unavailable.");
        async Task Admit() { work.RequireOpen(); await context.Admit().ConfigureAwait(false); work.RequireOpen(); }
        CommandContext Authority() => context with { Admit = Admit, Check = () => { work.RequireOpen(); context.Check(); } };
        return new(async id => { await Admit().ConfigureAwait(false); return JsonSerializer.SerializeToElement(await native.ReadQueueAsync(id, context.Epoch, CancellationToken.None).ConfigureAwait(false), ApiJson.Wire); },
            async (id, input, hooks) => { await Admit().ConfigureAwait(false); await native.MutateQueueAsync(id, input.Deserialize<QueueMutationRequest>(ApiJson.Wire)!, Authority(), hooks is null ? null : new GuardedHooks(hooks, Admit), CancellationToken.None).ConfigureAwait(false); },
            async (id, raw, immediate) =>
            {
                var message = raw.GetProperty("message").Deserialize<MessageRequest>(ApiJson.Wire)!; var files = await attachments.Resolve(context.Scope, message.AttachmentIds).ConfigureAwait(false); await Admit().ConfigureAwait(false);
                if (immediate) { if (source is not IChatMessageSource sender) throw new ApiFault(501, "not_supported", "Sending is unavailable."); await sender.SendAsync(id, message, files, Authority(), false, CancellationToken.None).ConfigureAwait(false); }
                else await messages.Enqueue(native, id, message, files, Authority()).ConfigureAwait(false);
            }, Admit, context.Epoch, AllowLegacyRecovery: pcRecovery, AssertCurrent: Admit,
            Claim: async (id, item, revision, hooks) => { await Admit().ConfigureAwait(false); await native.ClaimQueueAsync(id, item, revision, Authority(), new GuardedHooks(hooks, Admit), CancellationToken.None).ConfigureAwait(false); },
            RecoverClaim: async (id, original, immediate) =>
            {
                await Admit().ConfigureAwait(false);
                var client = original.GetProperty("clientUserMessageId").Deserialize<string>(ApiJson.Wire)!;
                var recovery = !immediate && QueueClaims.CanRestoreNativeInput(original) && original.TryGetProperty("recoveryClientId", out var value)
                    ? value.Deserialize<string>(ApiJson.Wire) : null;
                var token = await AttachmentDispatch.Before(() => store.RearmPinsAsync(context.Scope, id, client, recovery)).ConfigureAwait(false);
                await Admit().ConfigureAwait(false); await native.RecoverQueueAsync(id, original, immediate, Authority(), CancellationToken.None).ConfigureAwait(false);
                await AttachmentDispatch.After(() => store.ConfirmPinAsync(context.Scope, id, recovery ?? client, token, recovered: recovery is not null)).ConfigureAwait(false);
            }, Reconcile: async (id, originals) => { await Admit().ConfigureAwait(false); var evidence = await native.InspectQueueAsync(id, originals, context.Epoch, Admit, CancellationToken.None).ConfigureAwait(false); await Admit().ConfigureAwait(false); return evidence; },
            AllowUnscopedRecovery: source is not ILegacyQueueRecoveryPolicy { AllowUnscopedRecovery: false });
    }
    private sealed class GuardedHooks(IQueueClaimCheckpoints inner, Func<Task> admit) : IQueueClaimCheckpoints
    {
        public async Task ReserveAsync(JsonElement value) { await admit().ConfigureAwait(false); await inner.ReserveAsync(value).ConfigureAwait(false); }
        public async Task ClaimedAsync(JsonElement? value = null) { await inner.ClaimedAsync(value).ConfigureAwait(false); await admit().ConfigureAwait(false); }
        public async Task ReplacingAsync(JsonElement value) { await admit().ConfigureAwait(false); await inner.ReplacingAsync(value).ConfigureAwait(false); }
    }
    public Task<JsonElement> ReadAsync(string id, CommandContext context, CancellationToken ct) => work.Run(async () =>
    {
        HistoryQuery.Validate(id, null);
        var host = Host(context);
        async Task<QueuePage> ReadDisplay(string threadId)
        {
            await host.Authorize().ConfigureAwait(false);
            return await ((IChatQueueSource)source).ReadDisplayQueueAsync(threadId, context.Epoch, CancellationToken.None).ConfigureAwait(false);
        }
        var result = await shared.PageAsync(context.Scope, id, host, readDisplay: ReadDisplay).ConfigureAwait(false);
        await context.Admit().ConfigureAwait(false);
        return result;
    }, ct);
    public Task<JsonElement> ReconcilePcAsync(string id, CommandContext context, CancellationToken ct) => work.Run(async () =>
    {
        HistoryQuery.Validate(id, null); await context.Admit().ConfigureAwait(false);
        var page = await shared.PageAsync(context.Scope, id, Host(context, pcRecovery: true)).ConfigureAwait(false); await context.Admit().ConfigureAwait(false); return page;
    }, ct);
    public Task<JsonElement> RestorePcAsync(string id, JsonElement input, CommandContext context, CancellationToken ct) => work.Run(async () =>
    {
        HistoryQuery.Validate(id, null); await context.Admit().ConfigureAwait(false);
        var mutation = new JsonObject(); foreach (var field in input.EnumerateObject()) if (field.Name is not ("deviceId" or "threadId")) mutation[field.Name] = LegacyJson.Own(field.Value); mutation["action"] = "migrate";
        using var raw = JsonDocument.Parse(LegacyJson.Stringify(mutation)); return await shared.MutateAsync(context.Scope, id, raw.RootElement.Clone(), Host(context, pcRecovery: true)).ConfigureAwait(false);
    }, ct, () => input = input.Clone());
    public Task<JsonElement> MutateAsync(string id, JsonElement body, CommandContext context, CancellationToken ct) => work.Run(() =>
    {
        HistoryQuery.Validate(id, null);
        return shared.MutateAsync(context.Scope, id, body, Host(context));
    }, ct, () => body = body.Clone());
    public ValueTask DisposeAsync() => work.CloseAsync();
}
