# Local Codex interface audit

## Service speed observation and update, 2026-10-29

The installed Desktop's follower stream v11 includes `latestThreadSettings`.
The companion retains only its bounded nullable `serviceTier` scalar, discarding
instructions, permissions and other settings. It merges that observation with
`thread-follower-read-model-settings` only when both belong to the discovered
owner. Missing/reset/untracked observations remain unknown, not Normal. The
bounded status follower currently tracks up to 32 catalog interests; lack of a
followed snapshot disables speed editing instead of guessing an owner setting.

`thread-follower-update-thread-settings` v2 accepts a partial `model`, `effort`
and `serviceTier` update with `ifModelEquals`/`ifEffortEquals`. Explicit null clears
the tier; the live owner reports `default` afterward. There is no atomic
service-tier compare condition, so the BFF checks observed expectations before
writing and requires matching same-owner/account readback afterward. It does
not claim an atomic conflict guard against another client's simultaneous tier
change. Unknown ACK/readback is journaled without automatically repeating it.
Neither turn submission, navigation nor permission-policy fields are sent.

A dedicated test chat used `gpt-6-luna` / `low` and replied only `OK`. Its actual
catalog advertised the `priority` tier (Fast). An isolated loopback BFF with
temporary enrollment exercised authenticated HTTP Normal → priority → Normal;
both updates had matching owner readback, and replaying each operation returned
the same saved receipt. Model/effort remained unchanged. Desktop's selected
screen was not switched. The production BFF/device state was not touched.
Private evidence: `.local/continuous-composer/speed-live-read.json` and
`speed-live-route.json`. This verifies this settings route; it does not establish
original Android submenu parity, acoustic dictation or shared queue integration.

Audited 2026-10-28. The reference web project was read only. No Desktop bundle is
imported by this repository. Initial observations changed no running service;
the separately authorized composer verification is recorded below.

Follow-up during the explicitly authorized HTTPS deployment: Desktop build
`26.1023.6123.0` contains CLI `0.165.0-alpha.1.2`; the former bundled executable path
was gone. The BFF instead reused an already installed supported CLI `0.164.0`,
without expanding its version allowlist. Real authenticated read-only smoke passed
against the current Desktop: two ten-turn pages with zero overlap, bodyless 304,
IPC available during ten seconds without phone requests, unchanged loaded set and
zero write RPCs. This confirms the tested stable-CLI/current-Desktop combination,
not general support for starting BFF app-server with an unaudited 0.165 CLI.

## Evidence

- Installed Desktop CLI: `0.164.0-alpha.11.1`; reference Desktop build
  `26.1021.31345`. A separate managed daemon reports `0.164.0`.
- Generated the installed CLI JSON schemas with
  `codex app-server generate-json-schema --out <private-output>` and inspected
  `ThreadListParams`, `ThreadReadParams`, `ThreadTurnsListParams` and initialize.
- A fresh stdio app-server answered initialize in 273 ms. `thread/list` with
  `useStateDbOnly: true`, `sortKey: updated_at`, limit 10 took 5 ms / 21,818 bytes.
  A metadata-only `thread/read` took 2 ms / 1,226 bytes.
- Its `thread/loaded/list` was empty before and after all read operations, even
  while Desktop was active. Every catalog status was `notLoaded`. These are
  process-local statuses, not authoritative Desktop activity.
- `thread/turns/list` is available without resume. In a longer existing session,
  the latest page contained 10 turns / 310,079 local RPC bytes; the next page
  contained 10 turns / 31,969 bytes, with zero overlapping IDs. Therefore upstream
  pagination is real, but a turn-count limit alone does not bound bytes. Internal
  disk scanning cost is not proven by RPC payload size and is not claimed here.
- Both default and explicit-socket `app-server proxy` attempts with matching
  daemon CLI timed out after 12 seconds at initialize. The daemon was left running.
  This audit does not establish its control socket as a usable Desktop read API.

## Versioned private IPC

The installed/reference implementation exposes a user-local `codex-ipc` named pipe
on Windows. Frames are a four-byte little-endian length and UTF-8 JSON. Our probe
identified itself as `codex-mobile-read-audit`; it registered no request handler
and always refused writer/client-discovery requests.

Verified methods: initialize version 0, `thread-owner-discovery` version 1,
`thread-stream-following-changed` version 1, `thread-stream-state-changed` version
11 and queue broadcasts version 2. Owner discovery succeeded for four recent
sessions. Temporary follower interests were released after observation. Initial
full snapshots ranged from 40,907 to 5,009,127 local bytes; subsequent patches
ranged from 787 to 5,107 bytes in this sample. These are PC costs, not phone traffic.
Snapshot changes carry `conversationState` and `revision`; patches carry
`baseRevision`, `revision` and path-array operations. Runtime/requests/turn status
are the live source. Unsupported versions or revision gaps must become unknown,
not fake idle/completed states.

The reference uses native follower commands to forward start/steer/interrupt,
approval and queue operations to the discovered owner. The initial read-only
milestone implemented none of these writes. The composer addendum below records
the subsequently implemented and separately tested command subset. Native approval
and Desktop queue operations remain unsupported; the separate mobile PC queue is
described in the preview 0.6 addendum.

## Discovery limits and practical alternative

There is no verified complete cross-process active-only inventory. The bounded
adapter discovers owners for recent/selected sessions and can retain observed
active sessions. It must report `activityCoverage: observed` and show an explicit
coverage notice. Unknown old active sessions can be found by paging to them;
the BFF does not enumerate every transcript at startup to manufacture completeness.
The source schema also contains project-related RPCs; exposing a complete Desktop
project inventory is deferred until their local/remote semantics are verified.

Saved Desktop workspace/project preferences exist separately from app-server
history. Do not turn arbitrary directories in those preferences into a file API.

## Reference requirements carried forward

Reviewed the web project's demand loading, warm history, activity catalog,
passkeys, mobile header, last-session and regression documents; owner-follow,
history-state and warm-cache code; and existing ownership/history tests. Relevant
regressions are generation-guarded A→B→A, no message disappearance on refresh,
explicit recent membership, true turn pagination, deduplication, ten-minute idle
cleanup, cancellation, finite recovery and a title-based touch chat switcher.

The [official app-server documentation](https://learn.chatgpt.com/docs/app-server)
describes the supported stdio protocol and paged turns. Private IPC remains an
isolated, version-pinned dependency and is not a public OpenAI compatibility promise.
Private raw schemas/probes stay in ignored `.local/`; committed evidence contains
no conversation identifiers, titles, messages, paths or account details.

## Long-running observation check

A later 20-second real smoke exposed a 46,476,045-byte IPC snapshot. The original
16 MiB buffered decoder correctly refused it, but that also disconnected status
for other observed chats. A synthetic 19 MiB regression now reproduces that case.
The adapter uses pinned `stream-json` tokenization, discarding transcript strings
while retaining only the envelope, revisions, status fields and filtered patches.
Wire frames have a 64 MiB limit; projected status has a separate 512 KiB / 4,096-turn
limit. Fragmented UTF-8, large patches and status ordering have behavioral tests.

The subsequent real smoke stayed connected across all four idle-phone checkpoints.
It observed 11 chats, retained two prepared tails and issued no writer methods.
It received about 112 MB over local IPC in that run, while the six mobile requests
transferred about 56 KB; the largest retained status projection was 423 bytes.
Streaming reduces retained data, not the upstream wire cost. This private IPC
currently offers no verified status-only subscription. A stronger supported
status interface is preferable if Codex exposes one later.

An unsupported/oversized IPC stream degrades to unknown activity. Restart only the
new BFF after investigating a persistent IPC disconnection; automatic socket
reconnection is not yet implemented. Read history can remain available separately.

## Native composer addendum

Audited against Desktop `26.1023.6123.0` and the already supported read CLI
`0.164.0`. The installed reference owner dispatch and interruption implementations
were inspected read only. No additional CLI versions were enabled.

| Interface | Audited use |
|---|---|
| `model/list` / `plugin/installed` | Read-only catalog; at most 100 visible models and 100 installed, enabled plugins are exposed. |
| `thread-owner-discovery` v1 | Locate the existing local Desktop execution owner. |
| `thread-follower-read-model-settings` v1 | Target that owner for current model, effort and resumed state. |
| `thread-follower-start-turn` v2 | Target that owner with text, model/effort, native mentions and optional local images. New sends omit collaboration mode; an already-pending legacy payload retains its explicit mode. Preserve the operation UUID as `clientUserMessageId`; inherit thread settings without forcing the optional admission extension. |
| `thread-follower-interrupt-turn` v4 | Target that owner with `mode: user-stop` and an explicit `expectedTurnId`. |

These are narrow adapter calls, not HTTP access to arbitrary RPC or filesystem
methods. No command starts/resumes a thread or acquires ownership. Default and Plan
are collaboration modes; permission policy and working directory remain those of
the existing Desktop session. Selected plugins become native mentions on the next
message; the BFF neither installs nor globally enables them.

A send acknowledgement must name the expected method and contain
`result.result.turn.id`. A stop acknowledgement must name its method, contain
`ok: true`, match `interruptedTurnId` exactly to the requested turn, and contain no
`goalPauseError`. The owner can return `ok: true` with a null interrupted ID after a
race; this is deliberately not reported as accepted. Missing, partial, mismatched
and lost acknowledgements remain uncertain in the durable operation journal and
never trigger an automatic resend, including after BFF restart.

Current Desktop may send compact snapshots with an empty turns array. During the
live test, IPC reported running while the independent read app-server labelled
the active externally owned turn interrupted. Consequently the adapter resolves
only the latest persisted turn (`limit: 1`, summary view) and combines its ID with
the owner's running/waiting phase. Idle plus an interrupted persisted turn does not
offer stop. The owner still checks the expected ID, and the BFF validates the exact
interrupted ID in the response. Running and idle cases were verified live; waiting
and stale/mismatched acknowledgement cases have synthetic regression coverage.

An authenticated loopback BFF with separate temporary state was used only with one
human-approved test chat. During those isolated checks, the production BFF and
ordinary work chats were untouched:

- Sending one synthetic text request and repeating the same operation returned
  accepted twice, produced one owner send, one matching user turn and the exact
  requested assistant marker.
- A deliberate 30-second sleep was interrupted. Repeating the same stop operation
  returned the recorded accepted result with one native interrupt. The interrupted
  ID matched the expected ID; history showed interrupted and no completion marker.
- A 26-byte synthetic text attachment was uploaded and sent. The assistant read
  that file and returned its exact marker. No personal file or plugin tool was used.
- Read-only discovery returned eight models and 25 enabled plugins; owner settings
  succeeded for four inspected owners. This verifies discovery, not execution of
  each model, reasoning effort, Plan behavior or every installed plugin.

At the original composer audit, the Node suite had 27 passing tests, including authenticated routes, exact retries,
restart retention of uncertain delivery, changed-payload rejection, owner/version
targeting, strict acknowledgements, account/device attachment scope, an exact 2 MiB
upload, malformed large base64 and expiry. Live text-file input is verified;
image decoding, every file type, active-turn steering and real plugin execution
remain source-backed implementations without dedicated live acceptance tests.
This evidence is BFF-to-Desktop verification; Android emulator and physical-device
results must be reported separately. Temporary uploads expire after 24 hours and
are physically swept every minute while BFF is running, not retained as permanent
documents. Sanitized private probe reports remain in ignored `.local/`.

After deployment, a separate probe through the existing verified HTTPS origin
confirmed the same catalog, a 64 KiB synthetic upload and stable upload replay,
accepted message/replay with one user turn and the exact reply, and revocation of
the temporary device. It used the same authorized test chat. The existing paired
device, server identity and account epoch were preserved across the BFF restart.

## Preview 0.4 source boundary

The preceding live results belong to earlier composer/navigation verification;
they do not prove the final 0.4 candidate. The current source adds bounded async
question/answer projection, exact-owner answer delivery, selected-item tool details
and a newest-turn history supplement. Final live and emulator acceptance belongs
in [handoff](handoff.md), with provenance for the exact candidate.

Question forms come from published native question fields and matching user-answer
receipts. They are not parsed from ordinary prose or raw reasoning. Sending an
answer revalidates the current question, owner and account before the existing
native send path; it does not resume a conversation independently. Tool inspection
reads only the selected turn's newest twenty items and allowlisted published text
or diffs. No arbitrary argument/resource projection or command execution is added.
The latest history page can merge a single bounded newest-turn tail; older pages
remain summary-only. See [ADR 007](decisions.md#adr-007--phone-reference-questions-and-explicit-tool-inspection-accepted)
for exact limits and cache boundaries.

## Preview 0.5 subagent source boundary

The installed Desktop's descendant-list implementation calls native `thread/list`
with `parentThreadId` for direct children or `ancestorThreadId` for a tree. Mobile
uses only the direct-child operation with `sourceKinds: ['subAgentThreadSpawn']`,
`useStateDbOnly: true`, `archived: false`, `limit: 20` and descending update order.
The pinned 0.164 JSON schema omits the parent filter; runtime verification therefore
checks both a known parent and a nonexistent parent. Every returned relation is
also validated against explicit `parentThreadId` or the source spawn relation.
Conflicting links fail closed. Ordinary `agent_created_thread` and `forkedFromId`
are not subagent links.

Candidate read-only verification found three direct children and zero for the
nonexistent parent. Discovery admitted 4,736 bytes of native metadata and returned
939 bytes to mobile, using two metadata calls and no child turn reads. It took
3.6 ms cold and 0.1 ms cached; cache reuse made no source RPC. No child subscriptions
or post-initialization IPC bytes were added. Explicitly opening one child returned
ten history turns / 11,856 bytes in 191 ms. The native loaded-thread list remained
unchanged. These local timings are observations, not latency guarantees.

Independent native readers report these children as `notLoaded`; mobile presents
unknown unless an owner phase was already observed. Discovery does not subscribe
to every child merely to obtain status. Send, stop and question-answer operations
on a child return `subagent_read_only` before dispatch. No prompt or model turn was
sent during this verification. Sanitized probe reports remain in ignored `.local/`.
See ADR 008 for metadata, cursor, cache and navigation budgets.

## Preview 0.6 published work, current questions and mobile queue

The additional source audit used the pinned, read-only installed webview bundle
`app-initial-438d1df57f70.js` and the associated background-agent and activity-chip
modules in the reference checkout. Those files remain private reference material;
no Desktop renderer code or asset is shipped in Mobile.

### Published progress and participant identity

In `app-initial`, the latest-turn reasoning selectors around lines 323568–323590
read only `reasoning.summary`. `bla` promotes the first part to a heading when
multiple parts exist; `Rsa` around line 322209 extracts a Markdown heading or a
plain-text fallback. The compact progress headline is not `reasoning.content`, a
tool command name or the separate pet `update_running_summary` tool. Mobile emits
a bounded plain-text projection of the latest available published summary.

The native item schema and normalization around line 150926 distinguish:

- `subAgentActivity`: `id`, `kind`, `agentThreadId`, `agentPath`; kinds include
  started, interacted, interrupted and completed.
- `collabAgentToolCall`: `id`, `tool`, `senderThreadId`, `receiverThreadIds` and
  `agentsStates`, keyed by child ID. Prompts and state-message bodies are excluded
  from the mobile participant projection.

`subagent-activity-chip-group-2f48e06bd464.js` groups these events by conversation
ID and parent-turn key. It distinguishes event wording from current participant
status. Mobile follows that boundary: only an event in the current bounded item
window plus explicit direct-parent metadata creates a clickable participant.
Names do not establish identity. The latest event wins per child; unobserved
runtime status stays unknown. Listing participants never subscribes child streams
or requests their histories.

A read-only probe of the reported active chat found a published headline and
three direct participants. The mobile activity projection was 5,160 bytes and
took 161 ms in that local sample; no child item read occurred and the source
loaded-thread set was unchanged. These measurements establish the observed source
projection, not physical-phone rendering or complete event coverage. Only the
newest twenty native items and the first twenty direct-child metadata rows are
eligible; omission is explicit. The mobile page remains at most 64 KiB, with a
240-byte headline and at most twenty participants. Source admission is 4 MiB for
activity plus the existing 1 MiB child-metadata allowance.

### Pending forms and receipt coverage

`ConversationItemIndex.readUnansweredAsyncQuestions` around line 141572 selects
the latest in-progress turn; `$9t` around line 141178 rejects inactive turns.
`Kqn` around line 193446 indexes accepted structured question replies by source
question ID. Desktop's `l4n` around line 199064 only sets local `isSkipped`; it
does not send a tool response or mutate the source turn.

The previous mobile ten-turn aggregation could resurrect historical forms. A
second issue was reproduced in the reported active turn: a complete, separately
bounded read-only audit consumed five pages / 531,373 bytes in 33 ms and found one
question with one explicit answer. Its receipt lay between the leading thirty
and trailing twenty items, so the former windowed projection incorrectly called
it unanswered. No answer was replayed during diagnosis.

The candidate reads only the selected active turn, combines accepted receipts by
ID, and offers head-only forms only when the head/tail overlap proves continuous
coverage. Otherwise only tail-local forms can remain pending and the page reports
truncation. The reported chat then returned zero forms / 208 bytes in 237 ms while
its owner remained active, with the loaded-thread set unchanged. An unanswered
form outside that safe window can be omitted; this is not a complete pending-form
inventory. The current limits are ten summary turns for selection, thirty leading
plus twenty trailing items for one active turn, 4 MiB cumulative admission, a
five-second coalesced cache and a 64 KiB mobile page. Android also persists local
Skip state and fills question drafts with dictation without auto-submission.

### Native child interaction gate

`local-conversation-subagents-panel-tab-c778b555e7d4.js` passes the selected
background agent's `canInteract` into the child conversation renderer.
`local-conversation-background-agents-signals-ef0141d3efce.js` does not set that
flag merely from `subAgentActivity`; an explicit collab `spawnAgent` reference can
establish it. These source paths are not interchangeable.

Read-only owner discovery for three inspected children found two without an owner
and one resumed subagent owner. That proves neither that every child is writable
nor that a found owner permits the platform activity-only interaction path.
No child write was issued. Preview 0.6 therefore keeps all child views read-only;
the explicit legacy collab interaction path is not implemented in this release.
The clickable participant improves inspection and return navigation, not the
unsupported child's command capability.

### Queue protocol and the remaining idle race

The audited native `set-queued-followups-state` follower flow reaches
`turnCoordinator.acceptFromFollower` around lines 147452 and 165614. It supplies
a replacement array. No audited revision-checked append protects a follower's
stale copy from overwriting concurrent Desktop edits, so Mobile does not use it.
The new private queue reports `source: mobile-pc` and is independent of Desktop's
queue and ordering. Queue acceptance means durable PC storage, not model delivery.

The owner-local coordinator's `hmn.submitPrepared` around line 164100 checks
`getActiveTurnId` and `hasPendingTurnStart` for a `when-idle` submission. The
follower start handler around line 147553 instead calls `startTurn` directly.
The `TurnStartParams` schema has no atomic idle precondition and explicitly notes
that turn-trigger/parent-turn metadata is ignored when an already active turn is
steered. Desktop's `assertRequestCurrent` and `beforeSendRequest` are local
callbacks, not serializable follower request fields.

The mobile worker therefore verifies observed owner idleness before claiming and
again after send preparation, but a Desktop start between the final check and
dispatch can still turn the request into steering. This residual race is
documented; automatic dispatch is not represented as an atomic native queue.
The worker never resumes or acquires a writer. It persists claims before commands,
retains unknown outcomes without replay across restart, checks device/account
authorization, rotates bounded thread rounds and isolates unavailable owners.
Regression tests cover FIFO/deduplication, durable unknown claims, revocation,
concurrent edits, concurrent scope admission, starvation, byte/count limits,
late busy-owner rejection and observation recovery for older queued chats.
Exact queued/immediate message retries share their operation-ID payload boundary.

Sanitized read-only reports remain in ignored `.local/audit/`. Final release,
live queue dispatch and Android emulator evidence are recorded separately in
[handoff](handoff.md); the source audit alone does not establish those results.

## Recorded dictation audit

The installed original client (26.1023.6123.0) uploads a multipart audio file and
optional language through `/transcribe`; its main-process transport maps that to
the authenticated workspace backend's `/backend-api/transcribe`. No model name
is supplied. This is a version-sensitive HTTP route, not a public transcription
RPC in the exported 0.164 schemas. Only the narrow adapter uses it.

The transport obtains ChatGPT authentication through `getAuthStatus` with
`includeToken: true, refreshToken: false`, plus `account/read` workspace routing
and `configRequirements/read`. It requires a matching account identity, an
allowlisted HTTPS backend and known routing constraints. Managed application
network requirements need an explicitly supported transport; they are not ignored.
These reads do not resume, start or mark any conversation. Credentials remain in
PC process memory and never appear in the mobile DTO or diagnostic reports.

A synthetic 5.16-second spoken PCM16 mono 16 kHz WAV passed the real service:
HTTP 200 in 2,355 ms and an exact match to the known 63-character English phrase.
That probe uploaded only synthetic audio, started no model turns and closed its
owned app-server. The Android contract canonicalizes the WAV header to 44 bytes;
the original System.Speech file used an extended 46-byte header. The PCM samples
are unchanged. This establishes the provider/auth path; Android capture and the
authenticated mobile route require their own acceptance evidence.

## Shared native queue investigation (candidate disabled)

### Current installed-source follow-up: refresh and admission boundaries

The same pinned main bundle (SHA-256 9a4d6001... below) confirms:

- `loadMessages(thread, force=false)` at 68395 refreshes the native queue only
  when forced or when its cached read is absent. A loaded empty array is still a
  cache hit. `loadSubscribedMessages` at 68387 forces refresh, but it is invoked
  by the trusted thread-field `queuedMessages` subscription at 70172.
- Named-pipe removal at 51370 calls `removeQueuedMessage` (67623), which uses
  non-forced load. Native `AAe.w` at 72189 also accepts an existing cached array.
  Owner-transport `thread/queue/changed` at 72363 triggers refresh. No new
  externally callable forced-refresh/enqueue method was found in these handlers.
- The potential permission eligibility lead at `AAe.v` (72068) is restricted by
  `canEnqueue: !isCloudQueue || ...` at 72369. It is not evidence that Auto-review
  caused the local native queue's stale cache. Do not change a working chat's
  permissions or repeat live prompts to test that unsupported explanation.
- `acceptFromFollower` at 68462 retains existing outcome-unknown rows but otherwise
  replaces the queue with the supplied array. It does not compare a revision and
  can drop a concurrently added ordinary row. Therefore the full-state follower
  route is not a safe replacement for missing per-item enqueue/refresh operations.
- Active native Send now at 72450 steers with its queued ID and then deletes the
  native row, under the owner's existing coordination. Calling delete and send
  independently from a separate reader does not reproduce that coordination.

This was read-only inspection: no queue mutation, source settings change,
Desktop navigation, renderer injection or live prompt. The earlier live cache
failure remains unresolved; no synthetic test or permission selector closes it.

### 2026-10-29 installed-source refresh

Read-only package discovery now reports MSIX **26.1023.6621.0**, with internal
package version 26.1023.51421. The installed `.vite/build/main-CP9z2iYn.js` has
SHA-256 `9a4d60010bcceb6310ef6a357cae924db06df1babe3c4dd91310da2b5f39cf1f`.
It was extracted privately without changing Desktop or navigating any chat.
The older sibling extraction (26.1021.31345) is not the current installed source.

The refreshed queue still has native list/add/update/delete/reorder/start,
process-local row caching, and a `thread/queue/changed` notification refresh.
Named-pipe follower handlers still expose remove, clear and full-state replacement;
this inspection found no new forced-refresh/enqueue route that closes the prior
shared-view gap. No new live queue mutation was run, so the production gate below
remains unchanged. Source similarity alone does not prove current cache behavior.

The current `thread-follower-update-thread-settings` routes to next-turn settings
or active-turn permission updates. Its next-turn implementation can carry a
service tier; the model catalog schema advertises separate service tiers.
However, `thread-follower-read-model-settings` returns model/effort and ownership
fields, not the current tier or permission policy. Therefore the missing mobile
speed/shield controls are **not proof of a missing upstream mutation API**.
Implementing them requires bounded observation of current thread settings, actual
catalog/profile choices, explicit field-scoped updates and resulting-turn checks.
Do not equate service speed with effort, replace the entire permission object,
or expose cosmetic enabled controls before that contract is verified.

Private trace/inventory: `.local/continuous-composer/installed/`. No extracted
Desktop source or original APK assets are shipped in the native client.

The earlier audited 26.1023.6123.0 client and experimental 0.164 schema expose
`thread/queue/list`, `add`, `update`, `delete`, `reorder` and `start` with native
queued-item identities. A separate app-server successfully added a synthetic
Luna message; the existing execution owner consumed it after its active turn.
This proves shared persisted queue consumption, **not** Desktop UI synchronization.
The independent reader reports `thread.status: notLoaded` even when the Desktop
owner is running; it is not a global idle signal.

The formatted installed `main-BPBEjAxi.js` distinguishes two paths: the native
`wOe` queue at lines 71285–71766 and the legacy full-state follower queue.
Native queue visibility requires the `codex-app-server-queued-follow-ups` gate
and supported app-server version (85552). The renderer maps gate `2120612410`
into `serverQueuedFollowUps` (app-initial bundle 174392); a cached evaluation from
2026-10-21 contained `true`. This cached value does not establish the live gate.
The displayed row ID equals the native submission ID (`TOe`, 71766).

The named-pipe remove handler (50844) invokes owner removal, but its native cache
loader (67656, 71428) may retain an already loaded queue. A forced reload comes
from a `queuedMessages` subscription (69433) through the trusted Electron
MessagePort object RPC, or an owner-transport `thread/queue/changed` notification
(71593). No audited named-pipe enqueue or forced queue-read/refresh method was
found. The follower full-state replacement remains unsafe for concurrent edits.

The corrected bounded IPC projection retains a requested remove receipt. A live
probe still returned confirmed `removed: null` at 16:36:32 UTC on 2026-10-28,
while the dedicated test's actual 30-second sleep turn ran until 16:37:06. The
queued message was consumed in the following turn at 16:37:07. Thus that refusal
was not caused by an already consumed item. It does not distinguish a disabled
live gate from stale owner cache. A separate `queue/start` probe refused with
“resume the thread before starting a queued message”; no resume was performed.

Owner-side queue deletion and native automatic consumption share a process-local
dispatch mutex. Desktop's simultaneous explicit Send now additionally uses a
private Electron lock, unavailable to the follower remove route; the candidate
cannot promise exactly-once delivery against that separate manual race. Its
durable recovery and synthetic tests do not close the UI integration gap.

`RealCodex.sharedQueue` therefore remains false. The candidate is exercised only
by synthetic fixtures; production continues to identify its separate queue as
`mobile-pc`. Existing paused records are preserved without migration or automatic
resume. Ignored `.local/queue-audit/` reports keep sanitized timing and cache
evidence; they contain no proof of a completed shared Desktop/mobile queue.
