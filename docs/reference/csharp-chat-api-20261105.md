# C# message, queue and stop API — 2026-11-05

Scope: compose the existing native message/queue modules, portable saved/shared
queues, command and claim journals and attachment retention into four HTTP routes:
POST messages, GET/POST queue and POST stop. This is synthetic acceptance of the
assembled implementation, not actual Codex/profile/APK or final cutover acceptance.
The TypeScript servers, phone binding, startup and Windows host remain unchanged.

## Ownership and compatibility

- Thin ChatCommandEndpoints normalize the existing Fastify schemas before Core
  computes ordered intents. ChatWire preserves field order, strips unknown fields,
  retains UUID URNs and UTF-16, validates scalar/array coercion, nullable unions,
  enums, Unicode lengths and existing byte budgets. Raw queue JSON uses the legacy
  writer so unmatched UTF-16 never becomes a replacement character on the wire.
- ChatMessages preserves explicit now/queue behavior, native pending admission,
  idle immediate delivery and legacy waiting fallback. Only queue_waiting may fall
  back after an idle send attempt. Unknown outcomes never enqueue a second copy.
- ChatQueues binds captured device/source authority to shared read/mutate/claim,
  explicit saved recovery and native history/queue inspection. Ordinary fallback
  Edit/move/remove/pause/resume remain supported; shared-only actions remain501
  for a source without shared support. Stop pauses the fallback queue before
  invoking its original owner; native shared stop remains the owner's user-stop.
- AttachmentDispatch retains the original pre/post-dispatch distinction. It pins
  before dispatch; definite refusal unpins without inventing success, unknown
  sends retain originals, native queue ACK confirms pins, and immediate queue
  delivery retains/unpins. Post-dispatch metadata failure remains unknown. A
  transient disk error cannot authorize another message or remove its only file.
- The native facade exposes the already implemented modules through portable
  ports. The production factory shares catalog/session/retention instances and
  uses the original bounded, no-follow pending-state reader and image adapter.
  NativeMessages stop preserves Desktop expectedTurnId/user-stop and direct
  session interrupt. NativeMessageOwner carries final authority to the actual
  framed writer. No independent owner queue writer or automatic native dispatcher
  is introduced.
- All actor/storage admissions close synchronously before host drain releases
  the state lease, preserving the existing attachment close contract. Admitted
  operations retain their bodies and settle journals after caller cancellation.
  A source transition pauses saved rows without rotating permanent phone keys.
  Command admission reads identity without entering store synchronization while
  a queue/store owns its gate.

## Evidence and review corrections

scripts/server-chat-api-fixtures.mjs executes unchanged Fastify production routes:
83 cases (39 message,38 queue,6 stop) compare accepted/refused wire forms, normalized
source calls, exact persisted intent hashes, now/queue/idle/busy behavior, unknown
delivery, replay, public pages and ETags. Existing legacy/core/journal bridges
remain mandatory. Opaque fake native revisions are independent source markers;
ordered request hashes are checked separately against the actual command journal.
This avoids making a typed test DTO's property order into fake native state.

Eight Kestrel cases exercise the production NativeCodexSource facade and actual
NativeMessages/NativeQueues over synthetic native RPC/owner peers: Desktop and
direct-session send, enqueue, active stop, idle refusal and no owner redispatch.
Eight additional real-upload HTTP cases cover pin/retention/refusal/unknown and
metadata failures. Two caller/shutdown cases require owned-body completion and
the synchronous close fence to reach an already prepared writer.

Independent review found and closed:

1. Store synchronization during command admission could recursively pause the
   queue whose gate the command already held. The actual CommandAdmission plus
   saved queue regression reproduces the cycle in memory and requires bounded
   source_changed completion with pairing preserved. RequireCommandAsync performs
   only source identity validation. The ordinary route boundary still owns
   global pause/account synchronization outside those store gates.
2. Shared-only fallback actions could fall into ordinary reorder. All three
   actions, with/without index, now preserve the original501 behavior.
3. Fallback Edit used an unguarded context after ChatQueues close. A held saved
   writer regression now requires refusal and the unchanged original text.
4. Opaque claim client IDs bypassed the UTF-16 decoder. Explicit recovery now
   retains an unmatched surrogate instead of becoming an unknown operation.
5. Native capabilities omitted ownerModeInheritance, so the actual APK blocked
   send despite a working HTTP route. Pair/session/composer now advertise the
   implemented inheritance; native plugins remain discoverable too.

The red account/lifetime regression is recorded in
.local/csharp-chat-api-admission-before.log (2 failures/339 passes; one is the
existing attachment immediate-close check, whose assertion remains unchanged).
.local/csharp-chat-api-review-before.log captures the other lifecycle/capability
failures. The nullable-union and shared-only-action red logs retain their exact
Fastify differences. Existing accepted assertions were not weakened.

The last review also required stop tests through production NativeMessageOwner,
not only direct DesktopOwnerCommands. Both framed-writer loops now include that
wrapper and require revoked/expired authority to emit no new frame, and partial
dispatch to retire its connection and stay unknown. Final independent static
review has no remaining actionable finding in this slice; it did not execute tests.

## Android contract and completion boundary

A production native facade/Kestrel case exports only public capabilities/composer
to artifacts/feature-fixtures/csharp-chat-observed.json. No account identity,
credentials, private policy or developer instructions enter the artifact. The
server bridge requires exact equality with contracts/fixtures/csharp-chat.json.
Android StateTest decodes that same committed public fixture through WireJson and
the real MobileController, then requires a send with inherited mode and preserved
draft semantics. Existing unsupported-inheritance negative coverage remains.

Standalone363 C# cases and Android JVM/lint pass. The final aggregate/security/
smoke logs are separate and source-bound; see handoff for current commands and
require successful terminal output. Build, synthetic RPC/HTTP and JVM do not prove
actual native or Compose/physical-device acceptance. The complete migration ledger
still blocks cutover. Remaining work includes storage/pin/background maintenance,
PC recovery endpoints, goals/create/rename/fork, transcription, push/public relay,
diagnostics, C# tray packaging, full parity and the final approved switch.
