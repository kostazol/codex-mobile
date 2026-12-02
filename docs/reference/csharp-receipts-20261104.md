# C# receipt migration acceptance

This is one slice of ADR 065, not completion of the server migration. No deployed
state or source sessions were read or changed. Production 8787 and tray 8789 stay
on their existing runtime. C# endpoint/use-case wiring remains pending.

## Implemented boundaries

- Contracts has typed command results and thread/branch DTOs.
- Core owns command/branch admission, protected hot receipts, volatile settlements,
  source assertion callbacks and the legacy JSON identity algorithm.
- Infrastructure implements the indexed SQLite archive behind IReceiptArchive.
  Core has no SQLite, HTTP, Windows or Node dependency.
- Repository tooling runs the old TS classes as an independent comparison oracle.
  Node is a test/reference dependency, not part of C# receipt execution.

Keep original request-property order when calculating legacy payload hashes.
Deserializing a request into a DTO and serializing it back can change that order.
LegacyJson reproduces JS property ordering, double formatting and well-formed
Unicode escaping. Its 4,113 deterministic vectors come from actual JSON.stringify,
including unmatched surrogate escapes, numeric keys, duplicate properties,
negative zero, exponent boundaries and floating-point values across bit patterns.
This is legacy compatibility, not sorted-property JSON canonicalization.

ReceiptStore keeps schemas 1 and 2, indexed archive metadata version 1, the
operations/branches kind and SHA-256(key + NUL + exact stored value) checksums.
Required archives must exist and match their schema/kind; they are never silently
recreated. SQLite uses rollback DELETE journaling, FULL synchronization, disabled
extension loading, trusted_schema=OFF, five-second busy limits and no connection
pooling. Each connection closes before acknowledgement. Archive work has bounded
admission and runs separately from HTTP processing.

Microsoft.Data.Sqlite.Core 10.0.14 and SQLitePCLRaw.bundle_e_sqlite3 3.0.5 are locked.
The latter supplies SQLite 3.53.4, asserted by a real native query. The connection
policy follows the official [connection settings](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/connection-strings)
and [locking/error guidance](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/database-errors).
Do not enable WAL or pooling as an incidental performance change.

## Evidence and regression checks

`mobile.ps1 server-test` compiles the current TS reference and creates private,
synthetic schema-1/2 JSON and SQLite receipts under `.local/server-compatibility`.
The C# tests use copies of the old state and independently export new state.
The wrapper then reads the exported state through the unchanged TS journals.
The mandatory Node gate repeats the same bridge and checks named TRX results.
No credentials, real user messages, screenshots or native source calls are used.

The bridge covers 280 command and 280 branch operations in each direction:
accepted actions, confirmed refusals, lost acknowledgements, durable destinations,
Unicode, numbers, multiple request-property orders and eviction beyond 256 hot
receipts. Owner dispatch count must remain zero while reading saved receipts.
Thread results include all three existing projectId representations: absent,
explicit null and an assigned project. An expanded old-reader check first caught
loss of explicit null despite the typed C# tests passing. ThreadSummary now
tracks property presence, and both persistence and the real ASP.NET JSON options
use that contract. The retained red result is private local evidence.
Five uncertain forks with known destinations may recheck context without creating
a second destination. Both readers retain those uncertain outcomes while the
synthetic readback remains unavailable.

Additional checks cover failure before reservation, completion storage refusal,
successful replacement with a lost durability acknowledgement, permanent unknown
outcomes after restart, source/device/payload mismatches, cancellation after
admission, exact queue settlement and rename readback, checksum tampering,
missing/future/wrong-kind archives, and shutdown admission. Saturation checks
hold 256 active commands/forks and separately 256 completed-but-unsaved command
settlements; refused fresh admissions may not leak into the cold archive.

A new red test reproduced caller-owned extension data changing an unsaved result.
Both journals now own deep settlement snapshots and return copies. Completion
sources publish only after removing the active entry, so an immediate retry sees
the stable receipt or pending persistence instead of a retired faulted task.

An independent read-only review found no remaining actionable defect in this
slice after those changes and the added saturation/ambiguous-publication cases.
That review is static evidence. Current wrapper/TRX results establish execution;
neither proves native adapter, whole-state, route, UI or deployment parity.

The standalone wrapper compiles TS before producing fixtures. Inside full verify,
the Node bridge reuses that runner's already completed compilation; it does not
rewrite dist while other test workers are importing the legacy implementation.

A later concurrent-disposal check reproduced the sporadic Windows admin.json
sharing failure in the host itself: repeated disposal could overlap file reads
and deletion. ServerLifetime now serializes startup/cleanup and shares one
cleanup task across DI/host callers. Temporary-fixture deletion retries were
removed; the regression asserts 64 concurrent disposals release the owned admin
record/lease while retaining device state.

## Still required

Integrate these journals with the actual C# command/branch/queue use cases, keep
all source/device fences and attachment retention, migrate the other state
stores, and run the complete route/feature/native/security gates. Do not mark
the migration manifest's persistentState or nativeAdapter complete from this
receipt-only bridge. No production switch is authorized by this note.
