# Native C# queue commands — 2026-11-05

Scope: Infrastructure native Desktop/session queue operations, private image
transport and shared message/session preparation. Core queue/legacy coordination,
HTTP, retention composition and actual native/APK acceptance remain incomplete.
The source does not advertise queue support from this component alone. No model,
real profile, working chat, phone, service or production deployment is changed.

## Implementation

- NativeQueues uses the original current Desktop coordinator when available.
  It stages original pending context, confirms native storage/coordinator status,
  claims through the owner, and starts/steers the original native input. There is
  no raw queue writer for an owned Desktop chat and no Mobile dispatcher.
- Unloaded chats retain explicit direct session connection. Queue settings and
  input are separated as in the original adapter; edit/delete/reorder and
  start/steer/add acknowledgements are validated. History/queue inspection stays
  readonly and retains observed managed attachments before proving absence.
- Enqueue, edit, move, remove, Send now and recovery preserve text, plugins,
  files, both image representations, collaboration instructions, selection,
  source identities, pending order and original restoration metadata. Shared
  NativeOwnerRouting and NativeSessionSubmission prevent sender/queue drift.
- Core exposes the durable checkpoint port; native adapters await reserve,
  claimed and replacing before the corresponding owner operations. Actual Core
  QueueClaims integration retains the full original on an unconfirmed deletion.
- Per-chat native mutation lanes prevent simultaneous local full-state writes
  from overwriting one another. Reads and other chats stay independent; the
  action limit remains sixteen. Canceled waiters and drained owners release
  their lanes. The external Desktop/client race remains non-atomic: the original
  native full-state handler has no revision CAS. Do not claim cross-process
  atomicity, and retain fresh revision/owner checks plus durable recovery.
- Final RPC/IPC writers check source/device/owner and queue shutdown admission.
  Known pre-wire401 stays known; partial frames and admitted readback loss stay
  uncertain. Queue-scoped CommandContext carries the same synchronous closed
  fence into delegated ordinary sends and session resumes. Stopping the queue
  does not depend on scheduling the later cancellation/drain worker.
- Images use no-follow owned files and stable identity/visibility checks. Both
  data URL and model path are retained privately, never in queue pages. A stat
  measurement validates each file before allocating image buffers. The complete
  pending+new-row envelope plus exact base64 lengths must fit12MiB before any
  image bytes are read; accumulated and final fresh-state checks remain. This
  transport limit is separate from general upload size/capacity policy.

## Evidence and intentional safety corrections

scripts/server-queue-command-fixtures.mjs executes unchanged DesktopCodex and
ServerCodex adapters:95 scenarios compare all semantic native writes and full
durable checkpoint arguments. They include55 Desktop and40 session scenarios,
active/idle enqueue, all mutations, rich context, selection/mode, missing or
changed claims, lost acknowledgements, recovery positions and new client IDs.
Eight actual desktopImage cases compare display bytes, metadata, paths and
individual bounds through real owned C# files; reads and measurements leave
uploads unchanged. Additional tests cover replacement/content races.

Two deliberate corrections preserve originals where old error classification
could falsely establish non-delivery:

1. Missing/malformed delete ACK during direct Send now is unknown, not
   queue_item_unavailable. Only an explicit deleted=false is a known consumed
   item. The real Core journal now retains its reserved original, including
   file/image/private input, and no start/steer is attempted.
2. Once Desktop acknowledged pending admission, source loss/cancellation or
   unavailable readback is unknown. A source change after that ACK cannot prove
   the message never reached native storage.

Real framed IPC tests hold the writer behind another request and revoke/expire
authority. All four queue helpers emit zero further bytes and preserve401.
Partial-frame cancellation retires the connection and stays uncertain.

Independent review found and closed an aggregate memory bound: eight individually
valid8MiB images were encoded before the common12MiB refusal. Its red test in
.local/csharp-queue-budget-before.log reports1failure/322passes and proves a byte
read was attempted before refusing a known oversized context. The corrected
preflight includes existing pending bytes and refuses before any image reads.

Subsequent review found synchronous shutdown gaps in direct and delegated
writers. Reintroducing those missing fences produces2failures/324passes in
.local/csharp-queue-shutdown-before.log. Tests invoke captured real final writer
callbacks immediately after Dispose, independently of cancellation scheduling,
and require source_changed plus zero writes. Final read-only review has no
remaining confirmed finding; the reviewer did not run the tests independently.

One existing speed HTTP setup returned500 once during a standalone run, before
its writer assertion. Unchanged reruns passed; no cause is proven and this is not
reported fixed. .local/csharp-queue-commands-speed-observation.log preserves it.
The original test now adds only bounded method/counter/timestamp diagnostics if
it recurs, without payloads, paths, IDs, longer deadlines or relaxed assertions.

## Continuation

The mandatory gate now requires326 C# tests, including all ten new journeys;
current standalone/aggregate/security/smoke/cutover logs are recorded separately
in docs/handoff.md. Complete manifest requirements remain pending. Next compose
the native port with shared/legacy Core queue state, command journals and upload
pins; then expose complete message/queue/stop HTTP semantics. Preserve explicit
saved-row recovery and never silently replay legacy messages. Full native SDK,
affected APK, tray and final cutover evidence are still required.
