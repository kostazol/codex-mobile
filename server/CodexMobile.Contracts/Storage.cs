using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

public sealed record StorageArchiveReport(bool Available, bool Referenced, long? Records, long? Bytes);
public sealed record StorageIndexReport(bool Available, long? MetadataBytes, Dictionary<string, long>? Counts, StorageArchiveReport? Archive,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PrecisionClamped = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null);
public sealed record StorageJournals(StorageIndexReport Operations, StorageIndexReport Branches);
public sealed record StorageIndexes(long ObservedAt, StorageJournals Journals, StorageIndexReport Uploads, StorageIndexReport QueueClaims);
public sealed record StorageSnapshot(long ObservedAt, StorageJournals Journals, StorageIndexReport Uploads, StorageIndexReport QueueClaims, StorageCapacitySnapshot Disk);
public sealed record StorageMaintenanceResult(int Examined, int Released, int Retained);
