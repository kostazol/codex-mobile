# Current-engine completion Push — server correction, 2026-11-08

## Root cause and selected change

Two current-engine sessions completed without
local or Cloudflare Push events. Both lacked a Desktop IPC owner. Read-only probes
against the deployed assemblies establish that gap; the ordinary shared native
API still returns their newest turn and actual runtime. Manual FCM tests bypass
the event-creation stage and therefore cannot establish completion coverage.

The local candidate composes NativePushSubscriptions over NativePushReader and
the retained DesktopPushSubscriptions. It reads thread/turns/list (limit 1,
itemsView summary, descending) and then thread/read (includeTurns false). Only
turn ID/status and runtime survive in the observation. There is no new RPC method,
HTTP route, writer operation, raw file watcher, Firebase credential or dependency.

Source-scoped reads are caller-owned and bounded: at most 32 tracked sessions,
64 pending reads, four concurrent reads and an eight-second read/verification
budget. Per-entry serialization prevents a delayed old read from overwriting a
fresh verification. Idle/unknown unqueued entries can retire for recent sessions;
source change cancels and drains the previous registration. Disposal also joins
held final verification calls before disposing shared synchronization resources.

Native status owns completion once a valid baseline exists. Desktop input events
remain independent; unsupported native status retains the original Desktop
fallback. A first completed snapshot, loss/recovery, interrupted or failed turn
never fabricates a completion. Native/API availability is distinct from an IPC
owner, so an ownerless CLI/project session can still be observed.

Core PushObserver retains its five-second settling and complete native/Desktop
queue gates. The optional IPushCompletionVerifier adds a fresh idle/turn-ID read
after queue acquisition and again in serialized durable outbox admission. A new
turn in either interval rejects the old candidate. Event IDs, seen receipts,
phone encryption, permanent pairing and the external Worker/D1/FCM remain unchanged.

## Validation

The focused native reader and existing/new observer classes passed 51 cases.
The complete C# suite passed 787 cases, zero failed/skipped, using a new independent
legacy fixture corpus. Legacy readback checked 280 commands, 280 branches, five
readbacks and permanent phone authority. Tests cover ownerless completion,
no startup/gap replay, queued/legacy/malformed/truncated queues, idle ordering,
interruption/failure, new turns during queue/admission, Desktop input/fallback,
source replacement, the 32-entry budget and held-read shutdown.

A separate memory-outbox probe ran the fixed code against the real shared native
API for four minutes. It observed the previously completed test chat as an idle
baseline and the ongoing project chat as running. It emitted no old completion
and made no FCM send or production change. The requested optional repeated
10-second test had not occurred during that observation window. This is positive
real read-protocol/baseline evidence, not a claim of a newly observed live completion
or physical-phone acceptance of this candidate.

A separate real NativeCatalog read using the production Desktop observation
composition selected both affected sessions in its first page (10 recent rows).
Thus the ordinary observer catalog also reaches these ownerless sessions; this
read did not write a session or require a production restart.

Private raw evidence lives in .local/push-completion-fix (focused/full test logs,
TRX files, independent fixture paths/receipt checks and live/events.jsonl).
Pinned SAST and secret scans covered all seven changed/new C# files with zero
findings. Strict OpenSpec validation passed all 58 items. The closeout
verification-summary.json records exact source, compiled DLL and evidence hashes.
The impact plan recognized all changed paths (unknown: none); its full workspace
selection also contains independent unpublished work and was not used to claim
that those unrelated changes had been validated by this C# correction.

## Authorized PC-only deployment

The owner subsequently authorized updating this server without an APK/public
release, and requested that all required fix sources be committed separately
from the concurrent test/delivery rewrite. That is the scope of this operation;
APK/tag/release publication and source push remain held. The separate local
Android recovery controls remain unshipped.

Package 9b33215b-a4f9-40f2-92f2-7931be865348 contains the unchanged Bridge host
and the newly built self-contained Windows server. Its 365 runtime/host/config
members were sealed. Before production activation, the isolated port8797 process
reported source/storage ready; Preview retained its deliberate503/incomplete
migration gate. The exact seven verified C# source hashes were checked again
before packaging and activation. No Android build or full-suite rerun was needed.

The approved transition drained only the selected old Bridge/backend, verified
an offline56-file snapshot with46 completed attachments and no missing
allocations, then started the new package against CURRENT .local/bff state.
Permanent server/account/device refresh identities were compared and preserved.
No state rewind, new phone binding, Codex restart, Worker/D1/FCM or router change
occurred. The previous package is retained intact for current-state rollback.

At activation, Bridge62036/backend81480 reported ready. Authenticated loopback
readiness reported ready/source ready/storage ready. Public TLS health returned
200, unauthenticated session401 and private readiness404. The stable production
descriptor now selects this package. The current-user Run entry and matching
Startup folder entry were absent on live inspection, so no login startup was
enabled. Use the stable descriptor for lifecycle actions, rather than historical
PIDs or assumptions about a prior startup checkpoint.

Private operation evidence is selected by
.local/push-completion-server-update/current-plan.json, including plan.json,
result.json, postcheck.json and activation.json. The prepare helper's first
Preview probe incorrectly expected production-ready200; the retry preserved the
existing503 gate and explicitly checked both source/storage. Runtime activation
succeeded before a missing optional Run-entry lookup interrupted metadata
finalization; the finalized receipt reverified the exact running owner, all sealed
files, original source hashes and permanent keys before updating the descriptor.

A new completion arriving on the physical phone remains owner acceptance; the
local and real-read evidence above does not claim that a notification has already
been displayed on the phone. No new APK is required for this PC-only correction.
