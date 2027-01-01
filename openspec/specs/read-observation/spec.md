# read-observation Specification

## Purpose
Let an Android reader observe existing PC Codex conversations through an
authenticated, bounded API without acquiring execution ownership, while retaining
usable private snapshots and drafts across lifecycle and network interruptions.

## Requirements

### Requirement: Complete or cancel each live read
Android SHALL finish a live wait with a result or failure when the response
body fails after headers. Cancellation SHALL close the active call. Event
streams SHALL bound each line to 16 KiB and each event to 64 KiB. A long
poll response SHALL be limited to 64 KiB.

#### Scenario: An incomplete event arrives
- **WHEN** a stream ends before an event separator or exceeds a byte limit
- **THEN** the reader discards the incomplete event and releases the response
- **AND** the observation failure cannot replay a write

### Requirement: Durable user intent is not a disposable cache
Android SHALL retain every admitted unsent draft and completed attachment within
the existing private-file byte budget, including scopes older than twenty chat
visits. A successful write SHALL NOT truncate durable intent or operation IDs.
Insufficient capacity SHALL be visible without replacing the previous valid file.
Disposable history and activity caches SHALL share bounded byte, count and expiry
admission in memory as well as on disk. Eviction SHALL NOT truncate displayed text.

#### Scenario: Revisit an older draft
- **WHEN** a user edits the earliest of twenty-one draft scopes or commits another
  attachment there and restarts the app
- **THEN** the admitted draft and attachment metadata remain intact, together with
  unrelated unsent drafts and permanent pairing.

#### Scenario: A live cache outgrows its budget
- **WHEN** many distinct history/activity snapshots are observed without a save
- **THEN** optional snapshots are evicted under the shared budget and expired
  entries are unavailable, while current UI content and user intent remain intact.

### Requirement: Reading computation preserves owner publication
Large decoding, validation, merge and byte-admission work SHALL execute through
the injected computation dispatcher. Publication SHALL remain on the owner
dispatcher after rechecking the original owner and captured window state.

#### Scenario: Ownership changes during computation
- **WHEN** navigation, logout or a concurrent read replaces captured state while
  computation is suspended
- **THEN** the old result cannot restore retired data or overwrite a newer window;
  a surviving admission recomputes against its current immutable inputs.

### Requirement: Logout cleanup has independent recoverable outcomes
Logout SHALL hide private UI before local persistence and SHALL attempt remote
revocation independently of local-save success. Local cleanup and remote failure
SHALL be visible with retry. Failed local cleanup SHALL block a new pairing from
overwriting its unresolved state; a storage exception SHALL NOT escape the action job.

#### Scenario: The local logout write fails
- **WHEN** the private store refuses a cleared-state write
- **THEN** private UI remains hidden, remote revocation is still attempted, and
  localized retry feedback remains until local cleanup succeeds.

#### Scenario: Remote logout is unavailable
- **WHEN** local clearing succeeds but the PC does not acknowledge revocation
- **THEN** local credentials remain cleared and the remote outcome is separately
  retryable without restoring the former connection.

### Requirement: Desktop status uses explicitly audited stream versions
The PC observer SHALL admit the audited Desktop status stream versions 11 and
13 through its existing bounded selective projection. Owner, source generation,
admitted follow sequence and patch base revision SHALL remain authoritative.
Unsupported stream versions SHALL NOT publish current runtime or pending input.
Reads SHALL NOT acquire execution ownership or dispatch a command to recover.

#### Scenario: Current Desktop publishes version 13
- **WHEN** an admitted current owner publishes a version 13 snapshot or a patch
  with the expected base revision
- **THEN** the observer updates runtime and scoped pending state through the
  same projection and freshness checks as the audited version 11 stream.
- **AND** an unknown stream version or changed owner invalidates the observation
  rather than granting command or pending-input authority.

### Requirement: Reading snapshot persistence has separate failure feedback
A failed local save of already-observed history, event windows, activity or catalog
SHALL remain visible as local-storage recovery without claiming a source outage.
A later successful full-state commit SHALL clear only local-save feedback. Real
network errors SHALL remain recoverable independently. Commands, credentials and
attachment metadata SHALL retain their existing fail-closed durable commit rules.

#### Scenario: An upload and a history snapshot encounter the same disk refusal
- **WHEN** transfer bytes finish, attachment metadata and a concurrent reading
  snapshot cannot save, then explicit attachment retry commits the full state
- **THEN** the same file and independent draft become durable without another
  upload, no stale Offline fallback or Retry remains, and no message is dispatched.

#### Scenario: Storage repair happens during a real source outage
- **WHEN** an unrelated full-state save succeeds while history or catalog reads
  still have a real network failure
- **THEN** storage feedback clears while source recovery remains available; the
  successful save does not assert that the source reconnected.

#### Scenario: Catalog content is unchanged after local refusal
- **WHEN** explicit read recovery receives not-modified for a catalog whose
  earlier snapshot save failed
- **THEN** it retries that local save and clears the warning only after success,
  without adding writes to ordinary successful not-modified polls.

### Requirement: Application observation has an owned scheduler
Android SHALL give the application read loop its visibility, request lifetime,
first-read settlement and retry state. It SHALL retain parallel catalog/history
reads, five-second successful cadence, capped transient/429 backoff and explicit
recovery without replaying commands or reading closed history bodies. Feature
readers SHALL retain their independent ownership and existing display policy.

#### Scenario: Temporary connectivity fails more than three times
- **WHEN** a visible chat experiences transport loss or a retryable HTTP failure
- **THEN** current history/catalog, activity, questions, queue, event outlines,
  opened agent discovery and failed composer reads keep recovering automatically,
  with increasing pauses capped at thirty seconds (at least sixty for429), while
  retaining saved content and the single bottom problem surface until recovery.
- **AND** returning to foreground restarts the current read owner immediately;
  background/navigation cancels obsolete reads and waits, without replaying any
  command, answering/skipping a question or fetching a closed body.

#### Scenario: The main conversation observation stops or waits for events
- **WHEN** the foreground owner is authenticated and catalog or history reads
  fail or the event stream is quiet
- **THEN** Android SHALL keep observing eligible composer settings independently,
  at ten seconds after success and with its own failure backoff. A retired
  owner cannot publish settings or start overlapping requests.

#### Scenario: A live turn precedes the catalog row
- **WHEN** a loaded active chat is missing from the catalog head
- **THEN** the Bridge SHALL recheck eligible missing IDs in bounded background
  batches using the ordinary account-scoped catalog. Empty results and failed
  probes preserve the current index. Only confirmed membership admits a row.

#### Scenario: More than eight chats may need an answer
- **WHEN** the observed active set contains up to 24 chats
- **THEN** the Bridge SHALL rotate question discovery in batches of at most
  eight. Reordering cannot starve the remaining chats. Retirement of an alert
  requires its own evidence. Changing the source resets discovery.

#### Scenario: A pooled connection closes after receiving a request
- **WHEN** a reused HTTP connection loses its acknowledgement
- **THEN** GET may reconnect within the existing request deadline, while POST
  keeps its uncertain outcome and is never replayed by transport recovery.

#### Scenario: Catalog fails while the selected conversation receives messages
- **WHEN** the parallel catalog read fails but history successfully publishes new
  messages
- **THEN** only the catalog records that failure, history remains current, and
  the shared retry policy does not overwrite either source's reported result.
- **AND** a later successful catalog read, including not-modified, clears its
  warning; a separate history failure remains visible until history recovers.

#### Scenario: A failure requires intervention
- **WHEN** certificate/protocol validation, authorization or bounded response
  validation fails permanently
- **THEN** recovery remains explicit and neither insecure transport nor an
  unbounded automatic invalid-response loop is introduced.

#### Scenario: The visible phone changes network

- **WHEN** the default network changes while a chat is visible
- **THEN** replace the read loop, validate the identity and merge the latest
  page into the current history. Keep older pages, open command details, the
  agent list and reviewed drafts for the same selection. An actual account
  change or revoked connection still enforces the existing privacy boundary.
- **AND** a background network callback starts no reads.

#### Scenario: A loop is replaced before dispatch
- **WHEN** foreground, navigation, background or owner cancellation retires a loop
  before its first coroutine event runs
- **THEN** its first-read waiter settles and the current loop can progress without
  losing the independent draft or permanent pairing.

#### Scenario: Retired validation finishes late
- **WHEN** an obsolete identity read completes after a replacement loop starts
- **THEN** it cannot initialize features, report its failure into or clear that
  replacement, including after the old job actually completes.

#### Scenario: A read retires observation during private cleanup
- **WHEN** identity or a parallel catalog read retires the application loop
- **THEN** the originating read can finish suspending durable cleanup without
  cancellation of its ancestor; the retired loop admits no subsequent iteration.

#### Scenario: Event notifications arrive in a burst
- **WHEN** live wait or SSE receives repeated source notifications
- **THEN** the PC coalesces them and spaces native revision probes on the request
- **AND** Android runs any resulting reads with the existing automatic retry policy.

#### Scenario: The reader leaves a chat with an open event stream
- **WHEN** navigation or backgrounding retires the stream owner
- **THEN** Android cancels the HTTP call even if the response is waiting for its next event,
  and stream callbacks can publish only through the current owner.

### Requirement: Side observations and child navigation have feature owners
Android SHALL give activity polling, explicit command details and agent discovery
independent request, retry and volatile-cache ownership. Question cancellation
SHALL retain its own lifecycle marker. Child routes and reading-position storage
SHALL preserve existing source eligibility, ancestry, bounds and parent restoration.

#### Scenario: Progress or details complete after navigation
- **WHEN** a former reading owner completes while a new request is pending
- **THEN** it cannot publish into, revoke, clear or throttle the newer owner,
  including after its actual job finishes.

#### Scenario: Details or agent lists are not opened
- **WHEN** the user leaves those views closed
- **THEN** no detail/list body is requested; opened details revalidate their own
  four-entry minute cache without persisting output, and automatic agent refresh
  preserves loaded pages until explicit refresh.

#### Scenario: A child is opened and its parent restored
- **WHEN** an eligible direct child opens and the user returns
- **THEN** the parent keeps its independent draft, scoped windows and keyed
  reading position, with the existing ancestry and memory admission limits.

#### Scenario: A side read detects current revocation
- **WHEN** activity, details or discovery detects device revocation
- **THEN** retiring its owner does not cancel that read's durable private cleanup.

#### Scenario: Authorization refresh completes before activity dispatch
- **WHEN** a refresh provides the access credential for a pending activity read
- **THEN** the read uses the refreshed credential and the compact view. Closed
  tool previews remain unloaded until explicitly opened.

### Requirement: Primary and media reads retain independent lifetimes
Android SHALL isolate expected primary-read failures from sibling work, coalesce
current-page reads and retire obsolete requests without replaying old failures.
Media SHALL retain its two-read, eight-MiB per-file, sixteen-MiB cache and preview
pinning limits without persisting bytes. Parent windows SHALL retain existing
navigation identity, memory admission and restoration behavior.

#### Scenario: A primary read fails or is replaced
- **WHEN** a current-page request fails or a newer request replaces it
- **THEN** sibling work continues and obsolete replies or cleanup cannot replace
  the current page, credentials or draft.

#### Scenario: Media completes after navigation
- **WHEN** a former chat's bytes or error arrive after a different chat opens
- **THEN** its preview and independent draft remain intact, including after the
  old request actually finishes.

#### Scenario: Parent retention cannot admit a large child
- **WHEN** a child window exceeds the existing memory admission bounds
- **THEN** the previously retained parent remains available and route admission
  keeps its established explicit error behavior.

### Requirement: Event-window reads have independent owners
Android SHALL give event-window polling, lazy-body admission, caches and retry
state a feature owner. Retired reads SHALL NOT block or clean up a newer reading
window. A read reporting current revocation SHALL allow durable private cleanup
to finish before retiring. Existing disclosure, paging, draft and memory bounds
SHALL remain intact.

#### Scenario: An old group does not cancel promptly
- **WHEN** two former-selection group reads outlive cancellation
- **THEN** a newly selected chat can load an explicitly opened group independently
  and late former replies cannot replace its window or remove its pending job.

#### Scenario: Current history reports device revocation
- **WHEN** an event read receives explicit device_revoked
- **THEN** it can clear the current screen and persist the cleared credentials
  without its feature cancellation cancelling that same cleanup operation.

#### Scenario: An outline is observed without expansion
- **WHEN** closed descriptors are installed, refreshed or restored
- **THEN** no body read is admitted until expansion or an explicit body retry,
  and existing cached rows remain visible through a failed revalidation.

### Requirement: Native authentication belongs to its originating session
Android SHALL bind each authenticated operation, refresh and retry to its original
server/device session. Cancelled or replaced owners SHALL NOT publish into,
dispatch through or revoke a newer session. Pair/refresh credentials SHALL be
published after private-state commit. Permanent pairing, exact recovery IDs,
drafts and existing feature actions SHALL remain available.

#### Scenario: An old send returns unauthorized after a new pairing
- **WHEN** the former owner's request returns HTTP 401 after logout and re-pairing
- **THEN** it cannot retry its payload through the new API or alter the new draft.

#### Scenario: An old owner reports explicit revocation
- **WHEN** that delayed response arrives after a different host is paired
- **THEN** the newer key, saved state and screen remain intact.

#### Scenario: A new credential cannot be saved
- **WHEN** pairing or refresh returns a known result but its local commit fails
- **THEN** the previous durable session remains usable, the result/operation is
  retained for an exact retry and no unsaved credential is published.

#### Scenario: Refresh is still running for a former owner
- **WHEN** a new session is established while the former refresh cannot cancel
- **THEN** the new session has independent refresh admission and the late result
  cannot overwrite or block its authorized reads.

### Requirement: Committed permanent authorization state
The BFF SHALL publish issued credentials and source-identity changes only after
their private state commits. A failed issuance SHALL NOT enter the successful
reply cache or another operation's snapshot. Failed refresh SHALL preserve the
permanent key and existing valid access. Explicit revocation SHALL deny new
access while its failed persistence awaits a durable retry.

#### Scenario: A credential write fails
- **WHEN** pairing or refresh cannot save its new authorization state
- **THEN** its exact retry cannot return a memory-only credential; successful
  issuance remains reopenable after restart with the permanent key unchanged.

### Requirement: Authenticated device boundary
The BFF SHALL require a valid device session for all private resources and SHALL
support one-use registration, short access expiry, permanent device refresh and immediate revocation. Pairing
SHALL authorize the PC host independently of the current Codex account; source
changes SHALL NOT delete credentials, change their scope or replay operations.

#### Scenario: Unauthenticated access
- **WHEN** a caller requests private data without a valid device token
- **THEN** no private content is returned and the request fails with HTTP 401.

#### Scenario: Revoked device
- **WHEN** a paired device is explicitly revoked on the PC
- **THEN** its access and refresh requests fail and Android clears private state.

#### Scenario: Source changes or BFF restarts
- **WHEN** the signed-in Codex source changes while running or before startup
- **THEN** existing pairing, refresh credentials and receipts remain valid,
  source caches are invalidated and saved mobile queue rows are paused.

#### Scenario: Source changes during automatic dispatch selection
- **WHEN** a queue worker already selected a row before detecting a source change
- **THEN** it rechecks the persisted pause before dispatch and retains the row.

#### Scenario: Long offline period or lost refresh response
- **WHEN** a paired phone returns after years offline or retries a lost refresh response after BFF restart
- **THEN** its unchanged device credential obtains short-lived access without new pairing.

#### Scenario: Recoverable authorization failure on Android
- **WHEN** refresh fails or a resource returns generic HTTP 401 without explicit revocation
- **THEN** Android retains the encrypted credential, draft and saved view, preserves the refresh operation and allows bounded retry.

#### Scenario: Observation cancelled during refresh reservation
- **WHEN** lifecycle or connectivity restarts observation before a refresh-operation write commits
- **THEN** retry preserves the same in-memory operation ID and commits it before any refresh request
- **AND** cancelled or failed storage cannot authorize an unrecorded network attempt or erase the permanent device key.

#### Scenario: Legacy registration migration
- **WHEN** schema-1 state contains a non-revoked device past its former expiry
- **THEN** upgrade preserves its identity and credential hash with permanent validity, while revoked records remain revoked.

### Requirement: Reconnect to the active managed app-server

The PC server SHALL resolve a configured managed app-server installation through
its active selection when it opens a connection. A package update SHALL keep
the existing pairing and require a fresh protocol handshake on reconnect.
Admission SHALL validate the peer and responses used by the adapter. A release
number alone SHALL NOT prevent a compatible peer from reconnecting.

#### Scenario: The managed installation rotates its selected release
- **WHEN** the running app-server disconnects and the installer selects a new
  executable
- **THEN** the server reconnects using the selected executable, validates the
  handshake and restores source readiness without replaying operations.

#### Scenario: The app-server reports the Desktop display name
- **WHEN** a managed app-server returns a bounded, control-free `userAgent`
  with the exact `Codex Desktop` product and a valid build version
- **THEN** the adapter completes the handshake and reads through the current
  connection. Other multiword products remain invalid.

### Requirement: Bounded observation without ownership
The adapter SHALL read existing chats without resume, start, mark-read or writer
acquisition. The API SHALL distinguish activity coverage from per-process loaded IDs.

#### Scenario: Open existing chat
- **WHEN** a user selects an existing chat
- **THEN** the client receives at most ten latest turns within 128 KiB and an honest
  upstream cursor or an explicit paging-unavailable result.

#### Scenario: Priority before history
- **WHEN** the chat list opens while a selected chat has slow history
- **THEN** priority and the first ten recent rows render independently of history.

### Requirement: Stable lifecycle and pagination
Android SHALL retain shown messages through transient failures, guard late replies,
deduplicate requests and recover from background using bounded current snapshots.

#### Scenario: Delayed navigation response
- **WHEN** the user navigates A to B to A while requests are pending
- **THEN** only the current generation can update the selected view.

#### Scenario: Process recreation
- **WHEN** the process restarts after a selected chat and draft were saved
- **THEN** it restores compatible private state and revalidates the latest ten turns.

#### Scenario: Private state temporarily unavailable on notification launch
- **WHEN** the encrypted state cannot be opened temporarily while launching from a notification
- **THEN** the client keeps the original file and notification target, permits retry, and verifies the target against the restored device before opening the chat.

#### Scenario: Private state permanently unreadable or incompatible
- **WHEN** the saved schema is unsupported or the private data cannot be decrypted
- **THEN** the client keeps the original file and offers update or recovery guidance appropriate to the cause.

#### Scenario: Activity remains unchanged during repeated validation
- **WHEN** the server repeatedly confirms an activity revision with HTTP 304
- **THEN** Android reuses the validated projection and checkpoints its freshness periodically so that it remains available after an offline restart.

#### Scenario: Idle cache expiry
- **WHEN** a prepared session is idle and unused for ten minutes
- **THEN** its temporary BFF state is released without deleting Codex history.

### Requirement: Read-only context and account status
The BFF SHALL expose bounded authenticated context and account quota measurements
without resuming a chat, sending, acquiring a writer or changing read state.
Context SHALL use the latest model measurement and its reported window.
Missing fields SHALL remain unknown. Each supplied quota period SHALL retain
its reported remaining capacity and source reset time.

#### Scenario: OpenAI is active on the PC
- **WHEN** Android requests status with OpenAI as the active source
- **THEN** the BFF reads the current account quota through `account/rateLimits/read`.

#### Scenario: A local Codex LB provider is active on the PC
- **WHEN** the BFF verifies Codex LB as the active provider of the local App Server
  and can read its configured key from the Bridge process environment
- **THEN** the BFF requests `GET /v1/usage` on the verified provider's origin
  using that key and rejects redirects
- **AND** the BFF projects the key's explicit quota windows and the available
  five-hour and weekly pool percentages separately in the existing status response
- **AND** only an explicit key limit's reported reset time can supply its deadline.
  Pool windows have no reset deadline in this response
- **AND** the provider key stays on the PC. The status response contains only the
  normalized quota measurements and their labels.

#### Scenario: The active provider supplies partial or unavailable quotas
- **WHEN** Codex LB omits or hides some measurements or its quota endpoint cannot
  be read
- **THEN** Android shows the measurements that are available and leaves other
  windows unknown while preserving independent context data
- **AND** global upstream aggregates cannot fill a key limit or a key-accessible
  pool window.

#### Scenario: Change chat, account or lose a measurement
- **WHEN** the selection or source changes, or an older request finishes late
- **THEN** no counter from the previous scope appears current. Missing data stays
  unknown.

#### Scenario: A live context measurement is unavailable
- **WHEN** the authenticated thread metadata identifies a local rollout and the
  latest complete saved token measurement is available within a bounded read
- **THEN** the BFF reports the model window, last measured tokens and saved time
  for the exact thread without resuming it
- **AND** Android labels the saved measurement separately from live values and
  from the time at which account limits were fetched
- **AND** a missing or changed file, unverified identity, compaction or revert
  without a later measurement leaves the saved measurement unavailable.

### Requirement: Confirm quota recovery before continuing a chat

For a supported quota source, Bridge SHALL persist a machine-wide, default-off
automatic continuation setting. The paired Android settings and Windows Bridge
SHALL read and change the same value. When enabled, Bridge SHALL discover
eligible chats from the active source and check quota recovery independently
of the phone. Disabling the setting SHALL close automatic dispatch admission.
The status view SHALL retain available quota measurements and reset estimates.

#### Scenario: An eligible chat regains ordinary included usage
- **WHEN** a fresh, account-matched native response explicitly allows ordinary
  included usage and the existing chat owner confirms that the same quota-failed
  turn is still eligible
- **THEN** the Bridge starts one empty continuation with inherited settings in
  the same chat and records the owner acknowledgement
- **AND** the original prompt, attachments and existing history stay in that chat.

#### Scenario: A quota estimate expires or the source is unavailable
- **WHEN** the stated reset time has passed or the latest quota read lacks an
  affirmative ordinary-usage decision
- **THEN** the Bridge sends nothing on the strength of the time or percentages
- **AND** the read-only status endpoint remains usable for any measurements the
  source supplies, including Codex LB quotas.

#### Scenario: A Codex LB chat sees its exhausted quota recover
- **WHEN** the verified shared provider reports exhausted quota for the current
  key and a later read shows both pool windows and reported key limits available
- **THEN** the Bridge may attempt one continuation of the exact latest failed
  turn while the chat owner, provider route and key still match
- **AND** missing pool measurements or a key change cannot trigger an attempt.

#### Scenario: The target becomes stale or the owner response is lost
- **WHEN** the chat advances, the source or machine setting authority is no longer
  current, or the owner cannot confirm the effect of a dispatch
- **THEN** the Bridge SHALL NOT automatically dispatch again for that turn
- **AND** disabling automatic continuation cannot retract an admitted dispatch.

#### Scenario: An older paired client cancels its scheduled continuation
- **WHEN** an older paired client cancels the exact waiting turn
- **THEN** automatic discovery SHALL respect the cancellation for that turn
  across a Bridge restart and keep later turns eligible
- **AND** the user can still continue the canceled turn manually.

#### Scenario: Continue an interrupted chat manually
- **WHEN** the user activates the empty composer continuation for the exact
  latest interrupted or quota-failed turn and the native writer is eligible
- **THEN** the Bridge starts an empty turn with a native continuation cue
- **AND** the app accepts this action with either value of the machine setting
  and preserves the existing transcript without replaying the user input.
- **AND** a verified quiet, unloaded shared session keeps the action available
  when the user reopens the chat.

### Requirement: Distinguish reply settings from current chat speed
Android SHALL place a read-only **Model and speed** section before context
and quota in **Status and limits**. The section SHALL update as the selected
chat's history, activity and composer observations arrive.

#### Scenario: Identify the current or last reply
- **WHEN** the latest turn in current history is in progress or completed
  and current activity, when present, agrees on the thread, turn and state
- **THEN** the sheet shows **Replying now** or **Last reply** respectively,
  using that turn's model and reasoning effort. The model's catalog label
  takes precedence when available.
- **AND** missing, stale or conflicting evidence leaves the affected values
  unknown. Android SHALL NOT substitute an earlier turn, the draft selection
  or the chat's last saved Desktop settings.

#### Scenario: The chat speed differs from the reply's service tier
- **WHEN** the computer confirms the current chat speed
- **THEN** the sheet displays that next-turn choice independently of the
  current or last reply's recorded speed. A reply speed row appears only
  with evidence for that same reply. A saved speed for the active user and
  model may appear as a separate hint when chat speed is unknown. The hint
  cannot select a menu item or create a history transition.
- **AND** an unknown speed, an unconfirmed write or a failed composer read leaves
  the speed unavailable. Reading the sheet never changes a setting or sends
  a message.

### Requirement: Place precise quota reset countdowns in details
Android SHALL show remaining quota percentages in the compact chat menu and
reserve token counts, reported periods, absolute local reset dates and live
countdowns for the status sheet. The countdown SHALL use the source observation
time plus monotonic elapsed time since receipt, retain days, hours and minutes,
and round up only a final partial minute.

#### Scenario: View current status
- **WHEN** the user opens the chat menu and then status details
- **THEN** the menu shows only reported remaining quota percentages. The details
  show context, quota periods, absolute reset dates and remaining time components
  without changing the draft or conversation state.

#### Scenario: Missing or elapsed reset deadline
- **WHEN** a quota window has no reset timestamp or its reported timestamp has elapsed
- **THEN** details show an unknown reset time or an awaited update. The reported
  percentage stays intact without inferring a fixed period or restored quota.

#### Scenario: Keep details open
- **WHEN** status details remain open as time advances
- **THEN** the countdown advances from the source observation without changing
  reported balances or dispatching commands.

#### Scenario: Device and server clocks differ
- **WHEN** the phone wall clock differs from the server clock
- **THEN** elapsed device time advances the source observation, without inflating
  the remaining interval because of wall-clock skew.

### Requirement: Reproducible acceptance evidence
The project SHALL provide pinned bootstrap, doctor, verification, APK and UI commands
and SHALL report mock, real BFF, live Codex, emulator and physical-device evidence separately.

#### Scenario: Android UI verification
- **WHEN** the vertical-scenario test runs on an emulator or device
- **THEN** it drives actual Compose screens and retains test results, screenshot and logcat.

### Requirement: Bounded authenticated attachment inspection
Attachment reads SHALL require a current device session and verified source
scope (thread, turn, item and opaque attachment ID). The BFF SHALL NOT accept
arbitrary paths or remote URLs. The 8 MiB limit SHALL apply only to previews.
Metadata SHALL report the source name and byte length without file bytes.
Downloads SHALL stream exact bytes and stop on source change or device
revocation.

#### Scenario: Wrong attachment identity
- **WHEN** a client changes the thread, turn, item or opaque attachment ID
- **THEN** a missing source match does not expose file bytes.

#### Scenario: Account changes during a preview
- **WHEN** the native account changes while preview bytes load
- **THEN** the pending response returns 409 source_changed without those bytes,
  and the existing device pairing remains valid for a fresh request.

#### Scenario: Device revoked during a preview
- **WHEN** device access is revoked while preview bytes load
- **THEN** the request returns 401 without private media.

#### Scenario: Save a source-backed file above the preview budget
- **WHEN** a valid device requests metadata and then downloads a verified file
  larger than 8 MiB
- **THEN** metadata reports the exact size and the download returns every byte,
  while a preview request for the same file reports the preview limit.

#### Scenario: Device access changes during a download
- **WHEN** a device is revoked before the response starts or during transfer
- **THEN** the BFF rejects the request with 401 before sending bytes or aborts
  the started stream.
- **AND** refreshing credentials for the same still-paired device permits an
  admitted stream to finish.

#### Scenario: Inspect an attachment
- **WHEN** an authorized client requests a proven image or file
- **THEN** only the selected source is read, without resuming execution,
  changing Desktop selection or marking the conversation read.

### Requirement: Preserve submitted upload sources
The BFF SHALL retain an uploaded file referenced by an accepted or uncertain
submission at its existing path. Retained files SHALL count toward existing
storage bounds. Unsubmitted uploads and confirmed refusals SHALL retain their
ordinary twenty-four-hour expiry. Legacy submitted files SHALL be preserved only
with source evidence; the upgrade SHALL NOT silently expire proven attachments.

#### Scenario: Accepted upload ages past the draft expiry
- **WHEN** a submitted attachment is older than twenty-four hours
- **THEN** its source file remains available after maintenance and restart.

#### Scenario: Refused or unsubmitted upload expires
- **WHEN** an upload is unused or its only submission was definitively refused
- **THEN** ordinary expiry can remove it without affecting retained attachments.

### Requirement: Reviewed tokenizer updates preserve bounded observation
Dependency updates SHALL preserve framed raw-token source observation, Unicode,
scalar types, message order, exact rich pending claim data and filtering without
using whole-document transcript assembly. Malformed frames SHALL publish nothing;
existing header, nesting, key, scalar, projection and claim bounds SHALL remain.

#### Scenario: Fragmented and adjacent native frames
- **WHEN** source replies and snapshots arrive across arbitrary UTF-8/header byte boundaries or together
- **THEN** admitted values retain their original types and order without retaining discarded transcript bodies.

#### Scenario: Rich claim and unrelated response
- **WHEN** an explicitly pending queue claim contains original text/image/file context and an unrelated reply contains the same data
- **THEN** the pending claim retains exact content/settings while the unrelated reply cannot expose or dispatch it.

#### Scenario: Invalid or excessive frame
- **WHEN** a frame is malformed or exceeds existing wire/depth/key/scalar/projection limits
- **THEN** observation fails closed without partial publication or increasing an existing admission budget.

### Requirement: Observe a shared App Server directly

When the PC host explicitly selects `shared` mode for a verified shared Desktop
launcher, it SHALL observe the managed App Server directly for catalog and Push
state. It SHALL preserve source generation and exact turn identity. The shared
mode SHALL require a managed App Server.

#### Scenario: A request belongs to another App Server client

- **WHEN** the managed App Server sends the Bridge a request that the Bridge does not implement
- **THEN** the Bridge SHALL leave the request pending for its existing owner and SHALL continue to respond to supported account refresh requests.

#### Scenario: Stop an already loaded turn

- **WHEN** the shared App Server reports an active turn and the phone explicitly stops the chat
- **THEN** the Bridge SHALL interrupt the exact observed turn without first resuming the chat.

### Requirement: Observe explicitly trusted project hooks

In independent Desktop mode, the PC host SHALL support passive observations from
an explicitly trusted local project hook. Hook delivery SHALL use the authenticated PC loopback boundary and
retain only bounded metadata. Admission SHALL verify the project working
directory, exact latest Desktop turn, local Desktop owner and native source generation.

#### Scenario: Observe a model attempt in the selected project

- **WHEN** a trusted project hook reports a sampling attempt for the verified active turn
- **THEN** the PC diagnostic view shows the attempted model, attempt number and observation time
- **AND** the observation SHALL leave composer settings and Desktop ownership intact.

#### Scenario: A permission hook runs or the blocking question tool is called

- **WHEN** a trusted project hook reports a matching permission or question tool event
- **THEN** the PC diagnostic view records that event, correlating tool return with its invocation
- **AND** a human-waiting notification SHALL require separate evidence of a current exact human request from the owning executor.

#### Scenario: A project, owner, turn or source changes

- **WHEN** an event fails the current directory, owner, turn or generation checks
- **THEN** the event SHALL be discarded and retired observations SHALL stay out of the current view.

#### Scenario: The passive callback cannot be delivered

- **WHEN** a hook payload is unsupported, or its bounded link to the PC is unavailable
- **THEN** the callback SHALL return quietly so Codex can continue its normal flow.

### Requirement: Independent saved PC server sessions on Android

Android SHALL preserve each saved PC's permanent refresh credential and scoped
private state in encrypted storage. The preceding single-server state SHALL
become the first selected connection with its existing credential, snapshots
and durable user intent. Each new connection SHALL use its own API v1 pairing.
Selection SHALL retain inactive connections without revoking them. Explicit
logout and confirmed revocation SHALL affect only their originating connection.

#### Scenario: Upgrade an existing pairing

- **WHEN** an updated app opens an existing paired single-server state
- **THEN** it selects that connection with its original permanent credential, saved chat and drafts, including previously admitted operation IDs and attachment metadata.

#### Scenario: An earlier connection still has work in progress

- **WHEN** an authenticated read, command or refresh outlives a switch to another saved PC
- **THEN** its response cannot update the selected PC's UI, credentials or operation state.
- **AND** an ambiguous command stays bound to its original connection and retains its existing recovery rules.

#### Scenario: One saved server revokes the phone

- **WHEN** the selected connection confirms that its device registration has been revoked
- **THEN** Android clears that connection's private state and retains the other saved connections.

### Requirement: Push delivery from enabled saved PC servers

Android SHALL accept Push from each saved connection with notifications enabled.
Each connection SHALL retain its own registration, binding, key, delivery
state and authenticated receipt authority. Android SHALL show each saved PC's
delivery status. Opening a delivery page SHALL leave chat selection intact.
Actions on that page SHALL apply to its exact saved pairing and notification
intent. Selecting another PC for chats SHALL preserve existing delivery.

#### Scenario: A saved PC sends while another PC is selected

- **WHEN** an enabled saved connection sends a valid, unexpired Push event while another connection is selected
- **THEN** Android posts a notification identifying the originating PC without changing the selection and acknowledges the event to its originating PC using that connection's credential.
- **AND** repeated events deduplicate within their originating connection. Notifications with the same event ID from different saved connections can coexist.

#### Scenario: A notification is opened

- **WHEN** the user taps a notification whose exact saved pairing remains current
- **THEN** Android selects that connection and opens its chat, including when another PC has a chat with the same ID.
- **AND** Android can offer a next-message suggestion from a completion notification after confirming the notified turn is still the latest completed reply. Input and test notifications leave the ordinary composer unchanged.

#### Scenario: A notification's connection is disabled or removed

- **WHEN** a saved connection disables notifications, is removed, or is confirmed revoked
- **THEN** Android discards its pending notifications and stale targets while delivery for other enabled connections continues.
