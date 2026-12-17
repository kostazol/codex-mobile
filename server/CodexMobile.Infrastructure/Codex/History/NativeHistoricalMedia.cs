using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.History;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

/// <summary>Resolves an exact native item and retains its proven attachment for a preview or download.</summary>
public sealed class NativeHistoricalMedia(NativeSourceContext context, MediaRoots roots, AttachmentStore uploads, DeviceAuthorization authorization, NativeHistoryAttachments? shared = null) : IHistoricalAttachmentSource, IAsyncDisposable
{
    private readonly NativeHistoryAttachments historyAttachments = shared ?? new(context, roots, uploads, authorization, TimeProvider.System);
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly HashSet<Task> workers = [];
    private bool closed;
    private Task? disposal;
    public Task<AttachmentContent> ReadAttachmentAsync(string id, string turnId, string itemId, string attachmentId, string epoch, Func<Task> verify, CancellationToken cancellationToken)
        => Start(epoch, async (scope, ct) =>
        {
            var (attachment, cwd) = await ResolveAsync(id, turnId, itemId, attachmentId, scope, verify, ct).ConfigureAwait(false);
            var content = await HistoricalMediaReader.ReadAsync(attachment, roots, cwd, id, ct).ConfigureAwait(false);
            await context.RequireAsync(scope, ct).ConfigureAwait(false);
            return new AttachmentContent(content.Data, content.Name, content.MimeType);
        }, cancellationToken);

    public Task UseDownloadAsync(string id, string turnId, string itemId, string attachmentId, string epoch, Func<Task> verify, Func<CancellationToken, Task> verifyTransfer,
        Func<AttachmentDownload, CancellationToken, Task> use, CancellationToken cancellationToken)
        => Start(epoch, async (scope, ct) =>
        {
            var (attachment, cwd) = await ResolveAsync(id, turnId, itemId, attachmentId, scope, verify, ct).ConfigureAwait(false);
            async Task VerifyOpened()
            {
                await verify().ConfigureAwait(false);
                context.Check(scope);
            }
            async Task VerifyTransfer()
            {
                await verifyTransfer(ct).ConfigureAwait(false);
                context.Check(scope);
            }
            await HistoricalMediaReader.UseDownloadAsync(attachment, roots, cwd, id, VerifyOpened, VerifyTransfer, () => context.Check(scope), use, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private Task<T> Start<T>(string epoch, Func<NativeReadScope, CancellationToken, Task<T>> run, CancellationToken caller)
    {
        var scope = context.Capture(epoch);
        lock (gate)
        {
            if (closed) throw ApiFault.SourceChanged();
            if (workers.Count >= 16) throw new ApiFault(503, "source_busy", "Too many attachment reads are pending.", true);
            var task = Task.Run(async () =>
            {
                using var canceled = CancellationTokenSource.CreateLinkedTokenSource(caller, lifetime.Token);
                return await run(scope, canceled.Token).ConfigureAwait(false);
            });
            workers.Add(task);
            _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) workers.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }
    private async Task<(NativeAttachment Attachment, string? Cwd)> ResolveAsync(string id, string turnId, string itemId, string attachmentId, NativeReadScope scope, Func<Task> verify, CancellationToken ct)
    {
        var source = await context.ReadAsync(scope, "thread/items/read", new { threadId = id, turnId, itemIds = new[] { itemId } }, ct).ConfigureAwait(false);
        var data = Field(source, "data");
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 1 || Bytes(source) > 4 * 1024 * 1024) throw new ApiFault(502, "source_budget_exceeded", "Attachment source exceeded its read budget.");
        var entry = data.GetArrayLength() == 1 ? data[0] : default; var item = Field(entry, "item");
        if (Text(Field(entry, "turnId")) != turnId || Text(Field(item, "id")) != itemId) throw Missing();
        var mediaContext = await historyAttachments.ContextAsync(id, [entry], scope, ct, force: true).ConfigureAwait(false); var cwd = mediaContext.Cwd;
        var attachments = MessageMedia.SourceAttachments(item, mediaContext);
        var attachment = attachments.Take(MessageMedia.HistoryAttachmentLimit(Text(Field(item, "type"))))
            .FirstOrDefault(value => value.Descriptor.Id == attachmentId) ?? throw Missing();
        await historyAttachments.RetainAsync([entry], mediaContext, scope, ct).ConfigureAwait(false);
        await verify().ConfigureAwait(false); await context.RequireAsync(scope, ct).ConfigureAwait(false);
        return (attachment, cwd);
    }
    private static ApiFault Missing() => new(404, "attachment_unavailable", "The source attachment is no longer available.");
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(DrainAsync)); } }
    private async Task DrainAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); Task[] active; lock (gate) active = workers.ToArray();
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { }
    }
}
