using CodexMobile.Contracts;

namespace CodexMobile.Core.Codex;

public interface ISourceDiagnostics
{
    SourceMetrics Metrics { get; }
}
