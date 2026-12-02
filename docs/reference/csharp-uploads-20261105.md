# C# upload storage and retention

This slice ports AttachmentStore and StorageCapacity into the application Core,
with private filesystem and free-space adapters in Infrastructure. The upload
HTTP routes, command/source admission wiring, native observation callback and
maintenance scheduler are not yet composed. The existing servers, service,
startup, proxy and phone pairing remain unchanged; cutover is still blocked.

## Responsibilities and storage compatibility

Contracts owns public attachment/transfer DTOs. Core owns metadata transactions,
chunk sequencing, operation identities, pins, retention and capacity reservations.
IAttachmentFiles and IStorageSpaceProbe isolate filesystem/platform work. The
Windows tray and Server host do not implement another queue or upload store.

The store reads real schema-one state and current schema-two maintenance state,
preserves file identities/paths and pin metadata, and writes schema two with
retentionVersion one. Migration grants the same single persisted grace period.
Entries are staged as private copies before metadata publication; transfers keep
their immutable object identity across unrelated transactions. Failed commits
restore the earlier maps. Observed/delivered retention remains pending in memory
until durable publication so an unrelated commit cannot erase known retention.

Per-transfer serialization keeps chunk overlap/retry and verification consistent.
Whole-file SHA-256 uses bounded buffers outside the metadata gate. Unrelated
upload, resolution and cancellation continue while one file is being checked.
Final verification compares the held file and visible path before publishing.
Accepted operations drain on disposal and new operations are rejected.

The legacy JSON upload still has its existing two-MiB transport limit; the current
chunk protocol has no fixed total file-size limit. An actual 3-MiB-plus upload is
part of the oracle. Existing bytes can be verified/reacknowledged during a capacity
probe failure without reserving new space. New growth checks fresh free space,
concurrent reservations and the configured reserve; reservations are released on
success and failure rather than accumulating into a permanent quota.

Input JSON order is part of legacy upload/transfer hashes. Feature-specific raw
JSON overloads freeze that order before typed parsing; typed overloads remain for
internal callers with their canonical DTO order. HTTP composition must call the
raw overloads. Reordered-body retry/conflict cases are exported by the actual TS
store and cannot be replaced with typed mocks.

At this historical checkpoint metadata reads/writes shared a 64-MiB default
budget. The later [metadata/backup checkpoint](csharp-backup-20261106.md) replaces
the production default with streaming in the existing format. Explicit small
budgets retain the original restart-safety assertions; neither is a file-size quota.

## Retention and deletion safety

The port retains independent device/account ownership and exact client-message
reservations, optional immutable command origin, bounded pin counts and recovery
tokens. Queue observations cannot release unconfirmed sends. Confirmed absence
or delivered-history proof must match the still-current token. Delivered proof
retains bytes before removing the pin; unknown/outage results preserve it.
Refusal/history inspection retains the original bounded round-robin budgets.

Only exact paths already present in this store can be retained by native history.
An unsupported/invalid observation path does not prevent retention of a separate
known path. An actual-TS regression first reproduced .NET's stricter NUL-path
rejection; retention now skips only unresolvable foreign observations, while
preserving exact lookup and account boundaries for known entries.
Expired unreferenced data first enters a durable garbage plan. Physical deletion
checks current references again and is bounded; failures leave a restart-safe
tombstone. Unknown files in uploads are not directory-swept.

Shared native traversal uses no-follow handles and regular-file identity checks.
Private creation is exclusive and does not truncate a retry's existing file.
Deletion uses an opened target on Windows and parent-relative unlinkat on Linux;
no arbitrary recursive delete is used. Writable/create-existing handles require
one link because private allocations never create hardlinks. This closes an
inherited TS write escape through a hardlink to an outside file. Readonly history
still accepts supported hardlinks, verified against the same protected sentinel.
Windows free-space probing uses the actual directory, including extended long
paths, rather than assuming its drive-letter root is the target volume.

## Evidence and remaining work

The unchanged TS implementations export 15 sequential cases / 121 steps, comparing result,
error, admission-call count, complete durable metadata and private file SHA-256
after every step. Cases cover chunks/resume/restart, oversized-for-legacy files,
conflicts, canonical base64, offsets/sizes, capacity retries, pins/rearm/history,
storage failures/lost acknowledgements, reordered bodies and actual schema-one
migration. The actual TS reader then consumes the final C# documents.
Thirteen operator-reserve inputs and five capacity snapshot/reservation cases are
also compared against unchanged TS.

Named native-file regressions additionally prove unrelated progress during a
paused verifier, same-transfer serialization, shutdown drain, same-size file
mutation refusal/retry, stale history proof, failed pin removal across unrelated
commit/restart, two private writable hardlink refusals with unchanged outside
bytes, a restart-safe metadata boundary and real long-path capacity measurement.
They are mandatory named journeys in tests/server-migration.test.mjs.

This evidence is synthetic Windows execution. Linux ABI is compiled and reviewed
statically; Linux and ReFS runtime acceptance remain pending. No real Codex profile,
work chat, model or production source was opened. HTTP authorization/source fences,
chunk HTTP transport acceptance, native retention, scheduling/diagnostics, metadata
growth and affected APK journeys still need their own acceptance. All migration
manifest statuses remain pending; this slice does not authorize switching.

Independent read-only review found and closed the private hardlink write escape,
lost legacy input-order hash and mismatched read/write metadata budget. The final
re-review found no outstanding actionable issues in this slice. Current standalone
checks pass 178 C# tests plus the existing bidirectional 280-command/280-fork receipt
bridge with zero redispatch; aggregate, security and isolated-process evidence must
be read separately from .local/csharp-uploads-verify-final.log,
.local/csharp-uploads-security-final.log and .local/csharp-uploads-smoke.log.

Native API references checked during implementation:

- [Windows directory free-space and quota](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getdiskfreespaceexw)
- [.NET Unix filesystem space implementation](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.IO.FileSystem.DriveInfo/src/System/IO/DriveInfo.Unix.cs)
