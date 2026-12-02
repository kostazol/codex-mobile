# C# storage observation and maintenance checkpoint — 2026-11-05

The isolated candidate now composes trusted-PC storage status and maintenance,
read-only metadata/archive diagnostics, source-aware attachment cleanup and its
hosted timer. This remains one slice of the full migration. All 135 route/feature/
component requirements stay pending; production 8787, tray 8789, service, proxy,
startup and phone binding are unchanged. Full mobile diagnostics, readiness,
cache/background history, scalable upload metadata, backup and remaining features
still need their own complete C# acceptance.

## Ownership and contracts

`Contracts/Storage` holds the bounded public counters. Core owns `StorageStatus`,
`StorageMaintenance` and background failure counts. Infrastructure's
`StorageIndexReader` has one coalesced owned worker, reads at most 32 MiB per
metadata document and opens only existing DELETE-format receipt archives
read-only. No native RPC, source synchronization, state repair or migration occurs
in that reader. It reports missing/corrupt required archives as unavailable,
preserves null versus zero and clamps accumulated byte counts to the existing JS
safe-integer boundary. Duplicate private keys retain JSON.parse's last value;
unmatched UTF-16 keys/values retain their original string semantics.

The PC status route requires the existing loopback/admin credential and remains
available when Codex is unavailable. Its capacity snapshot shares the existing
upload growth coordinator, with a 64 MiB default reserve rather than an accumulated
file/history quota. Paths, names, device/message IDs and private payloads never
enter its counters. Unsupported WAL mode is rejected from the20-byte SQLite
header before SQLite opens it: even a read-only connection can otherwise create
WAL/SHM sidecars. Valid DELETE archives retain their existing read path.

The pinned Microsoft.Data.Sqlite 10.0.14 `Cancel()` does not interrupt execution;
see its [versioned source](https://raw.githubusercontent.com/dotnet/efcore/v10.0.14/src/Microsoft.Data.Sqlite.Core/SqliteCommand.cs).
The diagnostic worker therefore uses the existing SQLite progress callback with
a five-second VM budget, plus the one-second lock timeout. An expensive view
becomes unavailable without leaving an unowned scan running or modifying bytes.
No database schema/version is changed. These are diagnostic read budgets, not
limits on stored user data.

`StorageMaintenance` coalesces timer/manual callers, owns admitted work beyond a
disconnected HTTP waiter and closes admission synchronously. Exact committed
command refusal proofs release only an unchanged unconfirmed reservation. The
confirmed pass rotates through at most two identities, keeping queued/claimed,
active, incomplete, unsupported and changed-source cases pinned. Complete native
history proof either preserves delivered bytes before unpinning or permits
expiry after verified absence. Native history observation independently retains
files referenced by another client. No queue dispatch, session resume, writer
takeover or deletion of untracked files is introduced. The transient-pruner port
is composed for later dictation-cache integration; that runtime is still pending.

The explicit maintenance route source-authorizes before the pass, matching the
legacy internal route. A changed source during proof yields Unknown and keeps the
pin; it does not turn an otherwise successful conservative pass into a post-hoc
HTTP failure. `StorageWorker` schedules the same pass once per minute and is owned
by the normal ASP.NET host, following [hosted-service guidance](https://learn.microsoft.com/en-gb/aspnet/core/fundamentals/host/hosted-services?view=aspnetcore-10.0).
Tests disable periodic maintenance unless testing that scheduler explicitly.

## Shutdown and final dispatch

Application stopping closes `CommandRuntime` immediately. A captured command
keeps distinct source/device checks for readback/settlement and a dispatch-only
check before new bytes. This permits an acknowledged effect to finish its durable
receipt without permitting a prepared writer to send after host closure. Every
production queue/message/goal/chat writer, session preparation/settings update,
question response and turn retry carries that guard to its native final writer.
Queue authority wrappers preserve it instead of constructing a reduced context.

Framed Desktop operations classify `server_closing` as known non-delivery only
before admission. A partial header/frame remains uncertain and retires the
connection. Initial create/rename refusal remains known; a refusal after the
first creation ACK cannot disprove the already-created chat and remains unknown.
These rules do not broaden arbitrary 5xx failures into proof of non-delivery.

Host cleanup first closes dispatch authority, drains maintenance/diagnostics
while their source/stores and state lease remain available, then closes and
drains all remaining resources. A diagnostic drain failure still attempts and
awaits the source/store stage before releasing ownership, preserving the original
failure. It never reopens admission while waiting for cleanup.

## Evidence and reproduced findings

- 38 actual legacy diagnostic-worker cases compare valid/invalid/missing metadata,
  real archives, nullable/clamped counts, duplicate keys, unmatched UTF-16 and
  oversized metadata. Every inspected private byte remains unchanged.

- 21 actual Fastify/AttachmentStore/CommandJournal maintenance cases compare
  scoped pins, exact/mismatched refusal, queue/claim retention, all source-proof
  outcomes, account change, authorization, expiry, returned counts and real files.

- 8 production-native maintenance cases cover session/Desktop routes crossed with
  absent/delivered/other-client-reference/incomplete history. Native queue/history
  modules and the actual upload store participate; commands remain forbidden.

- 16 actual framed Desktop writer cases cover 8 operations before/after a header.
  Additional actual JSONL tests cover first/second chat creation, rename and
  session speed while queued behind a writer.

- Owned-read cancellation/coalescing, real expensive SQLite VM interruption,
  WAL-sidecar refusal, status during native unavailability, timer/manual sharing,
  staged host drain and faulting-reader lease ownership have independent tests.

The first complete runtime run had 464 cases with three failures: duplicate
metadata counting, maintenance post-response source fencing and an existing goal
receipt journey broken by a generic runtime check. Independent review then
produced the 522-case red run: 16 failures covering those paths, UTF-16 truthiness,
pre-wire shutdown classification and skipped cleanup after a diagnostic fault.
The next 523-case run reproduced loss of DispatchCheck in a queue wrapper and the
remaining session-speed writer. Fixes preserve every old named assertion; they
do not hide supported actions or weaken delivery deadlines.

The 532-case fresh corpus passed after those fixes. The added WAL-sidecar test
then reproduced one further reader mutation; a reused debug corpus also produced
two old attachment-bridge failures because its mutable replay directories were
not fresh. That debug run is not acceptance evidence. The wrapper always prepares
a fresh corpus and runs all reverse readers; use it for terminal validation.
Earlier import/hash/assertion compilation failures were fixture preparation
errors, not claimed product defects. Their private logs remain separate.

The mandatory gate now retains all previous names and requires at least 533
passed C# cases, including all 38 diagnostic, 21 maintenance, 8 native-proof and 16
framed-writer cases. Use current terminal `csharp-storage-final-test.log`,
`csharp-storage-verify.log`, `csharp-storage-android.log`,
`csharp-storage-security.log`, `csharp-storage-smoke.log` and
`csharp-storage-cutover.log`, with current source-bound receipts. Repeated static
independent review found no remaining actionable issue in the reviewed slice; it
did not run tests or certify the entire migration.

Actual native proof uses generated peers; storage HTTP proof uses TestServer,
while cancellation/shutdown/source-unavailable boundaries also use real Kestrel.
Neither establishes real Desktop/phone, emulator, Linux-host or full APK parity.
Complete those gates before final cutover approval. Readiness must stay explicitly
incomplete while any migration requirement remains pending.

Next: bounded background history/cache maintenance and full diagnostic/readiness
composition, then scalable upload state/backup, dictation, push/public relay,
C# tray packaging, full state/native/APK parity and the approved data-preserving
production switch. The full goal remains active.
