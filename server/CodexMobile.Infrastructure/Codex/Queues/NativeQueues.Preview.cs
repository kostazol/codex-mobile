using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.History;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Queues;

public sealed partial class NativeQueues
{
    private async Task<QueuePage?> ReadRecoveryPreview(string id, NativeReadScope scope, AttachmentContext context, CancellationToken ct)
    {
        const int budget = 32 * 1024 * 1024;
        const string reason = "The full queue is unavailable here. Review it in Desktop.";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var rows = new List<QueueItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var request = new JsonObject { ["threadId"] = id, ["limit"] = 1 };
        var bytes = 0;
        for (var index = 0; index < DesktopQueueProjection.MaximumMessages; index++)
        {
            try
            {
                var result = await source.ReadAsync(scope, "thread/queue/list", request, deadline.Token).ConfigureAwait(false);
                bytes += Bytes(result);
                if (bytes > budget) break;
                var page = NativeQueueProjection.Source(result);
                if (page.Length != 1 || !seen.Add(Text(Field(page[0], "id"))!)) break;
                rows.Add(NativeQueueProjection.ProjectItem(page[0], false, reason, context, readOnly: true));
                var cursor = Text(Field(result, "nextCursor"));
                if (cursor != (index + 1).ToString(CultureInfo.InvariantCulture)) break;
                request["cursor"] = cursor;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested) { break; }
            catch (ApiFault fault) when (fault.Code is "source_budget_exceeded" or "codex_read_failed") { break; }
        }
        ct.ThrowIfCancellationRequested();
        source.Check(scope);
        // Offsets can move during the scan. This view is partial even at EOF.
        return rows.Count == 0 ? null : NativeQueueProjection.RecoveryPreview(id, rows.ToArray(), clock);
    }
}
