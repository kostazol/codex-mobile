using CodexMobile.Core.Codex;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeCodexSource : ISourceObservations, ISourceDiagnostics
{
    public SourceMetrics Metrics
    { get { var traffic = observations.Traffic; return context.Metrics with { IpcBytes = traffic.Bytes, IpcProjectionPeakBytes = traffic.ProjectionPeakBytes }; } }
    public ThreadSummary[] Observed(SourceSnapshot snapshot)
    {
        snapshot.RequireCurrent();
        var scope = context.Capture(snapshot.Epoch);
        if (scope.Version != snapshot.Version) throw ApiFault.SourceChanged();
        var rows = observations.Observed(); snapshot.RequireCurrent(); return rows;
    }
    public void Unwatch(string id, SourceSnapshot snapshot)
    {
        snapshot.RequireCurrent();
        var scope = context.Capture(snapshot.Epoch);
        if (scope.Version != snapshot.Version) throw ApiFault.SourceChanged();
        observations.Unwatch(id, snapshot.Version);
    }
}
