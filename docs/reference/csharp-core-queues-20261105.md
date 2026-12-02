# Portable C# queue coordination — 2026-11-05

Scope: Core storage for saved PC messages and native/shared coordination through
the existing command and claim journals. This is not complete HTTP/native/APK
acceptance. Runtime composition, attachment pinning and message/queue routes
remain pending. The running TypeScript deployments and capabilities are unchanged.

LegacyMobileQueue owns mobile-queue.json through IPrivateDocuments. Raw ordered
JSON preserves old message/receipt identities, optional fields, extensions,
attachments and unmatched UTF-16. It supports scoped enqueue/edit/reorder/remove,
pause/resume, explicit saved recovery and the old non-native worker with global
per-chat claims, fresh head checks, revocation purge and eight-chat fairness.
Native shared sources never schedule that worker or automatically migrate rows.

SharedQueue combines native pages, saved rows and private claim recovery. It uses
the exact ordered shared-queue command payload and combined revisions, preserving
explicit migrate/Send now/remove, durable reserve/claim/replace checkpoints,
source-scoped reconciliation and receipt-only retries. Native mutations use the
underlying source revision. Existing native Edit remains available; old saved
rows retain their original explicit recovery contract. Responses retain the
128KiB bound; no private original or native context enters public pages.

Queue work has bounded admission, owns raw JSON before a canceled HTTP waiter
can dispose its body, and drains admitted work before dependencies may close.
Synchronous close fences prevent queued owner commands; reads remain independent
of a blocked native mutation. SharedQueue does not dispose its borrowed journals.

## Evidence

scripts/server-core-queue-fixtures.mjs runs the unchanged TypeScript MobileQueue
and SharedQueue. Twenty-two legacy traces cover raw state, Edit, attachments,
revision/order/receipt conflicts, row/thread/byte bounds, pause ordering, dispatch,
quarantine, explicit recovery and revocation. Sixteen shared traces compare
native/legacy/claim views, coordinator calls, exact command replay, capacity,
unknown delivery and matching receipt reconciliation.

The reverse original-TypeScript reader opens126 C# legacy snapshots and39 shared
snapshots, reads1929 public pages and replays30 exact shared operations with
zero owner dispatches. Existing280 command/280 branch reverse bridges and111
claim snapshots remain required. Fixtures contain synthetic data only.

Independent review identified disposed raw JSON during canceled waiting work.
Deterministic held-writer regressions reproduced both enqueue and edit loss.
Additional red regressions reproduced lost-publication overwrite, an orphaned
dispatch reservation appearing queued, and malformed pause/receipt rewriting.
.local/csharp-core-queues-input-before.log records5 failures/332 passes; assertions
and existing positive journeys were retained while correcting implementation.

After a failed durable write, an exact owned pending publication is repaired under
the serialized storage gate before any subsequent publication or owner action.
Unowned dispatch reservations become uncertain; repair never calls an owner.
Post-delivery settlement failure remains504 command_outcome_unknown. Malformed
typed pause/receipt fields are preserved without writes until explicit repair.
This is a deliberate safety correction beyond old write-failure behavior.

Repeated review also found empty-lane cleanup repairing another chat's pending
publication. A confirmed owner success could then become a known503 failure.
.local/csharp-core-queues-cleanup-before.log reproduces1 failure/339 passes.
That cleanup now releases only its volatile lane under the serialized lock,
without disk I/O. A regression requires confirmed success, one owner call and
zero cleanup writes while unrelated disk publication remains unavailable; the
next real queue read still repairs that pending snapshot before publishing it.
Final independent read-only review found no remaining actionable issue in this
Core slice; the reviewer did not independently execute the tests.

Lifecycle regressions also require owned delivery settlement after caller cancel,
shared disposal completion, final device rechecks after a blocked durable writer,
fresh head checks after editing, global chat exclusion, no resurrection after
revocation, independent shared reads and one dispatch for duplicate operations.
Standalone server-test passes340 cases with no skips. The aggregate, security,
isolated smoke and cutover evidence have separate logs listed in handoff; require
their successful terminal output for the current source before relying on them.

## Continuation

Compose this Core coordinator with the native queue/message module, device/source
admission, uploads/pins and the runtime facade. Then expose complete authenticated
message/queue/stop routes, retaining explicit delivery modes and uncertainty.
No full requirement is promoted from this slice: manifest parity, actual native
and APK acceptance, tray packaging and final approved cutover remain open.
