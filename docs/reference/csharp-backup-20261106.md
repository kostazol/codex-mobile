# C# upload metadata and offline snapshots — 2026-11-06

The default upload store now reads and atomically writes the existing JSON format
through streams. It does not impose the migration candidate's former 64-MiB
whole-document limit. Explicit small budgets remain available to the existing
restart-safety tests. This changes neither file-upload limits nor the old 32-MiB
read-only diagnostic inspection budget. The state dictionary remains in memory,
as in the original server; this is not a new database or sharding format.

Private publication still flushes a generated file before atomic replacement.
Writer failure/cancellation before publication leaves the old state readable.
The scoped upload codec preserves unknown raw UTF-16 values through copy, save
and reopen; data, pins and their origin retain extension fields. Metadata hashes
use that same codec. Public API JSON and the existing JSON.stringify/hash
conventions remain unchanged. Unknown private extensions remain on disk; the
public upload descriptor retains the five fields declared by both API contracts.

The same C# executable implements `--storage-backup`; the development wrapper is
`scripts/mobile.ps1 server-backup`. The wrapper defaults to isolated preview state;
an explicit `CODEX_MOBILE_STATE` selects another offline namespace. Direct binary
invocation has the old `.local/bff` default and accepts no additional arguments.
Neither path stops a process or starts an HTTP/native source host. Production
state must remain untouched until the separately approved operational switch.

Snapshots use the original private `.backups/<UUID>/data` and schema-one manifest,
including original-path-only restore authority, byte hashes, logical cold archive
digests and attachment allocation/deletion counts. Completed files must exist and
match their sizes/digests. Reserved but absent transfers, completed deletion plans,
opaque old files and empty directories are retained. No retention migration,
queue reconciliation or orphan cleanup occurs during backup.

Any existing ownership record is a refusal, including stale, malformed and linked
records. Shared startup/snapshot acquisition publishes a complete record with a
non-overwriting atomic move under the existing recovery guard. Cancellation closes
the owned operation before releasing its lease; it never deletes a replacement
owner. Files are opened through the existing regular-file/no-follow/identity
reader. Private SQLite rollback recovery precedes inventory; required archives,
schema/kind, DELETE journal mode, quick-check and every receipt checksum are
validated. SQLite VM work observes cancellation, and logical backup output is
validated before generated staging data is published. Failed attempts remain
`.incomplete`; old snapshots and source bytes are not removed.

## Verification

The existing storage fixture generator runs actual old backup/upload/auth/claim/
archive implementations. It requires the expected positive and negative results,
including a genuinely persisted original claim. It also produces a real killed
SQLite writer's hot rollback journal. Native Node SQLite cannot back up into some
long Windows fixture paths, so these synthetic sources use a short uniquely owned
temporary root with a marker binding it to the private corpus. Both C# and reverse
readers verify that ownership before moving or reopening anything.

`StateBackupTests` covers 17 old snapshot comparisons, a document larger than
64 MiB with mutation/restart, clipped UTF-16 extension roundtrip, atomic stream
failure/cancellation, existing/pre-cancelled ownership, exclusion of another
snapshot/BFF startup during held I/O, source/owner/reserve failure, actual SQLite
VM interruption, linked root/output/sidecar refusal, restore of permanent phone
authority/unknown receipt/pins, and the actual standalone executable's privacy.
The focused run passes 42 cases including eight unchanged upload tests; the
original Node backup suite passes all 15 tests. The restored C# state is then read
by the old auth, command/branch journals, queue claims and upload store, with zero
dispatch. Full aggregate output is `.local/csharp-backup-full-server.log`.

Independent review identified acquisition cleanup, VM cancellation, duplicate-key
semantics and special-file handling; those are corrected with matching checks.
The later unknown UTF-16 metadata finding was reproduced before the scoped codec
fix (`.local/csharp-backup-utf16-before.log`, 36 passed/one failed). Follow-up tests
reproduce transfer-hash and extended-origin refusal regressions
(`.local/csharp-backup-proof-before.log`, 40 passed/two failed); completion/reopen
and positive refused release now pass alongside token/origin/confirmed negatives.
The new completion comparator explicitly checks the five declared public fields
and separately requires private extension retention after reopen. The raw old
result stays in the corpus. Independent review confirms this projection decision
and reports no remaining actionable findings in the block; it did not run tests.
Aggregate results are recorded in the handoff.

The final `server-test` aggregate passes all 599 cases, including all 34 named
snapshot/metadata variants, with no failures or skips. Legacy reverse readers
also pass for queue claims, Core/shared queues, 280 commands/280 branches and the
restored complete backup; none dispatches an owner operation. The isolated 8790
process smoke passes graceful exit/private authority and keeps
`migrationReady=false` (`.local/csharp-backup-preview.log`).

Real native/APK acceptance, push/relay, C# Windows packaging, final security and
migration review remain required. All final parity statuses remain pending.
