namespace CodexMobile.Core.Storage;

public sealed record BackupAttachments(int Completed, int Incomplete, int MissingAllocations, int DeletionPlans);
public sealed record BackupResult(string BackupPath, int Files, int Archives, string Bytes, BackupAttachments Attachments);
public interface IStateBackup { Task<BackupResult> CreateAsync(CancellationToken ct = default); }
public sealed class SnapshotInUseException() : IOException("State ownership is locked; preserve it and inspect the owner before an offline snapshot.");
