using System.Text.Json.Serialization;

namespace CodexMobile.Core.Codex;

/// <summary>A source incarnation, including reconnects within the same account.</summary>
public sealed class SourceSnapshot(string epoch, long version, Action requireCurrent)
{
    [JsonIgnore] public string Epoch { get; } = epoch;
    [JsonIgnore] public long Version { get; } = version;
    public void RequireCurrent() => requireCurrent();
    public override string ToString() => nameof(SourceSnapshot);
}

public interface ISourceSnapshotProvider
{
    SourceSnapshot CaptureSnapshot(string expectedEpoch);
}
