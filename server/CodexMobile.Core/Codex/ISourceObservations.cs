using CodexMobile.Contracts;

namespace CodexMobile.Core.Codex;

/// <summary>Read-only interests fenced to the same native source incarnation.</summary>
public interface ISourceObservations
{
    ThreadSummary[] Observed(SourceSnapshot snapshot);
    void Unwatch(string id, SourceSnapshot snapshot);
}
