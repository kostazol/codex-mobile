# Mobile API v1

### Hybrid live event waiting

Optional `capabilities.liveEvents` advertises authenticated, source-fenced
`GET /v1/events/stream` (SSE `text/event-stream` with `: connected` / `: keepalive`
heartbeats, `X-Accel-Buffering: no`, and `event: changed` JSON payloads) and
`GET /v1/events/wait` (long-poll fallback). Accepted query parameters are
`threadId`, `catalogRevision`, `historyRevision`, `activityRevision`, and
`keepaliveMs` (for `/stream`) or `timeoutMs` (for `/wait`, `1000..25000`, default
`15000`). Both routes are backed by an in-process event hub subscribed to native
App Server notifications, Desktop IPC changes and command invalidations, perform
bounded read-only revision checks without starting or resuming chats, and emit
`{changed, catalogChanged, historyChanged, activityChanged}`. Older Bridges omit the
capability and Android falls back to its 5-second polling cadence.
The server coalesces notification bursts and spaces revision checks at least
one second apart while subscribed, with a five-second fallback probe when idle.
Android cancels retired streams and observes their updates with automatic read
backoff.

### Scheduled tasks on a paired PC

`capabilities.scheduledTasks` enables the authenticated, source-fenced
catalog. An absent flag leaves ordinary chat navigation available. The
optional thread fields `automationId` and `automationName` identify a
verified run. The saved PC and ID form the grouping key.

- `GET /v1/automations` returns `tasks`, PC `timeZone` and `canCreate`.
  Each summary has an ID, name, kind, status, RRULE, opaque revision, run
  count and edit/run flags. Project ID, model, effort and next/last run
  timestamps in epoch milliseconds are optional. Lists omit instructions.
- `GET /v1/automations/{id}` returns `task`, `prompt`, `timeZone` and up to
  twenty `runs` in descending time order. Each has a chat, status, creation
  time and manual indication. Pass the opaque `nextCursor` as `cursor`.
  Changes to the snapshot invalidate continuation.
- `POST /v1/automations` accepts a fresh UUID `operationId` and `action`.
  Use `create` with name, prompt, rrule, ACTIVE or PAUSED status and an
  optional local projectId, model and reasoningEffort. Creation defaults
  to gpt-5.4 and low effort. Supported schedules are hourly intervals
  1–24 or weekly days with one PC-local hour and minute. Other actions
  require taskId and the exact revision. An `update` supplies name, prompt
  and rrule and can retain an opaque schedule. The remaining actions are
  `pause`, `resume` and `run`. Return a journaled CommandResult. A manual
  run explicitly creates a separate local chat and returns its thread.
  It does not advance Desktop's schedule. Refresh after an unknown outcome.
  Never reissue an uncertain command with a new ID.

The adapter reads local, unbound definitions and recorded runs from the
verified Desktop schema. Unsupported targets remain view-only. A missing
task returns 404, a stale task 409 and unsupported operations 501.
Unavailable snapshots return 503 and do not suppress ordinary chat rows.
Private Bridge state retains only manual associations and their source,
operation and time. No client-supplied path, raw tool or SQLite write
is accepted.

Server migration scope is ADR067: C# PC BFF and Windows Bridge, with the existing
Cloudflare Worker implementation/D1/Firebase/public origin/tariffs retained.
`publicPushRelayDisposition` records that boundary; its acceptance is compatible
PC integration, not a C# cloud deployment or state transfer. All existing push,
authorization, durable-state and native-client contracts remain required.

Use the current Android APK with the current C# PC server. The server exposes one
wire contract for the pair. Stored pairing, drafts, command receipts and uploaded
files retain their existing recovery rules.

The Android overview reuses the active PC catalog and project endpoints.
Combined search filters loaded chats locally and queries the PC for matching
project names. The project preview uses the same explicit filter as its full
folder. Creating from a row or the project picker uses the existing operation
journal. While visible, the overview can read Desktop status and first-page
activity for other saved PCs. These reads cannot launch Desktop or move the
active chat. Settings checks PC reachability through the existing health
probe for the visible computers. A notification change still requires the
exact pairing and current intent.

Android can keep several independently paired PC servers. The selected server
owns foreground navigation and chat commands. Notifications lists delivery
status for every saved connection and marks the PC active for chats. Delivery
actions target the inspected pairing and current notification intent. They
preserve the active chat connection. Android permission and channel settings
apply to the phone and appear separately. Each saved server with notifications
enabled can deliver Push. Each server
uses the same API v1 endpoints with its own saved device credential and private
chat state. Updating from a single-server installation preserves its credential
and saved workspace as the initial selection. Changing the selection keeps other
pairings intact. Logout and confirmed revocation clear only the originating
connection. Authenticated work and notification targets remain bound to their
originating connection across a selection change.

The Android Computers view checks the saved origin with credential-free
`GET /healthz` while visible. For a proxy that exposes only the API routes,
the established anonymous device-authentication rejection on `GET /v1/session`
also identifies a reachable PC server. The label describes the phone's
connection to the Bridge. Desktop application status stays in the PC details.

The saved PC details can change its HTTPS address using the existing pairing.
Android requests a fresh proof at the new address before sending its existing
refresh credential there. Bridge proves the address configured on the PC
independently of request headers. The app saves the address separately from
the original profile key, preserving the device ID, draft scopes, operation
receipts and notification binding. The old address can be unreachable.

Errors retain `error`, `message` and `retryable`, with optional
`requiredAction: "adapt_pc_server"` only for confirmed Desktop incompatibility.
Normal responses omit the field; older clients can ignore it. A current admitted
unsupported owner stream returns HTTP 503 `desktop_incompatible`. The same proof
during initial mutation acquisition, before dispatch, returns known HTTP 422
`desktop_incompatible` instead of creating an unknown-delivery lock. An exact
queue no-handler refusal retains HTTP 422 `command_rejected` and gains the action
only after the same owner/generation is reconfirmed by read-only requests.
Stored known refusals preserve the optional field across exact retries/restart.
Timeouts, owner replacement and possibly admitted writes do not gain a fabricated
compatibility verdict. Android uses typed metadata for an explicit localized
warning, separate from generic retry/unknown-delivery feedback. See
[checks and reporting](../docs/desktop-compatibility.md).

A shared App Server `thread/resume` refusal that identifies an existing active
writer during ordinary message submission returns HTTP 422 `session_in_use`.
The draft remains editable and the exact operation retains its known refusal.
The response explains that another App Server owns the chat and how to reopen
an ordinary Desktop in shared mode. Later failures after possible message
admission retain their existing delivery semantics.

The PC's private Desktop status observer admits the audited
`thread-stream-state-changed` versions 11 and 13. Both use the same bounded
snapshot/patch projection and owner, generation, sequence and revision guards.
Other stream versions remain unavailable rather than being treated as current
state; confirmed current-owner unsupported versions retain the explicit
compatibility cause. This is Desktop IPC compatibility; mobile API v1 and stored credentials
are unchanged. See [the live timeout diagnosis](../docs/reference/desktop-stream-13-20261115.md).

Queued Desktop writes use the method version established by the current admitted
owner observation: stream 13 selects `thread-follower-set-queued-follow-ups-state`
version 3, while the audited stream 11 path retains version 1. This selection is
bound to the owner and connection generation before dispatch; it does not probe
versions by replaying a mutation. An admitted stream 13 owner accepts the
existing queue payload through version 3. See [queue compatibility and evidence](../docs/reference/desktop-queue-v3-20261115.md).
Missing or changed queue-protocol proof before dispatch is a known HTTP 422
`command_rejected` when ownership remains current. Actual owner/source or
authorization changes retain their existing fences.

When the shared native app server reports an unloaded chat and the local Desktop
app tool confirms its exact latest turn and runtime, the composer offers queued
submission with inherited Desktop settings. Explicit settings overrides are
rejected before enqueue, and immediate actions that require the live owner
return the existing typed compatibility refusal. The shared native queue
preserves the operation UUID and the existing durable journal and does not
resume the Desktop chat. Activity and completion observation can use the same
exact Desktop read. Completion still requires a native completed turn and a
complete empty queue, and observation from different authorities cannot form a
completion transition.

For a separately owned Desktop chat, the composer may include the optional
`lastSavedDesktopSettings` display object with nullable `model` and
`effort`. These are the last persisted values from the matching native thread
metadata. Mobile hides this section when neither value is available. Selection
and submission still use the existing command authority and inherit Desktop
settings for ordinary queued sends.

The additive composer field `queueOnly: true` exposes that authority boundary
to Android before an action. Old responses use the full composer behavior
unless existing capability checks independently disable an action. Pending-only
Desktop queue rows expose `canMutate: false` and retain review and preview.
Native rows can still use the revision-checked `move` action within the complete
native queue. An index of zero prioritizes the next dequeue and preserves the
running turn. Android exposes this priority action independently of composer
mode. Immediate delivery of an existing native row uses that current row's
`canMutate` and `canSendNow` and remains subject to the server's owner checks.
The opaque revision compares each native `responsesapiClientMetadata` map
by keys and values. Key enumeration order can vary between identical reads.
Row order, inputs, metadata values and owner checks still participate. A
`recoverable` receipt in a mutation reply or a subsequent GET identifies a
saved original. Android retains the submitted correction separately from the
draft across navigation and restart. Dismissing it preserves any unresolved
operation. The server checks the revision again inside the native writer
before a change or immediate claim. The upstream write has no atomic
compare-and-swap against independent writers.

For ordinary messages, null `model` and `effort` inherit the owner's pair.
Android sends an explicit pair for a pending choice and preserves that
request across retries. A confirmed mobile choice becomes historical.
Shared Bridge submissions without overrides let the native writer resolve
the current settings. A closed or unloaded shared session invalidates its
cached settings. Passive observation starts before waiting for native reads
so delayed replies cannot overwrite a newer settings notification. When
owner settings are incomplete, Android may display settings from the latest
current turn of the same chat. Displaying them never creates an override.
An ordinary native queue row without its own pair uses the chat settings.

`queueOnly` restricts immediate composer commands and settings.
Android explains those restrictions in the composer actions menu. It shows
refresh guidance in the editor when the current composer options refuse sending
and the user has a draft ready to send.
After an idle submission, a qualified Desktop app server consumes the persisted
item through its native cross-process queue watcher. The Windows Bridge uses a
verified local protocol association for the qualified explicit wake path. That
request carries only the thread ID. An accepted reply confirms the queue item,
and exact retry returns its existing receipt even if waking the owner failed.
An unconfirmed native reply can also settle as accepted when one exact native
client ID, input and client metadata match a complete queue read from the
admitted source. The normal Desktop wake follows that confirmation. An
inconclusive read preserves the uncertain receipt, and neither path resends.

`POST /v1/threads/:id/name` accepts only `operationId` (UUID) and `name`
(trimmed, non-empty, single-line, up to 160 UTF-8 bytes). The additive
`renameThreads` capability advertises it. It uses captured account admission,
the durable command journal and the native `thread/name/set` command. Accepted
responses use the existing `settings` command result. A replay of an uncertain
receipt reads the current source name and durably confirms an exact match.
Recent and project list caches are invalidated after confirmation.

`POST /v1/threads/:id/archive` accepts only UUID `operationId`. The additive
`archiveThreads` capability advertises the [server-native archive](../docs/chat-archive.md).
Its result is `{operationId,status,threadId,archived}`: accepted requires positive
native confirmation and `archived:true`; uncertain does not claim completion.
Active work, incomplete queues and unknown authority are explicit refusals.
A Bridge-owned idle writer can release its native subscription. A verified idle
Desktop owner archives through the documented local app-tools
`set_thread_archived` command. Released writers use `thread/archive`. Both paths
require positive native catalog confirmation and share the same chat exclusion
with Bridge mutations. Both archived and unarchived native reads select the
exact chat's recorded model provider. Without the follower connection, fresh matching unloaded
readings for the exact terminal chat allow the native route. An intervening
foreign writer causes a known native refusal. A missing connection or target
returns `archive_unavailable`.
An exact unsupported-tool response returns `desktop_incompatible` with the
existing `requiredAction: adapt_pc_server` marker.
Exact retries/reopen reuse receipts; uncertain results permit affirmative
archive-state confirmation without redispatch. Private storage keeps the existing
settings action plus a distinct archive intent/hash for rollback compatibility.

The PC-only `POST /internal/storage/maintain` requires the existing loopback admin
key, an empty JSON body and normal source authorization. `storage-maintain` calls
it for CODEX_MOBILE_STATE. Concurrent requests/timer share one pass. It returns
examined/released/retained counts only. Exact committed operation/payload refusal
can release its unchanged pin; confirmed queue pins additionally require complete
stable history evidence. Delivered/observed paths remain retained, absent source
identities permit expiry, and unknown/mismatched/newer reservations stay protected.
It neither sends nor overrides uncertain delivery or deletes untracked files.

Durable success is independent of optional recovery and response authorization.
Push confirmation exposes active status only after `push-v1.json` commits; known
relay success with failed local persistence is retried as a local settlement.
An acknowledged and verified rename retains its accepted journal result even if
the captured token later expires; a refreshed exact retry does not rename again.
Queue-claim reconciliation retains its two-row budget while fairly inspecting
later eligible rows when earlier ones remain unknown or recoverable.

Android uses the same private file, encryption key and five-MiB byte budget
for all saved connections. Single-server installations continue to load the
original version 1 state. Saving inactive connections uses a version 2 envelope
containing the existing per-server payloads. Older clients report the envelope
as unsupported. Disposable read snapshots are evicted before durable state.
Admitted unsent drafts and completed attachment metadata are preserved
across more than twenty scopes; a lossy or oversized write is refused rather than
silently acknowledged. Disposable live history/activity caches use the same
count/byte/expiry policy as disk snapshots. Logout hides private UI before clearing
storage and tracks local cleanup and remote revocation independently. Failed local
cleanup prevents a new pairing until retry succeeds; remote failure is visible
without restoring the cleared credentials. A new explicit pairing can proceed
after local cleanup. Successful enrollment at the same origin retires its
previous in-memory revocation retry. Switching to another server or enrolling a
different origin retains the retry for the server that requested revocation.

Private BFF storage adds an offline `storage-backup` PC command, not an HTTP API.
It requires the selected BFF's canonical lock to be absent, takes that lock
exclusively, validates/snapshots matching JSON, indexed archives and actual upload
bytes, then publishes a user-only generated directory. Runtime lock/admin keys
are excluded; permanent device keys, unknown receipts, claims, pending allocations,
deletion plans and opaque old files are preserved. Snapshot metadata remains
private and restoration requires the exact original state namespace. No phone
credential rotation, source writer acquisition or automatic restore is involved.

`GET /v1/diagnostics` adds `storage`: measured available/reserved bytes and the
upload reserve floor, plus bounded counts for hot journals, physical indexed
archives, completed/pinned/retained files, incomplete transfers, deletion plans
and private queue claims. Counts contain no scope IDs, paths, filenames, messages
or credentials. `available:false`/null counts mean unreadable storage, not empty
storage; missing required archives never become zero records. Physical cold keys
may also have newer hot overlays, so those counters are not a unique-record sum.
These independent observations are not a transactional backup or integrity scan.

New data growth can return retryable HTTP 507 `upload_storage_reserve` or 503
`storage_capacity_unavailable`. Keep the same transfer ID and original bytes;
after repair, begin returns the confirmed offset. Identical overlap retries need
no growth admission. Existing verified files and essential metadata writes remain
usable below the upload floor. The reserve is not a file/history quota; chunked
uploads retain their nullable total size limit and all retained references.

The equivalent PC-only `GET /internal/storage` requires the existing loopback
administrator key and works without a native source connection. It is exposed
by `scripts/mobile.ps1 storage-status`, with `CODEX_MOBILE_STATE` selecting the
private state just as for the existing administration commands.

`GET /internal/readiness` uses the same loopback administrator boundary.
For a native source, the optional `nativeLoad` object gives RPC limits,
current occupancy, ordinary and background peaks, and process-local counters
for rejected calls, background waits, identity retries and source or catalog
invalidation. Its `events` array keeps the latest 32 rejections, retries and
state transitions in chronological order with the Unix time in milliseconds,
a fixed reason and occupancy. No thread, account or request data is included.

`POST /internal/codex-hooks` accepts a closed passive metadata object from the
project hook transport. Its fields are `event`, `projectRoot`, `cwd`, `threadId`,
`turnId`, `eventId`, `model` and `attempt`. All members are required. For
`PermissionRequest`, the last three are null. For question `PreToolUse` and
`PostToolUse`, only the event ID is present among those three. For a sampling
`PreModelRequest`, all three are present. Valid deliveries return 204. Only the
exact project working directory and an active matching local Desktop-owned
turn can contribute observations. The PC loopback administrator boundary
applies to both methods and the current source fence applies to observation.

`GET /internal/codex-hooks?threadId=…&turnId=…` returns `apiVersion: 1` and
`observation`. The latter is null when the requested turn cannot be verified on
the local Desktop owner. Otherwise the short-lived report contains the latest
`modelAttempt` (`model`, `attempt`, `observedAt`) and optional observation
times `permissionHookObservedAt`, `questionToolEnteredAt` and
`questionToolReturnedAt` in Unix milliseconds. A tool return is correlated by
its original tool-call ID. Hook fields are diagnostics. Confirmed requests and
composer settings retain their existing authority.
It checks the observed Codex source and readability of private storage indexes
without adopting a replacement source. It returns HTTP 200 when ready or 503
with source and storage status and fixed background failure counters. Public
`/healthz` continues to report HTTP process liveness.

PC-only `GET /internal/push` returns `{apiVersion: 1, push: {observedAt, capacity,
counters, events}}` without reading or mutating the Codex source. At most 128
process-local events contain only `at`, a SHA-256 `eventHash`, and closed
`stage`/`reason` labels. Counters retain aggregate outcomes for the process
lifetime. Observation failures distinguish identity, subscription, catalog discovery,
refresh and question reads using fixed reason labels without private exception
details. Optional catalog discovery failures do not stop existing Push follows.
The existing loopback PC-admin boundary and no-store policy apply; mobile
credentials and the LAN listener cannot access it. Use
`scripts/mobile.ps1 push-status`, selecting the installed private state with
`CODEX_MOBILE_STATE`. This read does not send or retry notifications.

Pair/refresh admission first validates the bounded credential against local host
state. Unknown credentials share a failed-login budget per actual socket peer;
recognized devices and live enrollments have separate ten-per-minute budgets.
Anonymous failures cannot block a valid refresh or exact pairing reply behind a
shared proxy. These limits never rotate the permanent phone key. Invalid inputs
do not invoke native account reads. Forwarded headers remain untrusted, including
for PC administration; no proxy/header trust or authentication scope is widened.

Command journal storage failures return HTTP 503 with
`error: "operation_storage_unavailable"` and `retryable: true`. Retry the exact
operation ID and payload. Before a durable reservation no command is dispatched;
after an owner result is known, retries persist that result without redispatch.
An accepted acknowledgement or confirmed refusal is exposed only after saving.
An unknown reservation surviving restart remains unknown and cannot replay. This
uses the existing Failure/CommandResult schemas. Indexed historical receipts use
the schema-two hot marker; the real schema-one reader fails closed on downgrade.

Attachment metadata writes and reads use retryable HTTP 503
`attachment_storage_unavailable` (507 `upload_disk_full` for ENOSPC/EDQUOT).
Transfer retries keep their operation ID and original bytes. Only
`attachment_admission_failed` proves attachment resolution/pinning failed before
any new owner action: a cached refusal permits a fresh explicit message intent,
preserving the draft, settings and files. Never classify a generic storage error
as that refusal. After an owner action, retention/confirmation failures remain
`command_outcome_unknown`/an uncertain CommandResult and cannot replay.

The private upload index migrates schema one to schema two without changing IDs,
scopes, bytes or pins. It reserves a path before creating data, flushes metadata
before acknowledgement, and records scoped deletion plans before unlinking.
Interrupted cleanup is restartable; retained/pinned and untracked legacy files
are never quota cleanup candidates. Older readers reject schema two. This private
migration changes no API version or phone credential.

Message branching is additive: capability `messageBranching` and message field
`branchable` advertise canonical assistant response actions. Explicit
`POST /v1/threads/:id/branch` accepts `{operationId, turnId, messageId}` and returns
`{operationId, action: "branch", status: "accepted" | "uncertain", thread?}`.
Accepted results contain the new normal chat. An uncertain result can retain a
known destination while readback is retried. Reuse the exact request; never create
a replacement operation after an ambiguous fork. No source message is sent,
no source writer is acquired and no raw native parameters are accepted. See
[the boundary/state contract](../docs/reference/message-branching-20261101.md).
Android keeps the displayed model and reasoning effort with the pending operation
locally. On acceptance that pair seeds the child composer. A regular new chat
uses the acknowledged first message's pair. Neither path replaces a newer local
choice in the destination chat or changes the native settings while browsing.

Optional `createThreads` enables `POST /v1/threads` with
`{operationId, projectId, fromThreadId?}` or
`{operationId, projectless: true, fromThreadId?}`. Exactly one mode is required.
It creates an empty chat in a fresh server-known project or explicitly without
a project; optional source-chat membership is checked again. Missing or unknown
membership does not establish projectless membership. Projectless native start
uses `projectId: null` and empty workspace roots, leaving the working directory
to the native server's defaults. No path, model, permission or arbitrary RPC
fields are accepted from the phone. HTTP 201
returns `{operationId, status: accepted|uncertain, action: create, thread?}`; an
accepted result includes the bounded ThreadSummary. Reusing the exact operation
returns its durable result, including after restart. Unknown native start outcomes
remain uncertain without redispatch. Existing read routes never create a chat.
Confirmed native `projectId: null` remains eligible for the projectless catalog
after restart when no explicit Desktop assignment overrides it. See
[projectless creation](../docs/reference/projectless-chat-creation-20261113.md).

The Bridge resolves saved local project assignments from the current profile
without requiring a running Desktop. A local SQLite settings database takes
precedence over legacy JSON, including for Desktop pending follow-ups. A failed
database read never reactivates the older file. A confirmed pre-dispatch project
refusal ends that creation attempt on Android. Unknown outcomes retain the
original operation for reconciliation.

In the managed shared profile, the Bridge reads supplemental project history
and synchronizes project assignments through the app-tools endpoint owned by
the verified shared Desktop. Another running Desktop can expose its own endpoint. When creation
includes a source chat, its verified Desktop assignment can resolve an omitted
native project ID. The Bridge refuses a projectless request from that source
if Desktop assigns it to a project or its membership cannot be verified. An
unverified source with an explicit native null yields HTTP 409
`project_membership_unverified` before any native creation.

Project synchronization keeps the original creation operation in its private
durable intent. A proven no-effect Desktop lookup refusal permits a new attempt
with a fresh Desktop invocation ID. A dispatched unknown outcome remains
readback-only across retries and restart. After a sidebar refusal, affirmative
native active-catalog evidence admits one Desktop availability notification.
Its account/creation-bound marker lives in a separate private sidecar, preserving
the strict previous membership document for rollback. Native
archive readback brackets this notification and reconciles an intervening
external archive through Desktop's archive-state observer. The ordinary Desktop
project move still establishes membership. Proven before-wire failures restore
notification eligibility. Unconfirmed readback remains pending across restart
without repeating the notification. Archive reconciliation retains its source
and owner fences when the project mapping is removed. A retryable Desktop
availability failure retains the affected intent and leaves the remaining
eligible intents in the bounded scan independently actionable. The HTTP creation
receipt is stable.
See the
[call-identity regression](../docs/reference/desktop-membership-call-identity-20261117.md).

In Desktop mode the Bridge yields a newly created or branched idle chat to the
Desktop coordinator by releasing its own native subscription. Direct fallback
commands retain that subscription through active work, queued input and the
completion Push verification window. The saved chat ID and command receipt
remain the same. [Desktop handoff](../docs/reference/desktop-writer-handoff-20261114.md)

Turns and root events require `view=desktop`. The `timeline` capability
advertises the availability of both source readers. Active turns carry
commentary and lazy action descriptors. Published reasoning headings are omitted,
with progress retained separately.
Known MCP/dynamic ActivityItem values may carry `groupable:true`; action categories
add `tools`. Failed/unknown tools, image views and interaction boundaries remain
standalone. Live group keys use their first source ID, while content references
change when children change. Optional `running` selects a current live group
indicator without transferring a tool body. Active PC indexes expire after two seconds.
`GET /v1/threads/:id/activity?view=compact` returns progress, phase, participants,
and goal without tool preview items. Missing or unsupported view values return
400 on turns, root events and activity.

`GET /v1/threads/:id/turns?view=desktop` can include `turns[].settings`
on active and completed turns. This optional addition keeps schema version 1.

| Field | Meaning |
| --- | --- |
| `model` | Required model ID recorded in that turn's context |
| `effort` | Required reasoning effort recorded in the same context |
| `serviceTier` | Optional tier recorded for the turn. Only an explicit `default` identifies Normal in history. |

Each value is a nonempty string of at most 200 UTF-16 code units without
whitespace, control characters or the replacement character. The PC matches
the native thread ID, active profile's local session file and `session_meta`
header. One scan of the last 8 MiB per uncached page considers complete
`turn_context` records for up to ten unique `payload.turn_id` values.
It reads only `model`, `effort` and `service_tier` from the matching payload.
The bounded cache checks source generation, thread, path, requested turn IDs
and file identity before reuse. Rollout paths and raw records stay on the PC.

When that pair is verified and the rollout supplied no tier field, the
server may read the active profile's existing indexed feedback log in
read-only mode. At most 96 recent feedback records for the exact thread
are considered, with a 32 KiB record limit, an 8192-character prefix
limit, 50,000 SQLite instructions and a soft 100 ms budget. The latest
matching sampling request must agree on thread, turn and model across
the tracing spans and event. Its explicit service tier describes the
request, without establishing billing or delivery. Unknown values stay
unknown. This evidence is refreshed independently of rollout caching.
No raw log data is returned or retained.

An unavailable file, an incomplete or conflicting model/effort pair, or
a turn outside the scan can leave `settings` absent. Missing, null, invalid
or conflicting tier evidence omits only `serviceTier`. The server can drop
settings to keep the original history within its response budget. A change
to returned settings updates the history revision and ETag while preserving
unchanged event windows and group references.

Android compares each field only across adjacent visible turns with evidence
on both sides. It shows the changes together before the later turn and skips
unknown values and gaps. These comparisons describe recorded turn contexts.
They cannot identify who changed a setting, reconstruct intermediate choices
or establish a model reroute during a reply. The composer selection describes
the next submission and never supplies missing history.

In Desktop IPC mode, QuestionPage carries supported live MCP tool confirmations
using opaque `mcp-confirmation:` IDs. These are described empty-object forms
from the current Desktop coordinator, independent of agent-question history. Choices
are `Allow once` and `Decline`, plus `Allow always` when the current request
explicitly advertises persistent approval through `_meta.persist`. Supported
advertisements are `"always"` or a bounded array of distinct `"session"`/`"always"`
scopes containing `"always"`. Missing, malformed and unknown scopes never offer
a persistent grant; free text/combined comments are rejected.
The unchanged AnswerRequest route revalidates source/owner/request/turn/content,
uses follower MCP-response v1 and confirms removal. Consent is never sent as a
user message. Only an explicit offered `Allow always` sends native
`accept`, empty content and `_meta: {"persist":"always"}`; Codex owns the saved
policy and its scope. One-time consent and refusal retain null response metadata.
Verification, URL/auth and field-bearing forms
are not simple confirmations. No raw tool arguments, private ambient metadata or
arbitrary response methods are exposed.

In the Desktop view, completed turns include `outline` (a grouped TimelinePage)
with visible user/question
boundaries, a final answer and opaque `group` nodes. Group fields are `id`, stable
presentation `key`, `kind` (`work` or `actions`), `count` (null only when partial),
`partial` and known action `categories`. Counts describe underlying source work,
excluding persistent user/question boundaries. `foldedBy` marks a visible shadow
boundary that moves into its original position when that group body is opened.
No closed descriptor contains its hidden command/commentary bodies.

Optional `actionKind` on ActivityItem and action groups distinguishes
`computerUse` and `github`. The existing `tools` category stays on the wire.
Only a recognized `cua_repl` JS call can supply `actionTitle` from its explicit
top-level display title (single line, at most 160 UTF-8 bytes, restricted text).
It is never derived from code or results. A Computer Use run forms a distinct
group whose caption follows the last running member or the sole member.
A group that mixes GitHub and unrecognized integrations keeps a generic label.
Successive successful named tools can also be grouped inside completed work.

An activity with `kind: "tool"` and `actionKind: "contextCompaction"` is a
read-only boundary with empty text and no detail request. A valid outer
`completedAtMs` means completed. An isolated start is current only during
an active turn. Otherwise the state is unknown. A marker inside folded work
stays visible through `foldedBy` just like a persistent message and does not
increase the hidden count. Neither the source summary nor replacement
context is transferred.

`GET /v1/threads/:id/turns/:turnId/groups/:groupId?cursor=` returns only the selected
body with `grouped:true, groupId`. Outer bodies may contain nested descriptors;
opening them is independent. Bodies aggregate PC source pages into at most 512
nodes/128 KiB. Root timeline pages retain 60 nodes/128 KiB. Continuations
are scoped to source/chat/turn/group/content revision. Invalidated references fail
409 and require refreshing the outline. `events?view=desktop` reloads/paginates
only the root outline. Global earlier-turn metadata stays at the top; a selected
body may expose its own earlier continuation. Source indexing is read-only,
bounded and cached on the PC. Failures return unknown partial counts or explicit
retry errors, never fabricated completeness or automatic raw-body fallback.

For long turns the PC indexes up to 32 source pages per window and stops
between pages after two seconds or before adding a page that would exceed
8 MiB. Both the history outline and the event route return the newest window
first. Use the opaque root `olderCursor` to page within it and then continue
at the first unread source page. Command groups stay individually expandable.
Counts spanning a window boundary are partial. A continuation alone does
not set `truncated`. The PC keeps native cursors private and reuses the same
bounded cache for earlier windows. An expired or invalidated window returns
`409 group_changed`. Reload the outline before continuing.

The history revision and ETag exclude the outline observation timestamp.
New content, settings and continuation changes still invalidate the validator.
The Android last-request action follows the same root continuations before
older turns and skips question-only answers. It limits a search to 48 reads
and 30 seconds, including one restart for a stale cursor.

Android history cache generation 11 requests a fresh body before reusing an
older projection's revision. Pairing, drafts and server credentials survive.

Optional capabilities.sessionStatus enables read-only GET `/v1/threads/:id/status`.
SessionStatusPage contains context used/window/remaining tokens and usedPercent
(nullable unknowns), up to eight quota buckets with nullable primary and
secondary windows (remainingPercent, reported windowDurationMins, resetsAt in Unix
milliseconds), independent unavailable reasons, truncation and observation time.
It is authenticated/no-store, bounded to 16 KiB, source/account guarded and never
resumes or marks a conversation read. A past reset is not automatic recovery.

Quota follows the active PC source. OpenAI uses the existing native account
quota read. Verified local Codex LB uses the Bridge's configured provider key
for a bounded `GET /v1/usage` on the verified origin, with redirects disabled.
Only `limits` entries with `source: "api_key_limit"` supply key quota windows.
The separate pool bucket uses the remaining percentages in `account_pool_usage`
for the five-hour and weekly windows, with null reset times. Global upstream
aggregates are omitted. An unavailable quota source leaves the independent
context measurement usable. The provider credential and upstream response stay
on the PC.

If a complete live context measurement is unavailable, a complete measurement
from the exact local thread's bounded persisted rollout carries `context.savedAt`
in Unix milliseconds. Android shows that time with the saved value. The source
path and rollout contents remain private. A complete live projection omits
`savedAt`, as does an unknown measurement.
No credential/account ID, cumulative spend or arbitrary RPC is exposed. Android
status is ephemeral and cannot leak an older selection through late completion.
The short native menu shows remaining quota percentages. The details sheet
shows context, full periods, reset dates and a countdown to `resetsAt`.
The countdown advances source `observedAt` using monotonic time since receipt,
independently of phone wall-clock skew. Missing or elapsed deadlines stay
unknown or pending. The client never restores a balance based on time alone.
Older APKs ignore `savedAt`.

The first section in **Status and limits** combines two independent reads.
The `/status` response stays unchanged. Android checks only the latest turn
in current history for the selected thread. It labels an `inProgress` turn
**Replying now** and a `completed` turn **Last reply**. Other states, a
conflict with current activity on thread, turn ID or phase, or a saved
snapshot alone leave the model and effort unknown.
**Reply speed** appears when the same reply has a confirmed tier.
**Next reply speed** uses the confirmed chat setting independently. A
saved speed for the model may be shown separately when this is unknown.
The sheet updates as evidence arrives.
See docs/reference/session-status-20261031.md for source and UI semantics.

Authenticated GET `/v1/threads/:id/working-directory` takes no query parameters.
It returns `{schemaVersion: 1, threadId, workingDirectory}`, where the directory
is the exact native `thread.cwd` (up to 32767 UTF-16 code units without control
characters) or null. The source/account-fenced read requests thread metadata
without turns and is never cached. It does not substitute a project path or a
parent's directory. The Android menu reads it only on explicit copy and keeps the
clipboard intact when the source cannot provide a working directory.

New native file transport is authenticated POST `/v1/attachment-transfers`
(operationId UUID, name, mimeType, size integer or null). It returns offset and
chunkBytes. POST `/:operationId/chunks` accepts offset and canonical dataBase64
(at most 512 KiB decoded), returning confirmed offset. Identical overlap is
idempotent; changed bytes/metadata fail 409. POST `/:operationId/complete` accepts
size and sha256 and returns Attachment only after complete exact-byte verification.
POST `/:operationId/cancel` accepts an empty object and removes only unfinished
bytes. Paths and device IDs are never caller controlled. Every request authorizes
the paired device. Disk-full returns 507; authentication/source changes remain
visible and preserve the draft. Transfer requests have a separate 1200/minute
device bucket so ordinary polling retains its existing 180/minute allowance.

Composer reports `fileUpload={protocol:chunks-v1,chunkBytes:524288,
maxFileBytes:null,maxAttachments:8}` when uploads are available. Null means no
total-file upload quota.
Total sizes are safe integers; Android stores them as Long. Incomplete transfers
and unused drafts expire after 24 hours. Retained history has no count/byte quota.
Existing private rich-queue and eight-MiB history-viewing safeguards are separate
from upload admission. See [transfer evidence](../docs/reference/attachment-transfers-20261031.md).

`ActivityItem.image` optionally carries one existing HistoryAttachment descriptor
for a native imageView in history, live activity and ordered events. Its itemId
equals the activity ID. Use the existing exact-item attachment endpoint for bytes;
no raw paths or bytes appear in events. Workspace reads require imageView source
provenance and retain authentication, image signature, size and path bounds.
Missing images keep a visible row. Projection generations refresh older cached
revisions that lack the optional field.
See [viewed images](../docs/reference/viewed-images-20261031.md).

Native push adds authenticated `GET /v1/push` (host/binding identity, active state,
last registration time/error), `POST /v1/push/register` (`token`, 32-byte base64url
`key`), `POST /v1/push/confirm` (`bindingId`, `challenge`), and empty-body
`POST /v1/push/disable` / `test`. No caller-supplied device ID or destination is
accepted: the current pairing determines the phone. Unexpected fields fail 400;
unconfigured service fails 501, unconfirmed test fails 409. Registration and test
are rate limited. `capabilities.push` is a boolean set only for configured BFFs.
Registration is not active until an FCM-delivered challenge returns through that
paired device. Firebase sender credentials never enter the mobile API or BFF.
The test reply confirms queueing, not physical receipt. See
[push service](../docs/push-service.md) for protocol, bounds and release gates.

`GET /v1/push/client-config` uses the ordinary authenticated device and source
fences and disables response caching. A configured Bridge returns
`{"firebase":{"applicationId":"…","apiKey":"…","projectId":"…","senderId":"…"}}`.
These are Firebase Android client fields for the package registered in that
project. The response carries neither the relay origin nor Firebase sender
credentials. A Bridge without client configuration returns `{"firebase":null}`.
An invalid, unreadable or conflicting configuration returns retryable
`503 push_client_config_unavailable`; Android retains its last verified
configuration for that exact pairing. Android treats a missing endpoint on
older Bridges as unavailable configuration. A denied or changed pairing cannot
supply configuration to another saved PC.

The Windows Bridge accepts the existing launch relay and an optional
`push-client.json` in its private state. The file is scoped to the relay named
in it and carries schema 1 plus the four Firebase Android client fields. A
configured deployment keeps the existing registration and signing identity
when the runtime client configuration is added for the same relay. A Bridge
without a legacy relay can consume the new relay at startup. A conflict with
the persisted Push identity leaves the existing state intact.

Android resolves the incoming binding against its enabled saved connections
before decrypting a notification. It identifies the source by the saved server
name or address and scopes system notification identity by connection and event
ID. A tap verifies the exact saved pairing and selects that connection before
opening its chat. Disabling notifications or removing a pairing affects that
connection's notices and pending work.

`POST /v1/push/receipt` accepts exactly four strings from the paired phone:
`bindingId`, `eventId`, `sealedDigest`, and `stage` (`received` or `posted`).
The digest is lowercase SHA-256 of the exact encrypted FCM `sealed` string.
The server verifies the authenticated device, current binding, source and
notification key, and a recent delivery with that digest. Accepted and
duplicate receipts return HTTP 204. A retired or unknown delivery returns
404, and a changed binding returns 403. `posted` implies receipt and a
successful Android notification post call. The records give no evidence
of a physical banner or user interaction. Android sends receipts through the
originating saved connection even when another server is selected.

The PC-only response at `GET /internal/push` includes recent `deviceReceipts`
with hashes of the event and device IDs and server acknowledgement times.
Two-day correlation is bounded to 1,024 deliveries, with up to 128 reported
receipts. The existing event payload, relay, and Android registration are
compatible with this addition. Receipt persistence failures are recorded
separately from delivery.

An explicit relay `403 binding_unconfirmed` during send marks only that Push
registration inactive and exposes `lastError: "push_binding_unconfirmed"` through
the existing status response. A transient relay failure or unrelated 403 retains
the registration. Existing pairing, host identity and notification keys survive;
the existing explicit setup recovery obtains a fresh delivered proof.

Encrypted v1 push events add optional `threadTitle` (single line, at most 240 UTF-8
bytes) and `occurredAt` (PC observation time in Unix milliseconds). The title is
source session metadata; no message bodies are included. Android uses title as
the notification heading, kind as its reason and observation time as its time.
Old events remain accepted; matching local metadata or a chat ID supplies a title.
The relay only sees existing ciphertext/routing fields; its wire API is unchanged.

Chat notification lifecycle extends the encrypted v1 payload with optional
`turnId`, `questionId`, `accountEpoch` and `targetEventId`. Completion and
exact-input alerts identify the relevant turn or question. A `dismiss` event
identifies an earlier alert through `targetEventId` and uses its own stable
event ID, the SHA-256 digest of `dismiss:<targetEventId>`. It is handled silently
and has a received receipt only. The phone matches the originating profile,
account and chat, persists bounded invalidation evidence, and removes only the
covered alerts. Fresh locally viewed results and resolved questions also
settle their notifications, including delayed alerts. Legacy v1 alerts without
the additional fields remain decodable. The opaque relay send envelope and
existing pairing credentials are unchanged.

Completion events describe a drained session queue, not each finished turn. The
PC waits one observation interval (at least five seconds), verifies the current
native queue including Desktop handoff rows, and checks that no subsequent turn
or input request superseded completion. Nonempty, truncated or unreadable queue
state cannot produce completion. Input events remain independent of queued work.
This policy changes only the PC observer; encrypted v1 and the APK stay compatible.

A completion remains pending through its original thirty-second verification
window until its final authority proof and durable outbox write succeed. Failed
proofs or storage failures retry within that window. Source changes, newer work,
unknown queues and expiration still prevent admission. Known failures before FCM
dispatch and explicit FCM rejection release the relay claim for bounded retry;
an unknown outcome after dispatch retains its claim and is never automatically
resent. These corrections do not change the encrypted event or relay wire schema.

Exact-ID diagnostic chat registrations are private, durable PC state. The
loopback PC-administrator-only `POST /internal/diagnostic-chats` route admits a
UUID thread ID, UUID run ID and dated TEST title before its first turn. Registered
chats produce no production input/completion Push, regardless of later names.
Tagged pending rows are checked again before relay dispatch. Registrations do
not expire or alter ordinary device pairing/self-tests. The relay/encrypted v1
wire contract is unchanged. Real Push acceptance uses isolated test state/devices
under the [diagnostic lifecycle](../docs/diagnostic-chats.md), never production
phone registrations. Existing legacy untagged outbox rows retain their previous
storage compatibility; setup must register before diagnostic work starts.

Android records deduplication only after the local system notification post
succeeds. A failed post can enqueue a bounded local worker containing the
existing encrypted event and current notification intent. Each retry validates
the current pairing and expiry again and uses the same notification identifier.
This local retry does not send to the relay or rotate registration credentials.
Initial temporary private-state read failures can stage only a strictly bounded
encrypted event envelope. A captured intent remains fenced; an unknown initial
intent must still pass every current binding, host/device, key and expiry check
after private state is readable. Enrollment callbacks retain their existing
setup-recovery flow.

A same-key renewal for a previously confirmed phone preserves observation and
encrypted admission for the existing 625-second proof allowance. Public status
remains inactive and relay dispatch waits for confirmation. Stored rows retain
their original one-hour expiry and skip inactive targets when serving another
phone. First enrollment, key replacement and an expired renewal allowance do not
authorize observation/admission. Explicit disable, revoke, key replacement and
source changes retain their existing removal boundaries.

Goal controls use additive authenticated GET/POST `/v1/threads/:id/goal`.
App-owned labels use native EN/RU Android resources and system locale selection;
unsupported languages fall back to English. The add menu orders Attach files,
Goal, Plugins. This changes neither the wire contract nor source-provided content.
Native Plus → Goal and Edit goal select a separate intent in the same message
editor. Send in that intent invokes this goal operation, never message delivery
or enqueue. Plus → Goal starts with a copy of the message text. Edit goal uses
the current objective and Cancel restores the original message draft. Goal
drafts and receipts stay separate from normal drafts and files.
Explicit replacement consent uses edit with the reviewed current revision; the
wire contract itself is unchanged by the editor relocation.
GET returns GoalPage: full bounded objective (16,000 UTF-8 bytes), native status,
usage, opaque control revision, allowed actions and explicit availability reasons.
`canCreate` requires a known empty writable goal. On a loaded thread, explicit
native goal-tool disablement removes create, edit and resume and leaves eligible
pause/remove controls available. The optional `unavailableCode` lets the client
localize a thread-specific reason.
The current goal page controls the available actions independently of a cached
composer mode. The client retains the revision check for an edited objective.
It never resumes a session. POST accepts operationId, expectedRevision, action
(create/edit/pause/resume/remove), and objective only for create/edit. Creation
requires the empty-goal revision and never overwrites an existing goal. It returns the ordinary
durable CommandResult (action=settings). No token budget, raw RPC, file path,
arbitrary status or model override is accepted.

Create inherits the current session settings and sets an active objective without
introducing a token budget. Edit activates the goal; pause only pauses continuation and does not interrupt
the current turn. Resume is available for paused/blocked/usageLimited, not
budgetLimited/complete. Clear does not delete history or queued messages.
Before activating a goal, the Bridge requires a positive thread-scoped native
goal-tool check. Failure reports `goal_tools_disabled` or
`goal_tools_unverified` before writing. App Server owns automatic goal turns
and goal completion. An active goal alone conveys no turn execution.
Long and file-backed objectives are not inline-editable. Usage-only updates do
not invalidate an editor; objective/status/budget/creation changes do. Per-chat
serialization and fresh checks narrow races; native set/clear lacks atomic CAS.
An acknowledged write with an unconfirmed readback stays uncertain. Retry with
the same ID only retrieves the durable receipt; it never replays the native write.

Installed Desktop 26.1027.3384.0 does not expose goal mutation over its local
follower protocol. Desktop-routed sessions return no allowed actions; POST fails
before dispatch and never falls back to another writer. The direct session path
has live set/clear verification. This is incomplete Desktop functionality, not
full goal parity. See reference/goal-controls-20261030.md in docs.
The 2026-11-01 follow-up defers the goal-resume fork fallback. No fork action or
destination-chat contract is added. Native EN/RU unavailable guidance directs
the user to Codex Desktop on the PC and identifies the implementation limitation.
Re-audit after upstream version/API changes or the next goal-transport change;
see ADR 045 and docs/reference/goal-resume-api-audit-20261101.md.

Current source contract is [ADR 020](../docs/existing-desktop-queue.md). The additive
`sessionConnect` capability enables authenticated empty-body
`POST /v1/threads/:id/connect -> {connected:true}` from explicit settings actions.
GETs and background maintenance never acquire a session writer. Production sends,
speed, stop and queue actions use the existing Desktop coordinator when available,
without navigation/restart, otherwise the direct native session adapter.
`messageQueue` exposes the original queue plus pending coordinator rows;
pending/sending maps to `dispatching`, confirmed waiting maps to `queued`.
Private original context and settings are never added to API responses.
An ordinary Mobile submission can resume a separate Desktop chat after a
matching terminal-turn read confirms Desktop released it. The server verifies
both queues are empty and no goal is active, resumes the same thread ID,
rechecks the terminal turn, native queue and goal, then starts one turn with the
original operation ID while excluding competing local mutations. A definite
writer conflict during resume or newly
observed work returns HTTP 422 with `desktop_handoff_waiting` and keeps the
draft. An unknown outcome stays fenced under the existing journal.

The additive composer field `canAttemptDesktopHandoff` offers manual takeover
for an exactly observed idle separate Desktop chat. Older clients can ignore it.
`POST /v1/threads/:id/connect?desktopHandoff=true` explicitly attempts this
handoff. The exact original terminal turn, queue emptiness and inactive goal
must still be confirmed before native `thread/resume`. It uses the same
thread ID, verifies managed ownership, and does not start a turn or change
settings or queue entries. A definite foreign writer refusal returns HTTP 422
`desktop_handoff_waiting`. The queue-only composer remains available on refusal.
Successful ownership readback supplies the current model, reasoning effort and
queue capabilities. A read-only composer refresh may observe a later release
while the visible thread's activity phase stays idle.

A queue request may return `action: send`
when immediately delivered; only waiting submissions report `queue`. Unknown
acknowledgements remain journaled and are not retried automatically.

A raw, exact broker `no-client-found` rejection of the matching queue request
proves that no handler accepted it. The server returns the existing HTTP 422
`command_rejected` known-refusal contract so the current APK retains the draft
without requiring unknown-delivery review. Recognition precedes selective frame
projection and rejects extra or duplicate fields. Missing-method successes,
lookalike errors, owner-produced errors, mismatched replies, partial writes and
lost acknowledgements remain uncertain; none authorizes another dispatch or a
different writer. Previously saved uncertain phone intents are not cleared or
resent by installing the correction; they retain explicit result review.

`MessageAttachment.linkTarget?` is the exact, bounded (4096-character) Markdown
destination published in an assistant message. The native renderer turns only
server-described destinations into file-action links. Preview uses the existing
authenticated attachment endpoint and workspace/provenance checks, never a path
supplied by the phone. The Android viewer accepts ordinary files up to 20 MiB.
Plain text shows up to 65,536 UTF-16 code units and marks shortened previews.
Saving a file reads its size and name for confirmation,
then streams the same authorized source without the preview limit. No local URL
is sent to the phone browser. Android history
and activity projection markers are now 2 to recover fields discarded by old
decoders even when the server revision has not changed.

Assistant `:codex-file-citation{path="..." ...}` output directives also use this
contract. The server projects supported citations outside code as filename
Markdown links with matching attachment descriptors. Citation paths are literal
filesystem paths: spaces, Unicode and reserved URI characters retain their exact
identity through encoded link targets. The source session workspace, protected
state exclusions and exact-item authorization still govern access. User text,
code examples and malformed directives remain readable source text. This is a
presentation correction; it adds no route or phone-supplied filesystem authority.

The PC source converts a standalone assistant `visualize` directive (default
or wide, with an optional string title) into an opaque
`codex-visualization:<digest>` link to its HTML attachment. The filename and
attachment identity are derived from the source path, independent of the title.
Android presents a labeled preview button.
The button opens the authenticated HTML attachment in a dedicated local viewer.
Visualization scripts and controls run in an isolated frame without app
credentials or external resource loading. Download saves the original bytes.

An explicit Markdown link to a PNG, JPEG, GIF or WebP screenshot in the same
thread's visualization storage keeps its label and original link target.
The image descriptor uses the existing preview, metadata and download routes.
Both artifact types must be direct children of
`visualizations/YYYY/MM/DD/<source-thread-id>` under the configured Codex home.
Each request resolves the native item again and checks the dated path and
single-link file identity. Image reads also check the signature. These links
give the client no directory listing or ability to submit a local path.

Ordinary files open with scripts disabled. For an openable `.html` or `.htm`
file with a server-provided link, Android offers a separate interactive preview
button after an authenticated, nonempty response of at most 8 MiB. It accepts
`text/html` and the PC server's generic `application/octet-stream`. Only a tap
on that button loads the bytes in the same isolated viewer without external
resources. System Back restores the file preview. Reopening the file requires
a fresh tap to run scripts. Download still saves the original bytes.

Android uses the attachment metadata and download routes for both preview and
Save as. A preview downloads only when the authenticated size fits the
Android viewer budget of 20 MiB for ordinary files or 8 MiB for native image
attachments and visualization documents. The client classifies verified preview
bytes locally. An oversized selection opens the download confirmation with the
verified name and size before any body request. On Android 10 and newer,
Download queues Android DownloadManager in the public Downloads directory using
a short-lived, attachment-scoped credential. The Android service owns progress
and completion. The PC validates the ticket's exact attachment, device, account,
source and issued metadata before streaming. Tickets expire after 30 minutes and
do not survive a PC server restart. Save as uses the document picker and the
existing exact-size streaming flow. Older PC servers and Android versions can
still use the picker. The base preview route remains available to installed clients.

Android renders authorized UTF-8 Markdown preview bytes locally, including
`application/octet-stream` bodies for `.md` and `.markdown` files. It prepares
formatted preview automatically through 5 MiB. Larger files within the 20 MiB
Android viewer budget start in source mode and offer formatting on demand. Both
modes initially show up to 128,000 UTF-16 code units. A shortened preview offers
the full searchable source through an explicit action. The formatting, search,
and outline for the formatted view use the same excerpt. Full-source clipboard
copy is available through 512 KiB. Existing export and download actions use the
original bytes.

The C# DTOs and route handlers define the current PC API. The TypeScript DTOs and
response schemas support the frozen test oracle and its synthetic fixtures, which
include the historical standalone queue response.
Verify includes current C# HTTP boundary checks and Android decoding tests.
Epochs and revision tokens are opaque strings, timestamps
are Unix milliseconds, and missing optional cursor/project fields are represented
by null. Clients ignore additive fields. The current mobile routes use the
`/v1` prefix. Session and health replies report `apiVersion`.

Pairing authorizes the PC BFF independently of the current Codex login.
`Identity.accountEpoch` identifies the stable host pairing namespace shared by
device sessions, command receipts and uploads.
Native source identity is internal. A source change invalidates pending responses
with 409 `source_changed`, without forcing re-pair, and pauses stored mobile queue
rows until explicit resume. Receipts and uploads retain their host/device scope.
Explicit revoke and access-token expiry still return 401. An already authorized
phone may use the host's current account; logout from Codex is not device revocation.

| Route | Access | Result |
|---|---|---|
| GET `/healthz` | public | Only health and API major; no account or session data |
| POST `/v1/auth/pair` | rate-limited one-use PC secret | `Session`; body: secret, deviceName, operationId (UUID) |
| POST `/v1/auth/address-proof` | rate-limited public, read-only | `{proof}`; body: deviceId, challenge (lowercase UUIDv4) |
| POST `/v1/auth/refresh` | rate-limited permanent device credential | `Session`; body: refreshToken, operationId |
| POST `/v1/auth/logout` | Bearer access | Revoke this device; 204 |
| GET `/v1/session` | Bearer access | `Identity` and capabilities |
| GET `/v1/threads?cursor=…` | Bearer access | `ThreadPage`; priority + ten recent, no transcript |
| GET `/v1/projects?q=…&cursor=…` | Bearer access | `ProjectPage`; up to twenty projects, optional name-fragment search before paging |
| GET `/v1/threads?projectId=…&cursor=…` | Bearer access | Ten chats belonging to this explicit project |
| GET `/v1/threads?projectless=true&cursor=…` | Bearer access | Ten explicitly projectless chats; mutually exclusive with projectId |
| GET `/v1/threads?q=…&cursor=…` | Bearer access | Catalog search over non-archived chats on this PC. Accepts the same project filters. |
| GET `/v1/threads/lookup?ids=…` | Bearer access | Current indexed metadata for 1–50 distinct comma-separated chat IDs on this PC. |
| GET `/v1/threads/{id}/turns?view=desktop&cursor=…` | Bearer access | `HistoryPage` with chronological turns, outlines and optional per-turn `settings` |
| GET `/v1/threads/{id}/turns/{turnId}/events?view=desktop&cursor=…` | Bearer access | Root `TimelinePage`; at most sixty source-ordered outline nodes / 128 KiB |
| GET `/v1/threads/{id}/turns/{turnId}/items/{itemId}/attachments/{attachmentId}` | Bearer access | Compatibility preview for installed clients, at most 8 MiB; no path or remote URL input |
| GET `/v1/threads/{id}/turns/{turnId}/items/{itemId}/attachments/{attachmentId}/metadata` | Bearer access | `name` and `sizeBytes` for the exact authorized attachment |
| GET `/v1/threads/{id}/turns/{turnId}/items/{itemId}/attachments/{attachmentId}/download` | Bearer access | Stream of the authorized attachment with `Content-Length` and `Content-Disposition` |
| GET `/v1/threads/{id}/turns/{turnId}/items/{itemId}/attachments/{attachmentId}/download-ticket` | Bearer access | Exact name, sizeBytes and short-lived ticket for one authorized attachment |
| GET `/v1/threads/{id}/turns/{turnId}/items/{itemId}/attachments/{attachmentId}/system-download` | `Authorization: Download <ticket>` | Stream matching the issued ticket with `Content-Length` and `Content-Disposition` |
| GET `/v1/threads/{id}/activity?view=compact` | Bearer access | Current turn, owner phase, optional published progress, verified participants, goal, and a bounded terminal failure. The `items` array is empty. |
| POST `/v1/threads/{id}/retry-turn` | Bearer access | Continue an exact latest turn after an interruption or a Desktop capacity error |
| GET `/v1/threads/{id}/usage-limit-continuation` | Bearer access | Read the continuation record for this chat and source |
| PUT `/v1/threads/{id}/usage-limit-continuation` | Bearer access | Schedule continuation of the exact latest quota-failed `{turnId}` |
| DELETE `/v1/threads/{id}/usage-limit-continuation?turnId=…` | Bearer access | Cancel a waiting continuation for that turn and suppress its automatic rediscovery |
| GET, PUT `/v1/settings/usage-limit-continuation` | Bearer access | Read or change this PC's automatic continuation setting |
| GET, PUT `/internal/settings/usage-limit-continuation` | PC-administrator, loopback | Use the same PC setting from Windows Bridge |
| GET `/v1/threads/{id}/edit-message?turnId=…&messageId=…` | Bearer access | Read-only confirmation revision and later-turn count for a supported initiating message |
| POST `/v1/threads/{id}/edit-message` | Bearer access + operation UUID | Revert from the confirmed turn and start the corrected prompt in the same chat. Returns a journaled `CommandResult`. |
| GET `/v1/threads/{id}/activity/detail?turnId=…&itemId=…` | Bearer access | On-demand command/output text for the exact selected source item, at most 64 KiB |
| GET `/v1/threads/{id}/questions` | Bearer access | Current active-turn questions with bounded, contiguous later-receipt coverage |
| POST `/v1/threads/{id}/questions/observe` | Bearer access | Attach shared App Server observation to the exact waiting `{turnId}`. Returns `204` and the client refreshes the question page. |
| POST `/v1/threads/{id}/questions/respond` | Bearer access + operation UUID | Explicit answer to the exact source question; `CommandResult` |
| GET `/v1/threads/{id}/subagents?cursor=…` | Bearer access | `SubagentPage`; up to twenty direct children, metadata only, at most 64 KiB |
| GET `/v1/composer/new` | Bearer access | Read-only `ComposerOptions` for a draft without a thread |
| GET `/v1/threads/{id}/composer` | Bearer access | `ComposerOptions`; models, efforts, modes, installed plugins and owner readiness |
| POST `/v1/threads/{id}/composer/prediction` | Bearer access | Request a suggested next message for `{turnId}` through the shared App Server. Optional `manual: true` allows a request for an unloaded chat. Returns `{turnId, text, settings?}` with nullable `text` and optional exact completed-turn `{model, effort}`. |
| POST `/v1/threads/{id}/composer/speed` | Bearer access | Explicit, journaled next-turn speed selection; no message dispatch |
| POST `/v1/threads/{id}/messages` | Bearer access + operation UUID | `CommandResult`; text/model/effort/optional legacy mode/plugin IDs/attachment IDs and optional delivery (`queue`, `now` or `prediction`). Prediction delivery requires `predictionTurnId` and the matching previous-turn settings. |
| POST `/v1/threads/{id}/messages/receipt` | Bearer access + original `MessageRequest` | `MessageReceipt`; only an exact committed accepted receipt, otherwise `{ receipt: null }` |
| GET `/v1/threads/{id}/queue` | Bearer access | Native `QueuePage` with `source: codex` and a separate projection of saved recovery items. If the queue read is refused and the exact chat is confirmed archived, the native rows are empty and saved rows and the revision are read-only. Read-only saved rows describe their saved state without advertising recovery actions. |
| POST `/v1/threads/{id}/queue` | Bearer access + operation UUID | `QueuePage`; revision-checked edit, move, remove, `send_now` or explicit saved-row recovery |
| POST `/v1/threads/{id}/stop` | Bearer access + operation UUID | Stop the observed active turn through its native owner; `CommandResult` |
| POST `/v1/attachment-transfers` | Bearer access + operation UUID | Start or resume a chunked upload at its verified byte offset |
| POST `/v1/attachment-transfers/{operationId}/chunks` | Bearer access | Append one chunk at its verified byte offset |
| POST `/v1/attachment-transfers/{operationId}/complete` | Bearer access | Verify size and SHA-256 and return the opaque attachment |
| POST `/v1/attachment-transfers/{operationId}/cancel` | Bearer access | Cancel an unfinished transfer |
| GET `/v1/diagnostics` | Bearer access | Numeric request/byte/cache metrics; no content or identifiers |

`capabilities.composerPredictions` advertises the optional prediction route.
Android requests it after a reply completes in a visible idle chat with an empty
editor. Tapping a completion notification can also request it after Android
confirms the saved pairing and matches the notification event ID to the exact
latest completed turn. The Add to chat menu requests it explicitly for the
latest completed turn of a reopened chat. For a loaded chat the server uses experimental
`thread/sample` with the exact turn ID. The App Server samples chat context on a
temporary fork and discards model responses that attempt tool calls. For an
unloaded chat, a request from Add to chat or a matching completion notification
can generate a suggestion in an isolated metadata turn from the saved exchange
without resuming the original chat.
Generation is bounded and matching requests can share a result. A stale,
unavailable or empty sample produces `text: null`. Android presents the
suggestion in the existing message field at the end of the conversation.
Scrolling up shows a single-line preview in the composer. Tapping the preview
or returning to the end shows the same offer. An explicit request shows its
progress in the activity row above the composer. The in-field cross dismisses the suggestion. Editing the text stores the
edited value as the current chat's local draft. If direct delivery is unavailable,
focusing the field makes the suggestion an ordinary draft.
The composer shows the verified model and reasoning effort before the user sends
the unchanged suggestion with its regular arrow. The Bridge accepts the native Windows
extended-length drive form of the active rollout path within the same local
session boundary. Resumed rollout names can include a native UUID suffix after
the exact thread ID. The rollout header must still identify that thread.
Android identifies the reason when direct send is disabled
and keeps the edit action available for the current suggestion. It submits a
text-only request with
`delivery: "prediction"`, `predictionTurnId`, `model` and `effort`, using the
regular message journal with the full original intent. If a rollback leaves an
older Bridge unable to read a pending prediction request, Android retains the
reservation for review. The Bridge checks that
the completed turn is still latest and starts a new idle turn. The regular
composer and suggestion editing remain available if direct delivery is unavailable.

Retry-turn receipts are shared by paired devices for the same source, chat and
failed turn. An existing accepted or uncertain receipt remains readable after
the latest turn changes. A new dispatch checks the exact current Desktop or
shared-session capacity failure, quiet writer, queue and source again. The
Bridge also discovers terminal model overloads in the active interactive chat
catalog, including unopened chats, when the machine-wide automatic continuation
setting is enabled. It retries the exact failed turn with empty
input after 30 seconds, then waits 1, 3 and 5 minutes after successive overloads
and repeats every 5 minutes until a turn succeeds. This private per-machine
schedule survives Bridge restarts and shares the manual retry receipt. A user
Stop, other failure, changed source or writer, archived chat, or uncertain
dispatch ends the chain. Disabling the default-off setting closes automatic
dispatch; manual Retry remains available for an eligible failed turn.

Compact activity adds the optional `canContinue: true` for the latest
`turnId` when the supported owner reports an idle chat and native history
shows that turn as interrupted. Send `{turnId, continueInterrupted:true}` to
request a continuation. The Bridge checks the exact latest turn and owner
again before starting with empty input and inherited settings. Both paths
return a journaled `retry_turn` receipt. The interruption request has a separate
identity from capacity retry, and repeating it returns the same accepted or
uncertain receipt without redispatch. Omitting `continueInterrupted` retains
capacity retry behavior.

The optional `capabilities.usageLimitContinuation` advertises the quota
continuation routes. GET takes no query parameters. PUT takes a JSON object
with `turnId`. DELETE takes only `turnId` in the query. A successful response
is `200` with `{continuation: null | {threadId, turnId, status, resetAt}}`.
`resetAt` is the available source-reported reset estimate in Unix milliseconds
or null. A deadline alone cannot authorize continuation.

The optional `capabilities.usageLimitAutoSettings` advertises the machine-wide
setting and manual quota-failure continuation. Both settings routes return
`{enabled: boolean}`. PUT accepts the same object. The value defaults to false
and persists in this Bridge's private state across restarts and account changes.
An authenticated device can read and change the setting while Codex is unavailable.
When enabled, Bridge scans the active source's interactive catalog, including
unopened chats, and tracks exact latest `usage_limit` failures. The old
per-chat PUT is available to older paired APKs while this setting is enabled.
Changing it to false closes automatic dispatch admission.

`waiting` means the Bridge has durably saved the exact target and checks quota
in the background. OpenAI must explicitly report
`ordinaryUsageAllowed: true` for the current account. For the verified Codex LB
shared provider, the Bridge records observed exhaustion and makes one attempt
after a fresh read on the same key shows both pool windows and reported key
limits have capacity. Aggregate windows can recover before an individual
model can run. Both paths require the current owner to confirm the same exact
latest turn. The Bridge starts one empty turn with inherited settings in the
same chat and keeps the original prompt and attachments in history.
`resumed` records native acceptance of the new turn. `stale`
means the target is no longer eligible. `uncertain` means the owner outcome
could not be confirmed, and that turn is not automatically dispatched again.
Manual continuation uses the existing retry-turn route with
`{turnId, continueInterrupted:true, continueAfterUsageLimit:true}` for a quota
failure. The action is independent of the settings and live quota read.
It shares the exact-turn automatic operation receipt. Both manual paths send
empty input and a native application context cue to continue the remaining
work. The previous request and its attachments stay in history.

History messages with `editableStart: true` identify a native prompt that started
its turn. The flag is advisory and absent for unsupported history. Current
compact activity advertises `canEditMessages: true` for eligible shared chats.
An unloaded chat keeps its ordinary activity phase and can still be previewed.
Only the confirmed mutation may resume it. The caller obtains
`{revision,laterTurnCount}` and explicitly confirms the rollback
before posting `{operationId,turnId,messageId,revision,text}`. The text must
contain a non-whitespace character. The ordinary message request text and body
bounds apply. The selected turn, its response and every later turn are removed
from the conversation before the corrected prompt starts. Local file changes
remain. The original source-approved attachments are reused.

The Bridge rechecks the owner, idle state, pending work and history revision
before dispatch. The pinned App Server has no atomic expected-tail condition.
An independent writer on the shared App Server may race the final check. The
exact operation UUID binds its immutable payload to a receipt. A lost
acknowledgement yields `status: "uncertain"` without replay. A confirmed rollback
followed by a known replacement refusal yields `409 edit_message_resend_required`
and the client retains the correction for explicit recovery.
The response action is `edit_message`. The journal uses the existing
`settings` action in a source-bound edit scope. It also reads records written
with the original `edit_message` journal action and preserves their outcomes.

The new chat composer catalog uses the selected PC's current authenticated
source. It returns installed plugins, supported models and reasoning efforts,
mode choices, permission intents allowed by known host requirements and the
upload protocol when composed. Selected model, effort, current permission and
speed are unset in the response. Android can read the latest matching project
chat's composer for a suggested pair. The catalog validates the suggestion or a
local fallback, and Android shows the concrete pair before the first send.
Selecting an intent remains local until Send. After creation Android checks the
pair against the real thread's composer options and includes both values in the
ordinary message request. The draft
catalog performs no thread metadata, resume,
settings or attachment mutations. Older servers can return 404 or 501.

After the first Send tap, Android exposes its own pending chat row in the
matching feed scopes. Leaving the editor does not cancel that submission or
change its source binding. A confirmed first send persists the real thread
shortcut alongside retiring the draft. The shortcut is reconciled with the
exact paired catalog row when it becomes visible. A known thread with unresolved
first delivery continues to open its local recovery draft, including from a
notification.

The message receipt route accepts the original message body so the server can
apply the send route's normalization and compare the complete intent, including
the chat and operation UUID. It looks up the exact authenticated device and
source binding. The route neither reserves an operation nor resolves uploads,
publishes an uncommitted journal outcome, wakes Desktop or dispatches a message.
A missing, conflicting, refused, in-flight, uncertain or unbound older receipt
returns null. Android can use a matching accepted receipt to settle its stored
command after a connection interruption, while keeping newer draft content and
unrelated attachments.

Every other route requires
authorization before it can return 404. There is no native RPC, filesystem or
arbitrary URL passthrough. PC-only `/internal/*` administration additionally requires
a separate locally stored random token and a loopback peer. A reverse proxy should
publish only `/v1/` and `/healthz`, not `/internal/`.

History and list replies have ETag; `If-None-Match` yields bodyless 304. Native
history grouping is presentation only: source event IDs, source-order
pages, partial cursors, `Turn.startedAt` milliseconds and exact activity-detail
identities remain unchanged. Nested disclosures never imply additional reads or
execution. Unsupported activity categories remain standalone rather than guessed
from command strings. See the Desktop history reference in docs/reference.

For completed turns, the explicit native final answer determines where the work
disclosure appears. Terminal subagent events arriving after that answer are
included in the same disclosure, with their original IDs and any verified
child links. Other later events remain in the root timeline. Sources without
an explicit phase retain their existing terminal-assistant grouping rule.

Thread titles and update timestamps come from source metadata. Following a chat,
sending or refreshing its queue/activity must not replace them with placeholders.
An unobserved chat is initialized by a bounded metadata read; subscription-only
refreshes preserve previously observed metadata.

Native rendering of both user and assistant message text handles supported Markdown links
and character entities natively. The API and offline cache retain the original
source, message identity and revisions. The full-message Copy action uses that
source. Android's selection menu copies the selected rendered text. Within a
Markdown list, a selection can span adjacent items and retains their line breaks
and any selected markers.

Android projects standalone assistant browser-completion and created-thread
directives at display time. Canonical labeled `codex://threads/<uuid>` links
resolve on the message's current paired PC when tapped. An exact authenticated
thread read can resolve a target outside the current catalog. This adds no chat
mutation or wire field. Literal examples in user messages and Markdown code keep
their source text.
An assistant visualization directive that reaches Android without a projected
preview link displays the localized preview-unavailable status. It confers no
attachment access. An authorized server-backed preview uses the existing viewer.

Foreground refresh revalidates the current tail, never replays missed events. Native cursors
are used unchanged for history. Recent-list cursors wrap the actual upstream cursor
and stable exclusion set with the issuing source generation. A direct recent
cursor from an earlier login or without a generation returns HTTP 409
`project_snapshot_expired`. Refresh from the first page.

Bounds: ordinary request body 8 KiB, message requests 128 KiB / 16,000 text characters,
transfer chunks 1 MiB requests / 512 KiB decoded, recent list 64 KiB,
history at most 10 turns / 16 MiB hard admission, with at most four complete
summary messages retaining the initiating request and latest responses. Ordered
events and explicit group disclosure retain other messages. Message bodies,
including final answers, are never clipped. Group pages normally target 120 KiB
between whole events and admit an individual larger message whole. `truncated`
reports unavailable source/preview metadata, not a shortened message body.
A hard admission failure is an error, never a successful partial answer. Native RPC
frames are capped at 16 MiB. IPC allows 64 MiB per wire frame but parses it as a
stream, retaining a status projection capped at 512 KiB and 4,096 turn statuses.
Native transcript strings are discarded during tokenization. RPC/IPC and outgoing response bytes are
measured separately. Metadata status can update before transcript text is persisted.

Errors use `{error, message, retryable}`. Android refreshes short-lived access once
on 401. Only explicit `device_revoked` or a verified replacement server identity
clears private state. Generic 401 and failed refresh preserve the saved key, pending
refresh operation, draft and view, with bounded retries. 404 returns an unavailable
chat and 429 requests a one-minute backoff.

The device refresh credential is permanent and does not rotate. The server stores
only its hash. Access tokens expire in five minutes; enrollment secrets remain
one-use and expire in five minutes. API v1 retains numeric `refreshExpiresAt`:
253402300799999 is a compatibility sentinel (year 9999), not an enforced deadline.
Existing non-revoked schema-1 records migrate without changing their keys or scope,
including records past the old thirty-day deadline. Revoked records stay revoked.
Pair/refresh exact replies cache for thirty seconds, with 409 on conflicting input.
A cached reply is used only while its access token is still current. Refresh can
safely issue another access token with the same device key after a lost response,
receipt expiry or BFF restart. Pairing is complete only when the phone saves its
first response; an interrupted initial enrollment can still require a fresh secret.

The Android pairing form accepts a local handoff URI in the form
`codexmobile://pair?v=1&origin=<encoded-https-origin>&secret=<encoded-code>`.
Percent-encode the HTTPS origin and one-use enrollment code as UTF-8 query
components. The link populates the existing form. The explicit Pair action
uses the same `/v1/auth/pair` request as manual entry. Keep enrollment codes
and complete links out of logs.

Model and plugin choices come from audited `model/list` and `plugin/installed`
reads, capped at 100
of each. Only installed, enabled plugins are selectable. Selection inserts native
plugin mentions for the next message; it does not install plugins or change their
global enabled state. Default and Plan are legacy collaboration modes, not permission
presets. Current Android has no mode picker and omits mode on new sends, preserving
the existing owner's actual collaborationMode through inheritThreadSettings. An
already pending legacy request retains its explicit mode and exact operation
payload. The existing session owns permissions and the working directory.

`pluginsAvailable` and `pluginsUnavailableReason` distinguish an unavailable or
incomplete plugin catalog
from a genuinely empty one. Plugin errors, including native marketplace load errors,
do not suppress models. Installed-plugin reads have a three-second deadline;
successful catalogs cache for sixty seconds and unavailable plugins retry after
five seconds. Concurrent catalog reads coalesce; account changes invalidate them.
Keep selected plugin IDs visible/removable during an outage. Sending those IDs
returns known pre-dispatch `503 plugin_catalog_unavailable`; sending without plugins
remains available when the owner and model catalog allow it.

For a new mode-omitted message whose model/effort differs from the owner, the BFF
conditionally updates only those two next-turn settings through that owner, using
both previous values. Desktop merges them into its current mode, retaining custom
instructions. The BFF verifies the same owner, selected values and account before
dispatch; it does not fetch or expose those instructions. A confirmed conflict is
`409 composer_settings_conflict` before message dispatch. An unknown settings ACK
remains uncertain and is not automatically replayed. These are two owner operations,
not an atomic settings-and-send transaction: a later concurrent Desktop change can
still win between verification and dispatch. Legacy explicit-mode payloads remain
unchanged. Browsing/selecting options does not update Desktop; explicit submission
or queued dispatch applies the stored selection.

Speed is separate from reasoning. Additive `models[].serviceTiers` contains at most
16 source IDs/labels/descriptions. `speed.known` distinguishes a matching owner's
observed `latestThreadSettings.serviceTier` from an absent/reset stream. Never
interpret unknown as Normal. Speed uses only this scalar. A separate bounded
permission projection retains policy fields privately on the PC; instructions
and unrelated settings are discarded. Null clears the tier;
the owner may report `default` after that clear. Omission preserves it.
On a session read or notification a missing tier leaves speed unknown.
When a user selects a different model, Android keeps the current supported effort
or chooses the nearest supported lower effort (nearest higher if no lower level
exists). On submission the server preserves the current speed where supported.
An explicitly advertised incompatible tier catalog permits Ultra to fall back to
Fast, then Normal, or Fast to Normal; an absent catalog or unknown current speed
does not authorize a guessed fallback. The draft menu labels the projected speed
for the next send without changing the confirmed chat speed.
An optional `speed.lastKnownTier` is a display hint for that model in the
active local Desktop profile. It requires an exact creator, account,
renderer and model match. It cannot confirm a reply, select a menu item,
authorize a write or establish a change in history.

Android treats `speed.known: true` with a null `selectedTier` or `default`
as Normal. `fast` and `priority` both mean Fast. `ultrafast` and `flex`
identify Ultra and Flex. An unknown or unrecognized tier, queue-only
ownership, a pending speed write or a failed composer read leaves the
displayed chat speed unavailable.

Foreground composer refreshes and confirmed speed writes can establish a
change between two known speeds in the same chat. Android anchors this
observation to the latest matching turn and its last observed message,
falling back to the end of the visible turn if the message is hidden.
The next turn divider suppresses a repeated transition to the same speed.
The phone keeps up to 32 observations with the chat's private history
snapshot. They are local to that phone and subject to cache eviction.
Initial reads, reconnects and ownership changes provide no transition by
themselves. Changes between reads can be missed. A chat speed observation
neither changes a turn's recorded tier nor adds an event to the server API.

`POST composer/speed` takes `operationId`, selected `model`, nullable `effort`,
nullable `tier`, and `expected: { model, effort, tier }` from the latest observation.
It validates the catalog and previous values and requires matching readback.
It never sends a message, stops a turn or navigates. Flex sessions and
unknown owners reject the change. Session settings may be read via resume.

With `speed.desktopWritable`, shared Windows Desktop owns the speed command.
Only the chat's current model and effort are allowed. The optional boolean
`expected.known` defaults to true. False requires a null expected tier, a
still-unknown observation, explicit effort evidence and this Desktop route.
It permits a deliberate speed choice without assuming Normal. Other writers
require explicit tier evidence. The server verifies the local Desktop owner
and advertised `codex_app/set_thread_speed` tool. It sends only the local host,
thread and speed (standard, fast or ultrafast). Success requires a matching
Desktop acknowledgement and independent session readback of model, effort
and tier. A failed Desktop call never falls through to another writer.
Extra setting keys are rejected before schema coercion. The command journal returns
`action: settings` and prevents replay across retries/restarts; an unknown ACK or
failed readback stays uncertain. The older owner IPC checks model and effort
atomically. The shared Desktop tool has no atomic comparison. Fresh checks
before and after dispatch cannot exclude a simultaneous Desktop change.

Additive `permissions` contains `known`, `current`, `available`, `canSelect`,
and `unavailableReason`. The enum values are
`default`, `auto-review`, `read-only`, `full-access`; `current` can also be
`custom` or null. These describe permission presets, not collaboration modes.
An advertised availability list does not authorize an editing control when
`canSelect` is false.

The BFF combines the matching owner's `currentPermissions` with its published
`latestThreadSettings` overrides, preserving explicit profile clearing and treating
named profiles/custom rules as Custom. Neither a global config default nor a
previous owner's snapshot establishes current chat permissions. Only enum values
cross this API: roots, profile names, policy JSON and instructions never do.
Private policy projection is bounded to 16 KiB per settings object, 64 roots and
2048 characters per root, within the existing 512 KiB stream budget. An incomplete
object-fragment patch causes a fresh snapshot request instead of an invented policy.
Source failures/unknown fields remain unknown/custom; they never become Default.

The dedicated read-only `configRequirements/read` call has a 3-second timeout.
Confirmed null requirements permit the four legacy presets; failure or missing
requirements is unknown, empty allowlists deny everything, named-profile limits
disable legacy choices, and the unaudited newer `autoReview` grammar cannot enable
Auto-review. Reading does not update permissions, dispatch, resume or navigate.
The expanded native composer exposes a shield picker. Selecting a preset is local
per-chat draft intent; it does not update the owner until submission. Optional
`MessageRequest.permission` accepts only those four preset IDs. Omission preserves
the existing owner settings and old serialized requests. The BFF rechecks source
requirements/owner before dispatch; an unchanged preset sends no overrides. A
changed preset explicitly supplies its approval/reviewer/sandbox policy and clears
a named profile. Default/Auto-review use the source chat cwd as the workspace root;
the phone cannot supply paths or native policy JSON.

The native queue stores the chosen preset with its message and preserves
it across text-only edits, exact retries and restart. New permission overrides
wait for idle; immediate steering with a changed preset is refused before dispatch
(`permission_requires_idle`). Missing/disallowed policy is `permission_unavailable`.
Android keeps the draft editable after these known refusals, without declaring
uncertain delivery. A later source restriction does not silently clear draft
intent; the user can explicitly return to inherited permissions. The existing
owner protocol has no atomic idle-and-start condition, so the final recheck is
not a claim of race-free admission. The separately disabled shared native queue
rejects explicit presets rather than dropping them.

Projects and activity are additive capabilities. Project identity comes from the
native project catalog, mapped to explicit Desktop thread assignments during its
projectId migration. A path or working directory never establishes membership.
Projectless means an explicit source assignment; unknown membership is not relabeled.
If a readable Desktop profile contains its local projects object and omits
`thread-project-assignments`, the BFF can use a complete local Desktop project
catalog and history for named-folder reads. `GET /v1/projects` and the
`projectId` filter of `GET /v1/threads` then use the same Desktop project IDs.
The unfiltered `GET /v1/threads` uses the same verified ID and project label
for the same thread. The client uses those fields in recent rows and the chat
header.
A Desktop assignment can include a chat in that folder only after its exact
native chat ID is verified. Existing explicit assignments retain precedence.
If the Desktop snapshot is missing or incomplete,
the BFF can still serve the bounded native project list and reports unverified
folder membership as `projects_unavailable`.
Filtered chats use a bounded metadata-only scan of at most 1,000 unarchived rows,
cached for 30 seconds. A partial scan returns an explicit error rather than an
incomplete success. The Desktop migration bridge is its explicit
`app-server-project-id-by-legacy-project-id-by-host` map for this local Codex home.
Remote host maps and deleted native projects cannot assign local chats.
The server can supplement missing membership from bounded, read-only local
Desktop history. The exact Codex thread ID must match a native chat and its
Desktop project ID must resolve to a current native project. Explicit
source membership and projectless assignments remain authoritative. This
augmentation reads up to 1,000 Desktop history rows within 6.5 seconds.
For visible chats with a saved assignment table the server reads up to two
50-row pages first, stopping as soon as the requested IDs are covered. It can
retry another verified caller and check up to three missing chats individually.
This job has a six-second budget. Cold lists wait up to 1.8 seconds and warm
lists can use the current RAM view while the job finishes. A complete folder
requires independent native coverage. Cached evidence never authorizes a write.
A fresh exact match can also validate the selected source chat when
creating another chat in its current project. When the saved assignment table
is absent, named-project creation requires a current local Desktop project and
a unique explicit link to the App Server project. The Bridge verifies the
native roots before starting an empty chat with the linked native ID. The API
returns the requested public project ID. The existing durable synchronization
tracks its Desktop assignment through the first real turn. A missing or
ambiguous link returns a known refusal before creating a chat.
For a verified accountless shared `codex-lb` source, the Bridge accepts the
local Desktop's signed-out profile for an explicitly linked project. It checks
the same profile and exact local ownership before synchronizing membership.
Project search uses optional `GET /v1/projects?q=<name fragment>` (at most 160
characters). Case-insensitive matching covers the complete bounded catalog
before pagination, not just projects already loaded on the phone. Exceeding the
400-project catalog bound is an explicit error. Project cursors bind the
normalized search and catalog revision; filtered-chat
cursors pin a five-minute snapshot (at most sixteen retained scopes). Expiry or
source change returns 409 and requires refreshing the selected project.
An exact `404 project_unavailable` for the still-selected named project clears
that selection and reloads the current server's project catalog. The client
keeps the paired profiles, drafts and pending operations.

Pairing follows the PC. After a Codex login change, an identified sign-in
can see earlier local chats that the same App Server still lists, including
running chats. The server uses `currentAccountOnly=false` for that history.
For a verified managed account-following profile, browsing explicitly requests
`modelProviders: []` and `currentAccountOnly: false` from the same local App
Server in both OAuth and qualified `codex-lb` modes. This applies to the feed,
folder membership, search, indexing and exact catalog lookup. Dedicated
provider-only profiles and unidentified account scopes keep their restricted
listing. A catalog row grants no command authority.
Every fresh listing uses the verified source. Previous account caches, device
credentials from another PC and pending writes cannot supply visible rows.
Archive checks use their original operation scope for both lists and require
exact ID, working directory, authority and native confirmation.
Both native requests select only that ID and require a complete result.
Loaded and Desktop priority additions require current list membership
even when the PC has no local index ready.

For browsing and search, the optional `catalogState` is `current` for a verified
catalog generation or `refreshing` while a server reconciles a previous
generation or a rechecked restart head. Absence preserves native page semantics.
The phone can show provisional rows and keeps its loaded window, selection
and pins on provisional omissions. Only a confirmed result establishes an empty
folder. Activity remains independent. The general feed revision also changes
when a folder or an older title changes outside the first page. The existing
live event channel wakes observers. A retired indexed recent or folder cursor
returns `409 project_snapshot_expired`. Refresh from the head with fresh cursors.
On a retryable `409 source_changed` while reading the first page, Android can
issue one fresh GET for the same PC and filters without the earlier revision.
Cancellation stops this retry. It never replays a continuation or a command.

If the server cannot admit a read-only identity check locally even after
one retry, that caller receives retryable `503 source_busy`. The current
generation remains available to independently verified requests. A changed
account or connection still invalidates outstanding reads.

Nonblank `GET /v1/threads?q=<fragment>` searches conversation titles, resolved
project names and verified scheduled-task labels case-insensitively. The
fragment is limited to 160 characters. Search uses the confirmed chat catalog
when available and otherwise scans bounded native metadata pages. It includes
matching priority conversations without fetching a
transcript. Each response contains at most ten distinct matches. Once a
source page yields a match, the server can return it immediately with a
continuation for any buffered matches and older pages. A request can also
return no matches with a continuation while it scans older metadata.
The optional `projectId` and `projectless=true` filters retain their exact
membership semantics. The server reads local interactive metadata from the verified source to establish which chats
are visible. A targeted Desktop read may confirm individual matches but
cannot establish a complete folder or prove that an unseen chat is projectless.

Search responses include `searchCoverage`. A `partial` page has a
`nextCursor`. A `complete` page has exhausted the source. An `incomplete`
page means source coverage or membership could not be established. It has no
continuation and can contain verified matches. A timeout before the first
source page can return `503 thread_search_incomplete`. An unavailable source
can also return an HTTP error. The search cursor binds the authenticated device,
source and account, exact project filter and normalized fragment. It expires
on source change or after five inactive minutes. The immediately preceding
continuation can be retried after a lost response. An expired or mismatched
cursor returns `409 thread_search_expired`. An unsupported search can return
`501 not_supported`. Ordinary browsing omits `searchCoverage` and uses its
existing cursors.

The optional chat lookup accepts just one `ids` parameter. IDs use 1–128 ASCII
letters, digits, underscores or hyphens. It returns a thread page with an empty
`priority`, no continuation and only source-visible, unarchived, interactive
matches in `recent`. This read has no activity authority. Clients retain phase
and queue state. A malformed, truncated or out-of-scope answer is an error.
Only a successful complete lookup can retire an absent row from a loaded window.

Only explicit projectless evidence emits `projectId: null`. A missing field
or a foreign assignment leaves the field absent. This intentionally changes
the two unresolved rows and the revision in the frozen membership/3 example.
After a restart or timeout the server can show a verified profile's previous
project name without an ID. A label alone cannot select a destination or
qualify a search or folder match. Contradictions discard old evidence.

Android Home groups the loaded chat summaries by their explicit project ID
and uses their latest `updatedAt` to fill space after pinned projects. The
phone stores pinned IDs and display names in the active saved PC profile, so
pins from later catalog pages remain visible. A known current project name
takes precedence over the stored name. This uses the existing catalog APIs.

The activity route has a 64 KiB limit and returns the most recent twenty source
items, in chronological order, with explicit truncation. History also carries
bounded per-turn activity. Only reasoning.summary and allowlisted visible tool
metadata (name/status, bounded command/query/file-path preview) are projected.
Raw reasoning.content, arbitrary tool arguments and full tool results are omitted.
Owner phase is authoritative; an independent reader's interrupted turn does not
override a running owner. Poll only the selected chat while foregrounded; an
observation failure preserves shown content and marks it stale. Project and
activity routes support ETag/304 and the same authenticated host/device boundary.

The unfiltered catalog discovers up to 32 currently loaded native IDs before
recent pagination, reading metadata with `includeTurns: false` and excluding
subagent executions from the ordinary switcher. Metadata admission is 1 MiB per
chat and 4 MiB combined, with at most four concurrent reads. Current Desktop
owner observations are acquired before returning the first page. Every discovered
running, waiting or queued chat belongs to `priority`, including native activity
found in a recent row; it does not also appear in `recent`.

Current native status supplies the phase when Desktop authority is absent or
unknown. A verified current Desktop phase takes precedence; an owner-discovery
refusal invalidates its previous phase and owner. Native waiting/approval flags
use the existing waiting phase; unavailable status remains unknown. Native
loaded IDs are process-local and discovery is bounded, so `activityCoverage`
remains `observed`. The two-second catalog cache and revision cover priority
membership and phase changes. Native fallback never seeds Desktop authority.
If the same ID also appears in the recent page, the exact loaded-thread read
supplies its native phase. This applies to a continuation issued before the
thread changed state and keeps the existing recent cursor. Current verified
Desktop observations retain precedence.

The ordinary catalog can also consider up to three 50-row Desktop history
pages for local, unarchived Codex sessions when the existing Desktop tool is
available. A separate two-second discovery budget covers selection of a known
native turn as caller context, candidate lookup and confirmation. Up to ten
candidates outside the verified priority rows are checked against the current
native account and the Desktop owner's newest turn. Current running or waiting
sessions join priority. The API keeps the native recent cursor and returns no transcript.
Catalog observation uses neither resume nor writer acquisition.

Within the existing Desktop observation deadline, the catalog checks the first
shared native queue row for at most two confirmed idle Desktop chats. This is a
per-response observation with at most two such reads in flight. A validated
native row sets `queued` and qualifies the chat for unfiltered priority. Queue
payloads and cursors stay on the server. An empty, malformed or unavailable
read supplies no native marker. The existing legacy owner marker is preserved,
and the catalog response grants no queue action authority.

Optional loaded discovery has a two-second total acquisition budget. A known
per-chat read outage or discovery timeout preserves independently acquired rows
and the ordinary recent list; malformed identities, byte-budget violations and
source replacement remain errors. Priority decoration retains matching native
project metadata, behind explicit Desktop assignment and projectless intent.
Filtered project/projectless pages refresh their returned rows' metadata and
Desktop activity without changing pinned membership or cursors. Their two-second
response cache does not turn the five-minute membership snapshot into an activity
cache. Missing fresh authority remains unknown rather than borrowing old native
running state. See [observation isolation](../docs/reference/observation-isolation-20261119.md).

Automatic Push acquisition and dispatch have separate single-flight task
ownership. Background ticks continue existing follows, completion verification
and encrypted outbox delivery while optional catalog/questions wait. Shutdown
joins both before source/storage release. This does not change the five-second
settling, thirty-second candidate window, current authority or complete-empty-queue
requirements. Relay acceptance does not establish Android receipt or display.

Android presents history and timeline reads through one top paging boundary.
Cached turn summaries above an incomplete/unloaded event interval are metadata,
not proof of readable continuity. The client fills that nearest interval before
showing its predecessors or requesting older turn metadata. If a live turn is
not yet in summary metadata, the top boundary revalidates the latest history
before joining it to preceding turns. No wire fields or server operations change;
all reads retain their existing bounds and selected-chat/source guards.

The `activity` capability covers the compact activity route, including
`progress` (null or `{itemId,text,truncated}`), `participants` and
`participantsTruncated`.
Progress uses only a published summary headline, at most 240 UTF-8 bytes.
Each participant is `{agent: SubagentSummary,eventId,event}`, where event is
`started`, `updated`, `interrupted`, `completed` or `unknown`. Source events must
refer to a verified direct child in the selected current turn. The last observed
event wins per child ID, with at most twenty participants. Event labels do not
override unknown runtime phase. The newest twenty native items and existing child
metadata cache bound discovery; missing older events or metadata are marked
truncated. No child transcript prefetch occurs. Additional source admission is
4 MiB for activity items and 1 MiB for child metadata. The app defaults missing
progress to null and participants to empty.

Pending questions are restricted to the latest owner/source-active turn identified
by the native owner. For the Bridge-managed App Server, the adapter follows
up to sixty-four contiguous pages of thirty, newest to oldest within the active
turn, with a three-second continuation deadline. The same window contains any
later committed receipts for the forms it encounters. A remaining cursor or
unavailable continuation marks the page `truncated`. The follower adapter uses
the latest ten summary turns and the active turn's leading thirty and trailing
twenty items. It omits head-only forms when an unseen interval may contain a
reply. Both paths have a 4 MiB source budget.
The mobile page stays within 64 KiB, twelve questions and
twelve choices per question. Source form text is at most 2 KiB and each choice
512 bytes; clipped forms cannot be answered. Answers are at most 4,000 characters.
Skip persists a local dismissal within the account/chat/question boundary; Close
only hides the modal. Question dictation edits the local answer draft. None calls
an answer or cancellation endpoint. Exact pending answers retain their operation IDs.
The current exact question page supplies answer and dictation eligibility even
if the composer still has older settings. Read-only or stale questions cannot
submit a new answer.
For an active separate Desktop executor, the question endpoint can show async
questions in up to two pages of thirty stored items, within the existing 4 MiB
source budget. It reads newest items first and matches committed replies across
both pages by question ID. It checks the exact active Desktop turn after the
last read and returns `canAnswer: false`. A remaining cursor or an unavailable
continuation marks the page truncated. A malformed continuation, a timeout or
an overflow of the combined Mobile reply can retain the newest page as a
truncated result. A complete window can also supply an input Push candidate
for an exact unanswered async question. The server independently reads the
same active Desktop turn and unanswered question before entering the outbox,
which rechecks that the proof is recent and its source is still current.
The existing Push event identity, deduplication and quiet-chat rules apply.
A terminal, incomplete or unverified read cannot generate this Push, and an
active flag alone cannot identify a pending approval or synchronous question.
In shared App Server mode, a blocking user-input request already received by
the Bridge can generate input Push on its first observation. A fresh question
read and the live request tracker recheck the exact request before durable
admission. Its event identity uses the native chat, turn, item and question key,
so replay after a Bridge reconnect does not duplicate delivery. Background
observation does not resume a chat to subscribe to its requests.
When no such question can be observed and the exact Desktop turn is still active
or cannot be confirmed, the endpoint returns HTTP 503 `desktop_incompatible`
with `retryable: true` and `requiredAction: adapt_pc_server`. Android uses that
combination on the questions read as a temporary observation limit. An old
question snapshot stays read-only, foreground checks continue, and the limit
does not enter conversation read recovery. A matching Desktop idle observation
with a terminal latest turn yields a complete empty read-only page. This
observation is not cached across turns.

A per-chat failure during background question observation leaves that chat's
previous question baseline intact. The observer rechecks the source before
reading the remaining chats in the scan.

History messages optionally expose `questions` (source ID, prompt, choices,
shortened flag) and `questionReplies` (source question ID, prompt, answer,
shortened flag). Both arrays hold at most twelve entries. Prompt/choice/answer
limits are 2048/512/16000 characters; page byte budgets remain authoritative and
metadata clipping is explicit. Exact native reply envelopes are projected to
readable `text` before clipping, including accepted steering receipts and batches.
Runtime question observation uses the same bounded reply-envelope parser as
history and matches replies by exact question ID. Malformed wrappers and literal
examples remain ordinary text and leave the question unanswered. History metadata
does not authorize answering: `/questions/respond` revalidates the exact current
source question and preserves its durable operation. Managed answers steer the
original active turn using its native expected turn ID. If that turn has ended or
another took its place, the operation is refused before it can start a new turn
or steer the replacement.

In shared App Server mode a question page can advertise `pendingNativeTurnId`
before the Bridge receives a blocking request. The selected visible chat uses
the observation POST only for that exact turn. Listing the questions remains
read-only. A supported request projects a single nonsecret question and its
native choices. `choicesOnly` limits the answer to one offered choice. The
answer targets the original typed native request ID. The server confirms the
selected value from the bounded exact local turn, call and question receipt.
App Server can persist this as a verified answer with the original call ID.
Older rollouts can carry the answer in a direct function call result. A
resolution notification or missing receipt cannot establish which client answered.

The same explicit observation supports a live, described, empty-form MCP tool
confirmation for the shared server's exact active approval turn. Mobile offers
`Allow once` and `Decline`. It offers `Allow for this session` when the exact
request advertises `session` as a supported scope. The reply uses the original
typed native request ID. The session choice sends `action: "accept"` with
`_meta.persist: "session"`. Codex owns the scope and lifetime of the approval.
URL, verification and field-bearing forms remain with their native owner.
The shared server's closure notification
does not identify the winning selection, so a dispatched choice remains
`uncertain` in the answer journal and an exact retry returns that record.
Computer Use (`cua_repl` or `node_repl`) can omit `_meta.tool_name` from its described
empty form. Both identify the `Computer Use` connector by name. For `node_repl`,
the native metadata must also identify the `computer-use` connector ID. The
Bridge displays the server and the original permission description, including
the requested application, and offers the same choices.

In the same shared mode, `item/permissions/requestApproval` can project a
filesystem grant when its entire scope consists of concrete absolute paths.
The question lists the exact paths and their read or write access. Mobile
offers `Allow for this turn` and `Decline`. Approval returns the tracked native
permission profile with `scope: "turn"`; refusal returns an empty profile.
The phone supplies the choice and the opaque question ID. The server
revalidates the original live request, source and active turn before dispatch.
For `item/commandExecution/requestApproval`, Mobile exposes a command approval
control in the chat. The request shows the full native command and working
directory, or the exact host and protocol for a managed network request.
The Bridge negotiates `requiredHumanApproval` on connections with shared
answer authority, so managed `humanCommand` requests can be received and
replayed. It displays a bounded reason when supplied and readable.
Mobile offers `Allow once` for `accept` and `Decline` for `decline`, or
`Cancel turn` when the request offers `cancel` as its only refusal option.
The Bridge forwards only the chosen one-time decision to the exact request.
Requests with additional permission profiles stay with their native owner.
An exact retry reads the uncertain receipt without redispatching.
`pendingNativeApproval: true` accompanies `pendingNativeTurnId` when the exact
current shared turn has a waiting approval flag but no projected native card.
Android can display this read-only state while the request is unavailable.
These live consent forms follow the existing MCP consent notification policy.

Android cache projection generation 3 requests complete history/timeline bodies
after an upgrade. Old cached valid receipt text is normalized for display only.
Answered cards resolve later-turn receipts and scoped durable acknowledgements;
old/answered forms remain inspectable without enabling resubmission. Explicit
history-card reopening can undo a local Skip for that exact pending question.

Subagents are an additive capability. `SubagentPage` contains the requested
`threadId`, its own nullable `parentThreadId`, `agents`, actual `nextCursor`,
`truncated`, `revision` and `observedAt`. Rows contain the child's id and parent id,
source title/path/nickname/role, honest phase, update time and `readOnly: true`.
Native `subAgentThreadSpawn` topology establishes membership; an ordinary
agent-created chat, fork or shared directory does not. Unobserved status is unknown.
Discovery does not request child transcripts. After selection, the existing
history/activity routes apply their normal budgets. Mobile child writes, including
send/stop/answer, return `409 subagent_read_only` without owner dispatch.

On the audited installed source, summary history pages contain user/assistant
messages and usually omit tool/reasoning items. Current activity is fetched via
the separate bounded latest-item read, including timestamped clock waits. Historical
per-turn activity is rendered only when the source supplies it; full historical
tool expansion is not implemented. Synthetic history fixtures cover rendering,
not a claim that those fields are present in every real source response.

Sending requires an existing resumed Desktop owner. The adapter does not resume,
start, acquire ownership or mark read when listing options. A message is delivered
as a targeted native follower request, preserving the operation UUID as the client
message ID; the owner handles an active-turn message as steering. Stop requires
an observed active-turn ID to avoid stopping a different turn after a race.
If Desktop publishes a compact runtime snapshot without turn IDs, the adapter reads
only the newest persisted turn. Desktop's running/waiting phase remains authoritative when
the independent reader labels that externally owned turn interrupted. The owner
still receives the expected turn ID and rejects a stop targeting a different turn.

With the qualified shared Desktop launcher, `nativeObservationMode: "shared"`
selects the managed App Server for activity, queue commands, asynchronous
questions, and native Push observation. Stop reads the exact active turn and
issues `turn/interrupt` on that server without a preliminary `thread/resume`.
Incoming server requests that Bridge does not implement remain pending for the
other App Server clients. Native account refresh remains supported. A loaded
chat still requires the authenticated Desktop archive operation after exact
idle, queue and goal checks. See [shared archive admission](../docs/chat-archive.md#shared-app-server).

Every command first reserves its ID and payload digest in a durable private journal.
Exact retries return the recorded result; changing the request with the same ID
returns 409. A lost acknowledgement returns `uncertain`, including after restart,
and is never automatically dispatched again. Android retains the pending request
and draft until the user checks delivery. The journal keeps up to 10,000 operations
and fails closed when full; no automatic expiry can turn an old retry into a new
message. It stores hashes/results, not prompt text. An accepted response requires
a valid owner acknowledgement, including a turn ID for sending and the exact
expected interrupted turn ID for stopping.

`messageQueue` advertises native queue reads and mutations. An accepted
`action: queue` acknowledges a waiting item. `now` or omitted delivery uses
the immediate path. Reusing an operation ID with a changed payload returns 409.

Queue mutations identify the item and expected revision. `edit` changes text
while preserving the original native context, `move` changes order and `remove`
discards the item. `send_now` requires the item's `canSendNow` permission and
durable claim. A stale revision returns `409 queue_conflict`. Exact retries
retain one mutation, and an unknown dispatch is never replayed automatically.

A revision describes the whole queue. While editing, Android can adopt a new
revision if the same waiting item remains editable with unchanged creation
time, original message, attachments and attachment previews. Its position
and send-now availability can change independently. A refused edit with
`409 queue_conflict` requires a refresh and an explicit new save. Pending
writes keep their original revision and operation ID.

`409 queue_item_unavailable` means the requested row was no longer waiting.
An exact native refusal for the edited item returns that code even if it was
still waiting during the last snapshot read. A native reorder rejected because
its full set no longer matches the waiting rows returns `409 queue_conflict`.
`409 queue_edit_unavailable` means the requested edit could not be applied. If
an edit already claimed its original, the server retains that original as a
saved queue row. For these refusals the client retires the matching operation
and refreshes the queue. A refused edit keeps its entered text available in
the editor. `command_outcome_unknown` and lost acknowledgements retain their
existing delivery fences. Android saves the settlement of an exact refresh
receipt before it clears the corresponding fence. A failed local save leaves
the pending operation available for reconciliation on the next refresh.

For a connected direct native owner, `send_now` captures the current turn or
idle state, durably saves the selected row and requires confirmation of its
removal before delivering the original input and client message ID. It
rechecks the turn after the claim. A matching active turn is steered with its
exact `expectedTurnId`. A session that still reports idle uses the supported
`turn/start` operation. The native idle start has no idle-only parameter.
An observed turn or phase change after removal returns `409 queue_conflict`
and preserves the exact input for recovery. A queue revision conflict before
removal abandons the unused reservation. An ambiguous response retains the
saved original under the existing delivery fence. A separate Desktop owner
without a verified owner command channel advertises `canSendNow: false`.

The wire stays unchanged. Android posts `send_now` with the operation ID,
current queue revision and selected item ID, and receives the existing
`QueuePage`. For a current mutable queued or eligible failed row,
`canSendNow` grants the action even when the composer reports `queueOnly`.
Android labels it **Send now** when idle, **Steer instead** when activity
reports running or waiting, and **Retry** for an eligible failed row. The
server verifies the live owner and turn independently of that label.

The direct native write sequence remains compatible with the
[frozen legacy oracle](legacy-reference.json). The pinned App Server's
`thread/queue/start` starts the turn before attempting to delete the row, so
that operation cannot provide the required removal guarantee.

A native queue edit that would push the complete queue past its read budget
returns `409 queue_full` before updating the row. The size check replaces only
the existing input in the measured snapshot and includes the preserved native
context. The prior revision and rows remain available.

If the separate Desktop writer has already grown the native queue above that
budget, Queue GET can return the bounded native prefix as a read-only view
when the full reply can still be received within the hard transport ceiling.
It sets `truncated: true` and disables actions on the displayed and saved rows.
Its revision is specific to the preview. A mutation using it returns
`409 queue_conflict`, even if the queue has since become readable again.
The cursor is an offset that can shift during reading. The preview is excluded
from write authorization and delivery reconciliation. The next normal snapshot
restores the applicable actions and returns a new revision.

`truncated` can also indicate shortened message previews. The optional
`orderComplete: true` indicates that every queue row is present in order even
though previews were shortened. Move actions still require the current revision,
a mutable row and a mutable range in the displayed order. Clients use the
existing `truncated` behavior when `orderComplete` is absent. A recovery preview
or a page with a remaining native cursor never asserts complete order. A
legacy IPC queue with pending submissions explicitly keeps moves disabled using
`orderComplete: false`. A shortened preview remains insufficient for
reconciliation by message body.

For native uploads, the server asks its isolated local image preparation worker
to validate and materialize the inline image before dispatch. The image copies
for a single preparation share the 12 MiB private staging budget. It checks that
exact prepared input and native row against the complete queue. An aggregate
overflow returns `409 queue_full` before append. An invalid image returns
`422 invalid_attachment`. An uncertain append can settle only through an exact
match of its prepared input, original operation ID and metadata in the
authoritative queue.

New plain-text submissions without plugins or attachments to the shared queue
of a separate Desktop writer use a distinct native client ID for each admitted
append attempt. The API operation UUID and its presentation in the queue and
journal are preserved. If Desktop consumed the row before acknowledgement, the
server checks a complete queue for the attempt ID, then looks for one completed
native user item with that ID and exactly the prepared input in a bounded recent
history read. The native start timestamp must be at or after dispatch. A bare
operation UUID supplied by another producer cannot establish acceptance.
Confirmed consumption writes the existing accepted receipt without another
append or Desktop wake. An inconclusive check preserves uncertainty. This
check has no later Android receipt lookup.

Attachment IDs are scoped to the host pairing namespace and paired device. Upload retries preserve
the same ID; filenames cannot choose a PC path. Retained history has no accumulated file-count or byte quota. Unsubmitted uploads expire after 24 hours;
access checks enforce expiry and a minute timer removes expired draft files.
Accepted and uncertain submissions retain their existing files at the same path,
including queued messages and per-item Send now. A confirmed
refusal does not retain a new file. Disk exhaustion fails explicitly rather than deleting a historical attachment.
The first upgrade of the upload journal grants existing entries a single
twenty-four-hour migration grace period. Observing a proven matching source
attachment retains that existing file within the same host namespace; restart does not
renew the grace, and unrelated abandoned uploads are not retained permanently.
Images use native local-image input; other selected files are explicit file mentions
and references. Removal from a draft does not send anything. A maximum of eight
attachments and eight plugin selections is accepted per message.

The additive `historicalAttachments` capability enables `Message.attachments` in
both summary history and ordered events. Each descriptor contains an opaque `id`,
the raw native `itemId`, a bounded `name`, `kind` (`image` or `file`), nullable
`mimeType`, `canOpen`, `unavailableReason`, and optional nullable `size`. At most
eight descriptors are returned in `attachments`, and `attachmentsTruncated`
reports omissions for clients reading that field only. Assistant messages can
include up to eight more descriptors in `additionalWorkspaceLinks`. When this
projection applies, `additionalWorkspaceLinksTruncated` reports omissions after
both lists. Clients combine the lists by opaque ID and use the same exact
thread/turn/item media routes. The message's `truncated` field is independent of
descriptor omissions. The native item ID can differ from a normalized accepted
steering message ID.

Only exact generated Desktop file wrappers with corroborated native image/file
parts or trusted managed-file provenance are removed from message text. Ordinary
user Markdown, ambiguous file references and unsupported wrappers remain unchanged.
The binary endpoint re-reads the exact thread/turn/item under a four-MiB source
budget, rejects arbitrary local paths and remote URLs, validates supported image
signatures and checks account/device authorization again after reading. Responses
use `Cache-Control: no-store` and `X-Content-Type-Options: nosniff`.

For assistant Markdown links on Windows, drive paths with one leading slash
resolve inside the source session workspace like the corresponding bare drive
path. The descriptor retains the original `linkTarget` and the same opaque ID.
Workspace containment and protected-path checks apply after path resolution.

Android keeps image bytes only in a bounded memory cache and limits simultaneous
loads to two. Explicit file Open creates one private temporary file with a
read-only FileProvider grant. It survives the handoff to the selected reader, then
is cleared on return, expiry, identity change or next startup. Media is excluded
from saved chat snapshots. Older snapshot projection markers force one full-body
refresh without discarding the saved text or pairing.

Android's explicit Download uses the same bounded authenticated binary endpoint
after the user chooses a destination through the system document picker. It
preserves the filename and exact bytes without reusing or retaining preview
bytes. A retired account, device, chat or source attachment cannot complete the
download. The operation requires no additional server route or storage access.
The outstanding picker request retains serializable confirmed source metadata
across Activity/saved-state restoration, independently of its result registration.
It never serializes controller references or substitutes a new owner generation.
If the original owner cannot be re-established, completion is explicitly cancelled
without opening the destination for writing.

On a compatible Bridge, the optional `GET /v1/dictation/status` uses the
existing device bearer and source fence. Its uncacheable `{available}` response
reports the current PC's dictation support and eligible ChatGPT sign-in and
workspace route without uploading audio or returning account credentials.

`POST /v1/dictation` accepts `{operationId,audioBase64,language?}` under the additive
`dictation` capability and returns `{operationId,text}`. The WAV must have a canonical
44-byte header, PCM16 LE, mono 16 kHz, and last 250 ms through 60 seconds
(8,044–1,920,044 bytes). The JSON body remains below 3 MiB; optional language is a
bounded language tag. The PC uses its authenticated ChatGPT session and audited
workspace routing for transcription. Credentials never enter the mobile response.
The upstream and encoded mobile responses are capped at 64 KiB, and returned text
at 16 KiB UTF-8. An oversized response fails explicitly without silently clipping text.

One request per device and two globally may transcribe concurrently, with a
45-second transcription abort deadline. Local authentication reads retain their
own twelve-second bounds; a pending read can delay reporting that abort. Android
uses a dedicated 55-second call timeout and preserves failed audio for explicit
retry. Receipts retain only a payload hash and successful text in
RAM for five minutes, at most 64 entries. Identical concurrent requests coalesce;
success replays without uploading again; changed bytes/language under the same
ID return `409 operation_conflict`. Failure permits an explicit same-ID retry,
never an automatic retry. Expiry or a backend restart can cause retranscription.
The BFF does not persist or log audio/text. Android captures to an owned private
cache file while a microphone foreground service started by the visible editor runs.
Capture continues while the user switches apps or goes Home. If notifications
are allowed, the ongoing recording notification opens the app and offers Stop,
which transcribes into the original editable target. If the user leaves the app
before a voice Send finishes transcription, its result stays in the editable draft.
There is no total duration
cutoff. Sixty continuous seconds of measured near-silence stop capture and show a
completed-recording notice. Quiet speech resets that timer; absent PCM frames do
not count as silence. Only the silent tail is trimmed on that automatic stop.
After explicit Finish/Send, Android reads bounded WAV parts sequentially through
the same route (each remains 250ms–60s). Part IDs are stable for the recording;
successful part text is kept locally for explicit Retry. No partial text is
inserted/sent. The combined transcript is bounded to 256 KiB and the existing
draft/answer limits still apply. Cache files survive only the current dictation
and its explicit retry, including while the same editor is backgrounded.
Completion, cancellation and target change delete them. Next-process startup
clears owned crash remnants. They are never backed up.
Disconnect, logout, revoke, account
change or shutdown cancel work; late text is rejected. Dictation only returns
editable text and cannot send a chat message. Unavailable ChatGPT authentication
or unsupported managed workspace routing fails explicitly.

Android uses the current identity of each saved PC when checking routes.
Settings → Dictation lists only confirmed PC providers and reachable legacy
Bridges that advertise dictation support under Audio transcription providers.
The refresh control by the providers heading checks all saved PCs again, even
when filtering leaves their list empty. It is disabled during an active check.
Users can add, edit or remove an independent OpenAI-compatible HTTPS provider
while checks are pending or with any number of saved PCs.
The provider address accepts a domain such as `speech.example.com`, a base URL
such as `https://speech.example.com/v1`, or a full transcription URL. Android
infers HTTPS for a domain and constructs `/v1/audio/transcriptions` from the host
or base URL, keeping any reverse-proxy path prefix. A full transcription URL can
be used directly. [Codex LB transcription API](https://github.com/Soju06/codex-lb/blob/main/openspec/specs/audio-transcriptions-compat/spec.md)

A confirmed server takes priority over a reachable legacy server. Among
confirmed sources, the selected PC takes priority. When all saved PCs report
dictation unavailable, Android can send the WAV directly to the configured
provider. A failed PC check leaves eligibility unverified and does not authorize
fallback. With no configured provider, Android prompts for setup after confirming
unavailability on every saved PC. The phone
supplies multipart `file`, `model` and `response_format=json`, and expects a
JSON `text` field. Codex LB uses `gpt-4o-transcribe` by default. Only the optional
provider API key is sent to that endpoint. The phone's pairing credentials remain
scoped to each PC. Android pins the selected route once an upload is attempted,
including for explicit retries. The chat and its eventual send still belong to
the original PC.

`GET /v1/threads/:id/turns/:turnId/events?cursor=` uses the additive `timeline`
capability. Its chronological events are discriminated message, activity or
subagent rows with stable source IDs. A page reads at most thirty native envelopes,
returns at most sixty entries with 16 MiB hard admission. `olderCursor` is a genuine opaque
source continuation bound to the same chat and turn. `truncated` reports unavailable source or activity previews, not merely the existence of earlier pages. Refresh uses
the existing revision mechanism. Published summaries are allowed; raw reasoning
and arbitrary arguments are excluded. Subagent links prove direct parentage and
prefer task-path labels over randomly assigned nicknames. Existing command-detail
requests use exact native item reads, so a visible older command remains addressable.

Android can render adjacent events of the same kind for distinct linked children
as one subagent line. The line retains each original event ID for child navigation
and scroll restoration. Visible work, messages and disclosure boundaries separate
lines. The API continues to send one event per participant.

Android polls bounded snapshots while STARTED. Per-thread `canSend` and `canStop`
determine owner readiness. Recorded dictation uses the saved PCs' status and
the configured fallback when applicable.
Push is optional and depends on PC relay configuration.

Parallel catalog and history observations own their respective failure state.
Shared scheduling applies backoff without copying one source's failure onto a
successful sibling. A successful response, including not-modified, clears only
that source's warning; actual remaining read failures keep the bottom recovery
surface available. This does not change the HTTP contract or replay commands.

The PC server uses the native shared queue through the ordinary Desktop owner
or the direct native adapter for an unloaded chat. Its response uses
`source: codex` and has no pause fields. Native mutations target native IDs.
The shared twenty-message limit counts a Desktop pending row and its native
counterpart once when their nonempty client-message IDs match exactly. The
response keeps the native row and order. Other pending entries count separately.
Previously saved PC rows appear in `legacyItems` and require explicit
`migrate`, `send_saved_now` or `remove_saved`.
Reading or upgrading does not dispatch them. Attachment pins survive restart
and unknown native outcomes. [Native queue ownership](../docs/existing-desktop-queue.md)
On a chat with queue-only composer authority, an optional
`legacyItems[].canRestoreToSharedQueue: true` grants `migrate` for that exact
saved row. The current source must own the recoverable claim and its saved
native input must be self-contained. The server rechecks both against the
requested queue revision. Restore retains the native input and its attribution
metadata and uses a stable recovery ID. The flag grants no immediate delivery.
An absent or false flag grants no migration in queue-only mode. A lost native
acknowledgement leaves the saved claim fenced until exact reconciliation.
Storage follows that same stable ID for upload pins bound to the original
account and thread. The uploader's access scope stays attached to each file.
Optional `previewAttachments` contains at most eight safe names (160 characters)
and image/file kinds. It carries no paths or image bytes and grants no media-read
permission. Queue text is a presentation projection of proven attachment wrappers;
the original native payload stays unchanged for send/recovery. Queue response and
rich-input editing limits remain intact.
The separate Desktop owner's shared queue retains uploaded file names in the
native attachment wrapper. Queue preview and settled history can recover them
when native converts a local image to inline bytes or drops the file mention
from the stored user item. A queue text edit preserves the wrapper and image
input. Media reads still require the exact authorized history item and attachment.

Activity API v1 adds optional `goalKnown` and `goal` fields. A known absence is
`goalKnown: true, goal: null`; unavailable/malformed source is false/null. Goal
text is bounded to 2048 characters with a truncation marker and enum status;
usage counts are nonnegative integers.

`delivery: queue` means preserve waiting/order when needed. For an empty unpaused
lane with an idle owner it may return `action: send` after an idle-only dispatch.
Clients must use the result action, not infer queued delivery from their request.
An in-flight HTTP command is Sending; only a returned queue row is waiting.

QueuePage.reconciledOperations optionally contains at most twenty exact operationId/outcome receipts (accepted, queued, delivered, recoverable). They are scoped to the authorized device, thread and current source; no raw input is exposed. Consumers may clear only a matching uncertain pending mutation, without replay. Absence requires complete stable queue/history verification; see ADR 038. Native image/file text edits retain all attachment parts. PC-only /internal/queue/reconcile and /internal/queue/restore require loopback, x-pc-admin and an active paired device. Each request field requires a JSON string and duplicate keys return 400. Restore requires the exact saved claim and fresh revision.

After persisting an exact edit receipt, Android closes the matching editor
for an accepted, queued or delivered change even if Desktop has replaced the
item ID. A recoverable outcome keeps the edited text available for review.
Neither path resubmits the operation or consumes the independent chat draft.

## Unattended BFF hosting

API v1 payloads and permanent phone credentials are unchanged by service hosting.
Temporary source absence permits liveness and PC administration, but authenticated
source-dependent mobile requests still return the existing recoverable 503 error
contract. `/internal/shutdown` is an authenticated loopback-only PC control route,
not a mobile command or generic RPC endpoint. See ADR 062 and the service plan.

Android display coalesces an exact structured reply only when its source question
card is in the readable render plan and already displays the same answer. The
source reply stays in history and retains its identity. Ordinary text, uncertain
or unmatched replies and attachments are preserved; closed/unread source groups
keep the separate answer readable. Answered details label and separate the prompt
and answer. This changes presentation, not the response or history wire contract.
