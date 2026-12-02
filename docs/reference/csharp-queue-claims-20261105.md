# C# queue recovery journal — 2026-11-05

The portable Core now owns native queue-claim checkpoints, private originals,
replacement identities, explicit recovery and read-only reconciliation. This is
a persistence component, not a dispatcher or a completed queue API. The native
queue adapter, legacy saved queue, shared coordinator, attachment pin composition,
general message/queue HTTP and actual Desktop/APK acceptance remain required.
No capabilities or production bindings were changed for this component.

`server-queue-claim-fixtures.mjs` executes the unchanged TypeScript `QueueClaims`
over 38 synthetic scenarios / 111 sequential snapshots. C# compares exact public
views, errors, checkpoint writes, recovery input and inspection identities.
Opaque native/replacement input retains its property order, unknown fields,
private rich input and unmatched UTF-16 units. Public saved-claim previews expose
only bounded text. Owned claim-wrapper property order is compared semantically:
an undefined JS constructor slot has no representation in persisted JSON and may
move when first populated after a reload. This does not change ordered command
payload hashes or opaque native input.

The real legacy class also reopens all 111 C# snapshots and performs 333 public
reads with a write callback that must never run. The mandatory wrapper requires
this reverse reader in addition to the existing command/branch/upload bridges.
These are private synthetic snapshots, with no real model or user-session access.

The state machine retains the legacy 24MiB original / 48MiB journal budgets,
per-lane/global claim limits, 60-second ambiguous-write quiescence, five-second
inspection reuse, source-scoped resolution receipts and verificationPending
versus dispatched-attempt distinction. Readers see committed immutable snapshots;
a failed reserve cannot remove native input or leak into another successful save.
An acknowledged owner action with failed persistence remains unknown. Native
absence/delivery proof must still come from the adapter; no text matching or
automatic replay is introduced.

Core owns admitted operations until settlement. Cancellation before admission
starts no work; later cancellation abandons only the caller's wait. Shutdown
closes admission immediately and shares a drain of outstanding work/checkpoints.
Escaped checkpoint callbacks close with their execution scope. Waiting callbacks
borrow an immutable JsonElement until completion; the owning copy is made after
serialized admission. A per-thread allocation regression proves a queued 1MiB
checkpoint allocates less than 128KiB before admission, rather than copying its
whole input for every waiter. Core also bounds outstanding journal operations.

Independent review reproduced three defects before their fixes:

- Already-canceled calls could still reserve/send (`ownerCount` 1 instead of 0).
- Native array-text previews lost `false` and 0 inside JavaScript coercion.
- A waiting checkpoint eagerly allocated 1049416 bytes for a 1MiB borrowed value.

`.local/csharp-queue-claims-review-before.log` records 302/305 passing before those
fixes. The current standalone gate passes 308/308 with no skips. Eight named
journeys also cover committed visibility, caller cancellation/drain, cold repair,
authorization after waiting for the writer and stale inspection versus recovery.
The JSON owning helper moved into portable LegacyJson; the native serializer
delegates to the same implementation and retains all previous 300 checks.
Independent final production review found no further actionable defects; its
small harness-cleanup finding was fixed without relaxing assertions.

One first synthetic run also observed a timeout in the pre-existing ordinary
answer queued-writer fixture. An unchanged rerun and subsequent full standalone
runs passed it. Its cause is unproven, not declared fixed by a retry. Bounded
test-only frame/reply/read counters and monotonic timestamps now accompany that
failure, preserving the original exception, deadline and assertions. Retain this
observation during later transport/native acceptance rather than treating a
passing retry as a root-cause explanation.

The first aggregate attempts then exposed CS0136 in that new test-only diagnostic
catch: its variable shadowed an existing failure assertion. A private runner log
now preserves failures before a fresh TRX exists; the catch name is corrected.
The focused migration gate passes all four Node entries, including the complete
308-case C# run and all state bridges. No pre-existing assertion was weakened.

The current aggregate passes 640 Node tests, all 308 C# cases without skips and
50 OpenSpec items. Isolated smoke builds cleanly and starts/exits only preview
8790 with private authority and incomplete readiness; cutover refuses135 pending
parity requirements. Source-bound security and these execution checks use
separate `.local/csharp-queue-claims-*.log` reports. Earlier security
receipts do not cover this new tree. All migration entries remain pending until
their complete acceptance; this component does not satisfy the whole queue route.
