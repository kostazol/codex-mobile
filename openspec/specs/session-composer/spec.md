# session-composer Specification

## Purpose
Expose supported composer choices and authenticated session-server commands with
durable retry semantics and bounded device-scoped file uploads.

## Requirements

### Requirement: Confirmed Desktop incompatibility is explicit

The server SHALL distinguish confirmed unsupported current-owner protocol or
command-handler behavior from unavailable transport and unknown delivery. It
SHALL expose the optional typed error action `adapt_pc_server` for confirmed
incompatibility. Android SHALL show a localized warning that PC server changes
are required without opening generic failure details, scoped to the original
connection, conversation and read/action source.

#### Scenario: An updated Desktop emits an unsupported current stream
- **WHEN** a well-formed protocol version is unsupported on the accepted local
  owner/generation/follow sequence
- **THEN** current reads fail explicitly with `desktop_incompatible` and the
  adaptation action, without waiting through repeated snapshot recovery or
  acquiring a different writer. Foreground observation can surface the warning
  without sending a message.

#### Scenario: A broker refuses an audited queue method
- **WHEN** an exact matching no-handler refusal is followed by successful
  read-only confirmation of the same live owner and generation
- **THEN** the known HTTP 422 `command_rejected` response carries the adaptation
  action and an explicit needs-changes message. The editable draft remains
  available and no alternate method/writer is tried.

#### Scenario: A refusal races an owner replacement
- **WHEN** the old owner cannot be reconfirmed after the broker refusal
- **THEN** the result remains a known refusal without a fabricated compatibility
  verdict. Offline, malformed, foreign and missing-version observations cannot
  produce that verdict either.

#### Scenario: Incompatibility precedes any message command
- **WHEN** initial owner acquisition proves incompatibility before dispatch
- **THEN** mutation admission returns a known HTTP 422 refusal with the typed
  action, retaining the draft and avoiding an unknown-delivery reservation.
  A failure after possible admission retains its existing uncertainty fence.

#### Scenario: A different source succeeds or the conversation changes
- **WHEN** an unrelated read succeeds while a compatibility issue exists
- **THEN** it cannot clear that issue. Matching verified recovery clears its own
  read issue, and a retired connection/conversation cannot publish into the new
  one. Saved ambiguous commands remain fenced until explicit result review.

#### Scenario: A known refusal is retrieved again
- **WHEN** the same operation is retried or its journal is reopened
- **THEN** the original refusal and typed adaptation action are returned without
  another effect; older rows without the optional field remain compatible.

### Requirement: Local new chat drafts and first send

Android SHALL start a private local draft for New chat from the feed, project
or conversation menu. It retains text, staged files, saved PC identity and
destination. Opening, editing, dismissing or discarding it SHALL perform no
thread creation, resume, settings write or automatic upload. Android SHALL
show the explicit model and reasoning effort before the first send.

#### Scenario: Open the draft editor
- **WHEN** a new draft opens and Android focuses its input
- **THEN** the New chat title and Back stay visible in the header.
- **AND** the PC and project selectors are visible immediately above the
  composer, including while the on-screen keyboard is open.

#### Scenario: Suggest the model and reasoning effort
- **WHEN** a draft opens or the selected PC changes
- **THEN** Android loads choices from that PC's authenticated read-only catalog.
- **AND** an unconfigured draft uses the supported observed pair from the most
  recently active chat in the selected project, including explicit No project.
  Changing the project recomputes the pair for that destination.
- **AND** if the observed pair is missing or unavailable, Android uses the
  supported default configured for that PC pairing. If no configured default
  works and no pair was observed, it may reuse a confirmed Mobile pair for the
  exact project. Otherwise it uses the catalog's available model and effort.
- **AND** Android displays the concrete pair and lets the user change it. A
  manually selected model retains the current effort when supported, otherwise
  selects the nearest supported lower effort (or nearest higher effort if no
  lower level exists). With no comparable prior effort, it uses the supported
  catalog default. An existing draft retains valid choices when reopened.

#### Scenario: Resolve and change a destination
- **WHEN** the user starts from an exact folder or confirmed chat membership
- **THEN** its PC and project, including explicit No project, are prefilled.
- **AND** a PC list or project index uses that PC's last successful Mobile send
  destination. All uses the last successful Mobile PC and that PC's destination.
  The active or only PC is the fallback before a successful send. Unknown
  membership requires explicit selection, and an offline destination remains
  selected until the user retries or changes it.
- **AND** changing PC retains local input while loading its own choices. Server
  attachment IDs and permission selections do not carry across PCs.

#### Scenario: Keep work after closing or restarting Android
- **WHEN** the user closes a nonempty draft or the phone process stops
- **THEN** its distinct local draft can be reopened in All and matching scopes
  with text, files and choices intact. An empty draft can close without a row.
  The user can explicitly discard a saved draft.

#### Scenario: Send the first message
- **WHEN** the user sends text or a file with a supported model and effort
- **THEN** Android locks the exact destination and input, prepares attachments
  there and durably reserves creation with explicit project or projectless
  intent. Duplicate taps share the same operation.
- **AND** Android immediately shows the submitted text and file names in a
  readable outgoing message with a sending status while creation, delivery or
  a requested receipt check is in flight. A saved request becomes actionable
  once the attempt ends with an unresolved result.
- **AND** Android verifies the creation receipt and saves the real thread before
  retiring the creation operation. It verifies live composer choices and
  rejects conflicts, including queue-only ownership, before reserving a separate
  first-message operation with both values on that exact PC and thread.
- **AND** if the pair becomes unavailable after the user taps Send, Android
  shows a supported replacement before it accepts another tap to submit.
- **AND** accepted send retires the draft, retaining the outgoing message until
  its matching source history row is displayed. It opens the conversation
  automatically only while the user is still viewing that draft.

#### Scenario: History displays a sent attachment under its storage name

- **WHEN** a sent message appears as a complete user row in the same chat and
  the history names an attachment by its managed upload filename
- **THEN** Android recognizes that filename using the exact upload ID and
  submitted attachment label. The history row replaces the temporary outgoing
  card even if the attachment order differs in the projection
- **AND** an older row does not resolve the card. A storage filename with a
  different upload ID cannot match by its filename suffix alone.

#### Scenario: Leave and reopen a chat while its first send is in flight
- **WHEN** the user sends the first message and leaves the new chat editor
- **THEN** Android immediately provides a distinct local chat row in All and
  the matching PC and project scopes, with a readable title and creation or
  sending status. The user can reopen it, navigate elsewhere or start another
  new chat while its own submission continues.
- **AND** the submission retains its exact pairing, destination and operation
  independently of the visible editor. Completion cannot replace another
  open draft or conversation.
- **AND** an unresolved or refused attempt remains reachable for receipt
  recovery or editing and retry under the existing delivery rules. Opening a
  matching server row or notification for a bound thread also exposes its
  pending draft.
- **AND** an accepted first send remains reachable after closing or restarting
  Android through a persisted shortcut to the exact thread until a matching
  source catalog row appears in the feed, with no duplicate displayed row.

#### Scenario: A creation or first-message acknowledgement is missing
- **WHEN** an acknowledgement is lost or the process stops between stages
- **THEN** Android reconciles the exact creation request or reads the receipt for
  the exact persisted message request. A missing message receipt does not admit
  another send. A known thread remains bound to the same draft for recovery.
  Recovery does not automatically delete that thread or create a replacement.

### Requirement: Suggested next message after a completed turn

After a reply completes in a visible chat with an empty composer, Android SHALL
show the next-message suggestion in the existing message field at the end of
the conversation. The **Add to chat** menu SHALL allow an explicit request for
the latest completed turn. The PC server SHALL require a text-only result for the exact
turn and use `thread/sample` on loaded chats.

#### Scenario: Review the reply before deciding

- **GIVEN** a suggestion is available for the latest completed reply
- **WHEN** the user scrolls up through the reply
- **THEN** the composer collapses to a one-line preview of the suggestion
- **AND** tapping the preview or scrolling back to the end restores the same offer without another request
- **AND** the close action inside the expanded composer explicitly dismisses the suggestion

#### Scenario: Prepare a suggestion

- **GIVEN** the user has requested a suggestion from **Add to chat** and the request is in progress
- **THEN** Android shows its progress in the conversation activity row above the composer
- **AND** the composer keeps its compact height during generation

#### Scenario: Accept the suggestion

- **GIVEN** the selected chat is idle, its latest turn completed, and the composer is empty
- **WHEN** the user changes the suggested text in the message field
- **THEN** the edited text becomes the local draft for that chat
- **AND** the close action asks for confirmation before clearing the edited draft
- **AND** dismissing the confirmation preserves the edited text and does not send anything
- **AND** sending or queueing the draft requires the corresponding explicit action

#### Scenario: Change the settings of a suggestion

- **WHEN** the composer shows a generated suggestion
- **THEN** the model and reasoning effort remain selectable through the
  expanded composer's shared menu. Opening the menu leaves the direct
  suggestion available. Selecting a different supported pair transfers its
  exact text to the local draft and retains the deliberate choice for the
  next submission. Changing models preserves the prior compatible reasoning
  effort, using the existing fallback policy when necessary.

#### Scenario: Send directly from the suggestion

- **GIVEN** the suggestion's completed turn has a verified model and reasoning level and its chat can accept a new turn
- **WHEN** the user taps the composer send arrow with the suggestion unchanged
- **THEN** Android submits the suggestion as a new message with that exact model and reasoning level and leaves the draft empty
- **AND** Android shows those settings in the composer before sending
- **AND** Bridge verifies that the named turn is still the latest completed turn before dispatch
- **AND** Android explains the current reason when direct send is disabled
- **AND** editing remains available for a current suggestion even when direct send is disabled
- **AND** a retry of an admitted operation retains its original message and settings

#### Scenario: Recover completed turn settings from a Windows rollout

- **GIVEN** the native Windows thread reports the exact active rollout using an extended-length local drive path
- **WHEN** Bridge reads the settings of the specified completed turn
- **THEN** Bridge verifies the same local session boundary and returns the settings of that turn
- **AND** a resumed rollout with the same thread ID and a native UUID suffix is supported after validating its header.

#### Scenario: Open a completed reply from a notification

- **GIVEN** a completion notification belongs to the current saved pairing
- **WHEN** the user opens it and the exact notified turn is the latest completed turn
- **THEN** Android may request a suggestion for the empty composer after the chat loads
- **AND** a notification for an earlier turn cannot generate a suggestion for a newer reply

#### Scenario: Write instead of accepting the suggestion

- **GIVEN** the suggestion is present in the composer at the end of the conversation
- **WHEN** the user closes it with the cross
- **THEN** the composer is ready for their own message
- **AND** the same suggestion only returns if the user requests it explicitly

#### Scenario: Request a suggestion from a reopened chat

- **GIVEN** the user opens a chat whose latest turn has already completed
- **WHEN** they request a suggestion from **Add to chat**
- **THEN** Android takes the user to the end of the chat where an available suggestion appears
- **AND** for an unloaded chat the server can generate text from the saved exchange without resuming or sending to the chat
- **AND** an unavailable suggestion leaves the editor ready for ordinary input

#### Scenario: The editor or source changes during generation

- **WHEN** the user starts a draft, adds an attachment, leaves the chat, or a newer turn starts before the result arrives
- **THEN** the late result cannot replace the draft or appear in an ineligible editor
- **AND** a suggestion from a retired chat, source or turn cannot be accepted

#### Scenario: The source cannot provide a suggestion

- **WHEN** the source cannot sample the exact completed turn, the capability is absent, or generation yields no usable text
- **THEN** the composer shows its normal empty state and remains usable

### Requirement: Native attachment transfer ownership
Android SHALL give attachment transfer sources, admission slots, progress,
explicit retry and cancellation an independent connection-owned lifetime through
narrow context/storage ports. Completed metadata SHALL be durable before ready
publication. Existing streaming policy, rich input and independent drafts SHALL
remain supported, without a new client file-size restriction.

#### Scenario: Removing an upload outlives its connection
- **WHEN** cancellation waits for the old transfer and the phone pairs again
- **THEN** cleanup cannot use the newer connection's authority, and retired
  transfers cannot block its upload admission or publish files/progress/errors.

#### Scenario: A completed upload cannot save its metadata
- **WHEN** private storage refuses the commit
- **THEN** the file remains visibly recoverable and unavailable for send; explicit
  retry saves the known result without uploading it again or consuming the draft.

#### Scenario: Removal races a metadata commit
- **WHEN** the transfer is removed while a noncancellable store call is pending
- **THEN** its late result cannot restore the file in the current draft, and the
  current persisted state retains the removal and unrelated fields.

### Requirement: Review an attachment before sending
Android SHALL open a completed or locally staged attachment from its composer
card while preserving the independent draft and its send state. The preview
SHALL use the exact bytes consumed by the upload or the new chat's staged file,
subject to the existing native media limits. Images SHALL support the existing
zoom and pan gestures. Removal SHALL remain a separate action. An unavailable
local preview SHALL be explained without preventing ordinary delivery.

#### Scenario: Check an existing chat's attached image or document
- **WHEN** the user taps a ready attachment in the composer
- **THEN** the app opens its fullscreen viewer using the selected file's local
  upload bytes, without another upload or message submission.
- **AND** closing the viewer preserves the draft and attachment identity. The
  independent removal control removes only its selected file.

#### Scenario: Check a file in a new chat draft
- **WHEN** the user taps a staged attachment before creating the chat
- **THEN** the app reads that local staged file without creating a thread or
  contacting the PC to upload it.

#### Scenario: Swipe between several ready draft attachments
- **WHEN** the user opens any of several ready or locally staged attachments
- **THEN** the viewer starts at the selected file and permits horizontal paging
  in the original attachment order, with the current position visible.
- **AND** a fitted image allows horizontal paging while pinching or dragging a
  zoomed image keeps zoom and pan gestures on that image. Closing the gallery
  preserves all attachment identities, their order and the independent draft.

#### Scenario: The exact local preview is missing or oversized
- **WHEN** the cached bytes are unavailable or the attachment exceeds the preview limit
- **THEN** the viewer explains the condition while the original attachment remains
  available for ordinary send and removal according to its upload state.

### Requirement: Native explicit writes retain feature ownership
Android SHALL give send/stop and queue observation/editor/mutation operations
independent feature ownership through narrow context and typed storage ports.
Queued/command payloads SHALL retain their exact persisted identity, rich input,
explicit recovery and existing action eligibility. Retiring a session SHALL NOT
allow an old completion to release, replay or publish into a newer operation.

#### Scenario: A former write completes after re-pairing
- **WHEN** the same chat ID has an active write in the newer connection
- **THEN** former cleanup cannot remove its job, unlock another request or erase
  its independent draft, pending operation or selected queue editor.

#### Scenario: Saving a command's network failure fails
- **WHEN** local storage refuses that update
- **THEN** the exception remains recoverable command state, and explicit retry
  reserves the same payload/operation before network use without an uncaught job.

#### Scenario: A queue read completes after an edit
- **WHEN** an obsolete read outlives cancellation and a replacement is pending
- **THEN** it cannot overwrite the accepted rich edit or release the new read.

#### Scenario: Reading proves a queued operation was reconciled
- **WHEN** a validated source-scoped receipt matches the uncertain operation
- **THEN** Android settles only that saved operation without dispatch, retaining
  unrelated drafts, files and settings and existing explicit review behavior.
- **AND** a recoverable original in either a direct reply or a later read
  keeps the editor text available and does not acknowledge the replacement.
- **AND** the submitted correction remains isolated by pairing, chat and
  operation across navigation and restart. A recoverable correction is
  available for copying. Explicit dismissal discards only the editor and
  leaves an uncertain operation fenced until reconciliation.

#### Scenario: Another writer changes the waiting queue during preparation
- **WHEN** another client changes the observed native queue while Mobile
  waits for the writer or prepares a mutation
- **THEN** the server rechecks the expected revision inside the writer
  before replacing, moving, removing or claiming the row for immediate use.
  An observed mismatch rejects the operation without a native mutation.
- **AND** loss of an acknowledgement cannot authorize an automatic repeat.
  A recovery append needs an exact new row with matching attribution.

#### Scenario: An unchanged native queue returns metadata in a different order
- **WHEN** successive reads differ only in the order of keys in a native
  row's `responsesapiClientMetadata` map
- **THEN** the queue revision and claim comparisons remain stable for editing,
  moving, removing and sending the row.
- **AND** changes to values, row identity, input, attachments, order, paging
  or action authority remain subject to the original conflict checks.

#### Scenario: Restore a saved native message into the shared queue
- **WHEN** a queue-only chat has a recoverable claim with self-contained native
  input from the current source
- **THEN** the queue grants restoration on that exact row, and an explicit
  revision-checked restore preserves the original input and attachment parts
  using the claim's stable recovery identity without changing the current turn.
- **AND** Android offers the action only on an explicitly granted row and
  preserves the draft. An opaque saved payload stays recoverable. An unknown
  restore outcome remains fenced against repeat admission.

### Requirement: Durable command settlement

Command reservation SHALL reach private persistent storage before owner dispatch.
A failed reservation SHALL remain retryable without inventing delivery. Accepted
results and confirmed refusals SHALL NOT be acknowledged before persistence.
Storage retries SHALL retain the operation ID, payload binding and known outcome.

#### Scenario: Display a submitted message while the PC acknowledges it
- **WHEN** Android reserves an ordinary send, steer or queue submission
- **THEN** the conversation immediately displays its exact text and attachment
  names with a sending status. The submitted input is readable and the saved
  reservation remains the delivery authority.
- **AND** an ordinary submission expected to wait, based on the observed chat
  activity, current queue, or queue-only owner, appears immediately in the
  connected queue with an adding-to-queue status and a readable preview.
  The local row has no queue mutation actions before a source row exists.
  An idle ordinary submission with an empty queue, and explicit immediate
  delivery, appear in the conversation history.
- **AND** confirmed acceptance retains the preview until a matching visible
  history message or exact queue operation appears. A previous identical prompt
  does not replace the new outgoing message.
- **AND** accepted direct submissions display a short sent status while the
  canonical message is still unavailable. A fresh activity observation of
  the current running turn permits the root event read before the history
  metadata contains that turn. Canonical matching replaces the preview with
  the ordinary message and actionable attachment tiles. The preview remains
  available if that early reading window disappears before metadata arrives.
- **AND** the initial preview location is retained with the local reservation
  through navigation, recreation and recovery. A change in observed activity
  during submission does not move the pending preview. The actual accepted
  action determines its final location when the owner's state changes during
  dispatch.
- **AND** a definite refusal returns the editable draft, while an unresolved
  delivery retains the preview and existing receipt or explicit review actions.
  A local preview never authorizes cancellation, editing the in-flight request
  or submitting it again.

#### Scenario: Reservation cannot be saved
- **WHEN** the PC cannot save a new command reservation
- **THEN** no owner action occurs, and retrying that operation after storage recovery
  can perform the action once.

#### Scenario: Owner result cannot be saved
- **WHEN** the owner finishes but settlement persistence fails
- **THEN** retry saves the known outcome without redispatch; after a restart with
  only the unknown reservation, the operation cannot silently execute again.

### Requirement: Durable queue-receipt reconciliation
An exact source-scoped receipt MAY settle an unknown queue command. Reconciliation
SHALL persist its accepted result before reporting success and SHALL preserve
payload/device boundaries and any in-flight command. A storage failure SHALL
remain recoverable without replaying the queue mutation.

#### Scenario: Earlier recovery rows remain unresolved
- **WHEN** at least three eligible saved claims share a device/thread and the
  first two repeatedly return unknown or unchanged recoverable evidence
- **THEN** bounded reconciliation still reaches later claims and can persist their
  exact proven result, without weakening authority checks or replaying a mutation.

#### Scenario: Reconciliation cannot be saved
- **WHEN** persistence fails while applying an exact queue receipt
- **THEN** no accepted acknowledgement is exposed, and a retry persists that same
  result without invoking the owner again.

### Requirement: Indexed durable receipt retention
The BFF SHALL keep historical accepted, refused and unknown operation records
without a fixed lifetime operation-count stop. Cold records SHALL preserve exact
payload, device and source bindings, and SHALL be committed before hot records
are removed. Active and uncommitted settlements SHALL remain protected. A missing
or corrupt required archive SHALL fail closed and retain a same-operation retry.

#### Scenario: A journal reaches ten thousand operations
- **WHEN** a new independent command arrives after ten thousand saved results
- **THEN** it can execute once while old accepted results and unknown tombstones
  remain available after restart without owner replay.

#### Scenario: Archive migration or recovery fails
- **WHEN** archive storage or hot-snapshot publication fails, or a writer dies
- **THEN** durable prior records remain authoritative, no uncommitted result is
  acknowledged, and recovery preserves unknown outcomes without another dispatch.

### Requirement: Durable private queue claims
Uncommitted queue claims and receipts SHALL NOT leak into observation or another
successful save. The original native rich input SHALL remain available until
durable resolution. Only a proven pre-owner storage refusal MAY permit a fresh
explicit user intent; post-owner storage failure SHALL remain outcome-unknown
until source proof or the exact durable receipt resolves it.

#### Scenario: Claim reservation fails before native removal
- **WHEN** the PC cannot persist a claim before any owner mutation
- **THEN** the native queue item, attachments and settings remain unchanged, and
  Android clears only the known refused intent without automatically sending.

#### Scenario: Storage recovers after an uncertain delivery
- **WHEN** an exact source-scoped identity proves the original queued or delivered
- **THEN** both claim and command receipts settle durably without replaying it.

### Requirement: Durable attachment storage
Attachment allocation, completed metadata and retention changes SHALL be flushed
before acknowledgement. Failed writes SHALL NOT leak uncommitted state through
later unrelated commits. Proven history retention SHALL remain protected while
its save is retried. Cleanup SHALL persist a scoped deletion plan before unlinking,
preserve retained/pinned and untracked legacy bytes, and recover after restart.

#### Scenario: Attachment metadata cannot be saved before sending
- **WHEN** resolution or pin admission fails before any owner action
- **THEN** the BFF returns a durable known refusal and Android preserves the
  editable rich draft, allowing only a new explicit send after repair.

#### Scenario: Attachment metadata cannot be saved after the owner ran
- **WHEN** retention or confirmation fails after possible delivery or enqueue
- **THEN** the result remains unknown, its original bytes stay protected and the
  same saved operation cannot dispatch again.

#### Scenario: Cleanup is interrupted or old metadata is reopened
- **WHEN** deletion or finalization fails, or schema-one data is upgraded
- **THEN** a restart resumes only proven owned deletion plans, keeps IDs/bytes/pins,
  and a real older reader rejects the new index rather than forgetting protection.

### Requirement: Reserved upload growth and read-only capacity diagnostics
New upload growth SHALL preserve configurable disk headroom and account for
concurrent in-flight growth, without a total file/history quota. Capacity failure
SHALL retain the same transfer and original bytes for retry. The floor alone
SHALL NOT reject existing verified files or identical zero-growth retries.
Authenticated diagnostics SHALL expose bounded non-private counters, represent
unreadable storage as unavailable, and leave metadata and source sessions unchanged.

#### Scenario: Space or its measurement becomes unavailable during a file
- **WHEN** another chunk cannot be admitted after earlier bytes were saved
- **THEN** retry resumes the same ID and confirmed offset after repair, without
  duplicating bytes, discarding the draft or sending a message automatically.

#### Scenario: Two files compete for the remaining space
- **WHEN** parallel writes would consume reserved disk headroom together
- **THEN** only admitted growth proceeds, reservations release after failure,
  and unrelated reads and completed attachments remain usable.

#### Scenario: Capacity is inspected while the native source or archive is unavailable
- **WHEN** an authorized local operator requests storage status
- **THEN** read-only counters remain independent of native source access, SQLite
  waits cannot block BFF health, and missing/corrupt data never becomes empty data.

### Requirement: Supported composer catalog
The BFF SHALL expose actual supported model and plugin choices with explicit
capabilities; Android SHALL not represent unsupported actions as working controls.
New Android messages SHALL omit an explicit collaboration mode and inherit the
existing session's mode. Legacy pending requests SHALL retain their exact payload.

#### Scenario: Select a model
- **WHEN** the user chooses an advertised model and supported options
- **THEN** those choices are retained for that chat and validated at submission.
- **AND** changing models retains a supported reasoning effort, including Ultra,
  and only falls back when necessary, preferring the nearest supported lower
  level (including Persist to Ultra). Choosing the same model again keeps its
  reasoning effort. An unavailable saved pair leaves the draft intact and
  requires a supported choice before sending.

#### Scenario: Continue on the phone after changing settings on Desktop
- **WHEN** Desktop changes model or reasoning effort for an existing chat
- **THEN** the next composer observation follows the current owner, including
  behind an open queue editor. The saved row and its edited text stay separate.
- **AND** ordinary messages without a pending choice inherit the current pair at
  dispatch. A shared session does not write back a previously observed pair.
- **AND** a deliberate draft choice, including the first choice on a branch,
  survives refresh and restart until its matching submission or settings
  change is confirmed. A retry preserves the exact original request.
- **AND** an upgrade keeps an unmarked saved pair with unsent text or files.
  An unmarked pair without a draft cannot override a newer owner selection.
- **AND** clearing the last part of that legacy draft retires its pair
  before any further typing. A confirmed first message also retires its choice.

#### Scenario: Continue on Desktop after a mobile choice
- **WHEN** a user explicitly submits a different supported pair on Mobile
- **THEN** the session receives that pair. The next ordinary submission
  follows the session, including after another Desktop change or a restart.
  Losing the local commit requires reconciliation of the exact operation.
- **AND** a passive read or a delayed resume must preserve a newer owner
  notification. A confirmed metadata pair followed by a strictly newer
  complete pair can recover a missed notification in the same session.
- **AND** when owner settings are missing the display can use the latest
  matching active or completed turn from current history, even if it arrives
  later. It cannot combine another model's effort or send a display fallback.
  A waiting item displays its own settings when present and otherwise follows
  the chat independently of the unsent draft.

#### Scenario: Preserve speed when choosing a different model
- **WHEN** a draft model differs from the currently observed model and speed is
  known
- **THEN** the composer shows the compatible speed for the next submission. If
  the target model advertises no compatible accelerated tier, Ultra falls back
  to Fast when advertised and otherwise to Normal; Fast falls back to Normal.
- **AND** changing effort alone does not affect the speed. Changing speed
  retains the selected model and effort. A draft model change is local until
  submission; the confirmed chat speed and history remain evidence-based.
- **AND** at submission the server uses the current observed speed and target
  catalog, explicitly applying a fallback only for an incompatible advertised
  tier. Missing speed observations or missing tier catalogs do not authorize a
  guessed speed change.

#### Scenario: Keep the selected pair when a chat is created
- **WHEN** a first message is acknowledged or a message branch is accepted
- **THEN** Android retains the confirmed first request's model and effort or the
  source composer's pair at the branch tap in the destination pairing and chat.
- **AND** recovery uses the same saved choice and preserves any later selection
  made in the destination. A branch transfers no plugins, permissions or draft.
- **AND** owner observations alone follow later reads. Changing plugins or
  permissions does not pin an older observed model or effort.

#### Scenario: Distinguish unknown speed from Normal
- **WHEN** the current session omits its service tier on creation, resume or update
- **THEN** its speed is unknown. Only an explicit null or default tier confirms Normal.
- **AND** a speed change needs current model and effort, an observed tier
  unless explicitly unknown on the shared Desktop path, and matching
  readback afterwards. Opening a chat never writes speed.

#### Scenario: Choose speed through the existing menu on shared Windows Desktop
- **WHEN** a user explicitly chooses an available speed for the current model
  and effort, even if the chat tier is still unknown
- **THEN** the server rechecks the expected observation and calls the verified
  Desktop speed tool for the local thread. It neither sends a message nor
  interrupts the active turn. The selection applies to the next turn.
- **AND** a changed selection, unsupported tool or mismatched confirmation
  cannot produce success. An uncertain write is never silently repeated.
- **AND** a draft model or effort cannot change the Desktop selection through
  this command. The existing composer and picker layout stay unchanged.

#### Scenario: Read the current model and reasoning effort
- **WHEN** the expanded composer offers model settings in a new or existing chat
- **THEN** the shared settings control shows the model name above the selected
  reasoning effort when one is available. Both lines are centered in the
  space between the two action groups, and either line opens the same menu.
- **AND** a draft selection applies to the next submission. Choosing a model
  or effort alone creates no history entry and cannot relabel an existing reply.

#### Scenario: Refresh chat speed while reading
- **WHEN** a foreground chat with an available composer is eligible for a
  periodic refresh or the user opens status details
- **THEN** Android can read the current composer options without a settings
  write, explicit connection, handoff or message submission. A refresh
  preserves the draft and deliberate model and effort choices.
- **AND** only two different confirmed speeds can establish a transition.
  Initial loading, unknown tiers, equivalent aliases, explicit reconnection
  and a switch to or from queue-only ownership establish no transition.

#### Scenario: Read saved settings for a separate Desktop owner
- **WHEN** the authenticated composer reads a separately owned Desktop chat
  and native metadata provides its last persisted model or reasoning effort
- **THEN** Mobile shows the available values in the composer actions menu as
  the last saved settings of the chat
- **AND** neither value becomes an editable selection or overrides the
  settings inherited by a queued message
- **AND** absent or invalid observations leave the read-only section hidden.

#### Scenario: Upgrade with a saved Plan selection
- **WHEN** a user creates a new message after upgrading
- **THEN** the obsolete stored selection does not silently force a mode.

#### Scenario: Upgrade with an unresolved legacy request
- **WHEN** a pending request with an explicit mode is reviewed and retried
- **THEN** its operation ID and payload remain unchanged for durable deduplication.

### Requirement: Server-directed authenticated commands
Session commands SHALL require a valid mobile session and use the persistent session
server with bounded payloads and operation IDs. For an already-running Desktop
session they SHALL use its existing native peer coordinator without restarting
Desktop, requiring a special launch, or selecting a chat. They MUST NOT turn observation into
an implicit resume/start or permit an arbitrary native RPC passthrough.

#### Scenario: Lost acknowledgement
- **WHEN** a command may have reached its server but the response is lost
- **THEN** retrying the same operation cannot silently create a duplicate message.

#### Scenario: Session is loaded by another server
- **WHEN** the server refuses a session because another process holds its writer
- **THEN** the request returns an explicit unavailable result and preserves the draft.

#### Scenario: A Desktop peer becomes available
- **WHEN** a mobile command finds a current Desktop coordinator for the same chat
- **THEN** the Bridge routes supported writes through that coordinator.

#### Scenario: A native fallback session becomes idle
- **WHEN** the Bridge used its own native subscription because Desktop had no
  coordinator for the chat
- **THEN** it releases that subscription after fresh evidence of idle runtime,
  a complete empty native queue, no active goal and the completion Push
  verification window. Active turns and outstanding Bridge commands retain
  their original subscription.

#### Scenario: Open settings explicitly
- **WHEN** the user opens current session settings with sessionConnect support
- **THEN** an authenticated empty-body connect operation may load the session without starting a turn, while history and background refresh remain read-only.

### Requirement: Protected bounded attachments
Each bounded transfer request SHALL authenticate the paired device and use
device-scoped upload IDs. It SHALL NOT accept arbitrary PC paths. Android SHALL
stream files in bounded chunks without a total per-file or accumulated-history
upload quota. Only verified complete bytes SHALL become attachable. Sent and
uncertain attachments SHALL remain retained. Unsubmitted drafts and incomplete
transfers SHALL expire.

#### Scenario: Another file is being verified
- **WHEN** whole-file verification of one transfer is still running
- **THEN** independent upload, cancellation and use of an already verified attachment
  remain available; operations on the same transfer retain their order.

#### Scenario: File changes at the verification boundary
- **WHEN** the file path, identity, length or bytes change before final publication
- **THEN** verification cannot publish an attachment from the changed file, and a
  failed read releases its coordination without acknowledging completion.

#### Scenario: Large file and retained history
- **WHEN** a paired device uploads a file above 2 MiB after retaining 32 files
- **THEN** bounded chunks and exact-byte verification allow the new file to be
  attached and sent with the existing pairing and retained history.

#### Scenario: Interrupted or unauthorized transfer
- **WHEN** a chunk is retried or another device references the transfer
- **THEN** identical retries resume from the confirmed offset, conflicting
  bytes are rejected, unauthorized references reveal no file, and incomplete
  files cannot be attached.

#### Scenario: Unauthorized or oversized upload
- **WHEN** a transfer request lacks a valid session or exceeds the per-request
  chunk limit
- **THEN** it is rejected without exposing private files or changing a
  conversation. A large file can use additional bounded chunks.

### Requirement: Explicit pending question interaction
The BFF SHALL expose bounded questions actually awaiting user input on the existing
session. Android SHALL show a persistent entry point and native answer form. Submission
SHALL target the exact outstanding question and retain durable replay protection.

#### Scenario: Reply to a pending question
- **WHEN** a user selects an offered answer or enters supported free text and submits
- **THEN** the session server receives that question reply with durable replay protection and Android
  reflects its acknowledgement without creating an ordinary chat message.

#### Scenario: Type a growing answer with the keyboard open
- **WHEN** a focused free-text answer in the question form grows as the user types
  with the software keyboard open
- **THEN** Android scrolls the form as needed to keep the growing answer visible.
- **AND** longer answers continue to scroll inside the bounded editor without
  requiring the user to dismiss and reopen the keyboard.

#### Scenario: Question changes before submission
- **WHEN** a pending question has already been answered or replaced
- **THEN** submission cannot answer a different question and the client refreshes the
  current state while retaining an understandable outcome.

#### Scenario: The shared App Server is waiting for a blocking question
- **WHEN** the visible chat has an exact loaded active turn waiting for user
  input on the shared App Server
- **THEN** the phone can explicitly attach observation to that turn and refresh
  the form. A question GET never subscribes or changes session settings.
- **AND** the supported nonsecret single-question request shows the current
  native choices. A form with required choices disables free text and dictation.
- **AND** submission responds to the original native request and verifies the
  recorded answer for the same turn, call and question, including a verified
  answer written by App Server during a Code Mode tool call. A competing
  answer, interrupted connection or missing receipt does not trigger another
  dispatch.

#### Scenario: A managed turn keeps working after asking an async question
- **WHEN** later work moves a question to an older page inside the bounded
  contiguous read of the exact active App Server turn
- **THEN** the same unanswered question and its choices remain available for
  submission. A matching newer committed receipt settles it.
- **AND** the reply targets that exact active turn. If the turn ends or changes
  before delivery, the reply cannot start a new turn or steer the replacement.
  Replaying an accepted operation keeps the original receipt.

#### Scenario: Question observation follows a separate Desktop executor
- **WHEN** the bounded native history window contains an async question for the
  exact turn still active in the separate Desktop executor
- **THEN** Mobile shows the question and any matching committed reply. The page
  disables Mobile submission and indicates that answers go through Desktop.
  An incomplete history window is marked truncated. Display observations do
  not update the native pending-input baseline or invalidate an independent
  completion.
- **AND** an available older continuation within the discovery budget can
  supply the form. A matching reply in the newer window still settles it.
- **WHEN** questions cannot be read during an active turn owned by a separate
  Desktop executor
- **THEN** the question read reports a retryable compatibility limitation.
  Android keeps it inside question observation, retains any saved drafts and
  treats saved questions as read-only. Foreground polling continues without a
  conversation refresh warning or a manual retry.
- **WHEN** that exact Desktop chat reports idle with a terminal latest turn
- **THEN** the question read returns a complete empty page with answers disabled
  and does not cache that observation across a later active turn.
- **AND** that result also applies when the exact turn becomes terminal during
  the history read and the returned history window contains no question.

#### Scenario: A verified separate Desktop async question generates input Push
- **WHEN** the complete question window for the exact active Desktop turn
  contains a stored async question without a matching committed answer
- **THEN** the server can enqueue input Push using that exact question ID
  after a fresh read confirms the same source, chat, turn and unanswered
  question. The existing delivery deduplication and quiet-chat rules apply.
- **AND** terminal, incomplete and unverified observations do not generate
  this Push. A Desktop waiting flag alone does not identify a request.

#### Scenario: An observed shared App Server blocking question generates input Push
- **WHEN** the Bridge connection to the shared App Server receives a supported
  live blocking user-input request for a tracked active chat
- **THEN** the first observation can enqueue input Push after a fresh read
  verifies the same exact request and it is still pending at outbox admission.
- **AND** reconnecting to the same native item and question does not duplicate
  delivery. Quiet chats and source boundaries retain their existing rules.
- **AND** background reads never resume or acquire a chat. A waiting flag without
  the live request does not authorize an exact-question notification.

#### Scenario: A paired user answers a live shared App Server MCP confirmation
- **WHEN** explicit observation of the current approval turn receives an exact,
  supported MCP tool confirmation with a described empty form
- **THEN** Mobile offers one-time permission and refusal. Selection sends the
  corresponding native response to that request once under the answer journal.
- **AND** Mobile offers approval for the current session when the exact request
  advertises the session scope. Only that explicit choice sends the session
  decision to Codex, which owns its scope and lifetime.
- **AND** a stale or replaced request cannot receive the response. A native
  request closure alone leaves the result uncertain and cannot trigger a replay.
  Persistent grants and verification forms remain with Codex Desktop.

#### Scenario: Computer Use asks to open an application window
- **WHEN** the current shared approval turn supplies a described empty Computer
  Use confirmation with an application scope and omits the tool name, from
  `cua_repl` or `node_repl` with the exact `computer-use` connector identity
- **THEN** Mobile shows the source and requested application and offers one-time
  approval and refusal. The selected response targets the original request ID.
- **AND** the same live-request, response and replay rules apply.

#### Scenario: A paired user responds to a shared App Server file permission request
- **WHEN** the current approval turn supplies an exact native filesystem permission
  request whose complete read and write scope can be displayed on Mobile
- **THEN** Mobile shows all requested paths and offers a grant for this turn
  and refusal. The response sends the exact native scope or an empty scope to
  the original typed request ID.
- **AND** an ended turn, replaced request or changed source cannot accept a
  stale choice. A dispatch without a confirmed winning choice leaves an
  uncertain answer receipt and an exact retry does not send it again.

#### Scenario: A paired user responds to a shared App Server command approval
- **WHEN** the current shared approval request supplies the full command and
  working directory with native one-time approval and refusal decisions
- **THEN** the chat shows a command approval control and the complete action
- **AND** the response uses the exact pending request and sends `accept` for
  one-time approval, `decline` for refusal, or `cancel` for the separately
  labeled Cancel turn choice when decline is unavailable
- **AND** a verified approval wait without a supported request is visible as
  a read-only state. The wait status alone grants no answer authority.

#### Scenario: The shared server needs a human decision during automatic review
- **WHEN** the current turn asks for a managed human command checkpoint
- **THEN** the Bridge can receive the exact request through the shared
  App Server human approval capability
- **AND** Mobile displays its command and working directory with one-time
  approval and refusal.

#### Scenario: The current command needs a managed network grant
- **WHEN** the current shared approval request supplies an exact network
  host and protocol in place of its command details
- **THEN** Mobile shows the destination and the supported one-time choices
- **AND** the response applies to the exact pending network request.

#### Scenario: A question read fails independently
- **WHEN** the question read fails outside the separate-executor limitation
- **THEN** Android preserves the existing error handling and recovery for that
  failure.
- **AND** background input observation continues with the remaining chats
  after rechecking the same source. The failed read leaves that chat's last
  question baseline intact.

### Requirement: Honest command rejection
Confirmed server rejection SHALL be distinguishable from an unknown transport outcome.
The BFF MUST preserve uncertain operation records and MUST NOT silently redispatch them.

#### Scenario: Server rejects a command
- **WHEN** the server returns a confirmed error before accepting a message
- **THEN** Android receives an actionable rejection and retains the draft, rather
  than forcing repeated delivery-review confirmations for that known rejection.

#### Scenario: Another App Server holds the writer during shared message submission
- **WHEN** the shared App Server refuses initial `thread/resume` because the
  chat already has an active writer
- **THEN** ordinary send and queue submission return HTTP 422 `session_in_use`
  with recovery guidance, keep the draft, and issue no native message mutation
- **AND** the durable receipt settles an exact replay with the same refusal.

#### Scenario: The broker has no queue handler
- **WHEN** the current connection returns the exact closed broker
  `no-client-found` envelope for the matching queued request
- **THEN** the server returns the existing HTTP 422 `command_rejected` known
  refusal, preserving the draft without claiming that delivery occurred.
- **AND** recognition uses the complete raw envelope before selective projection;
  extra or duplicate fields, lookalikes, missing-method successes, owner errors
  and mismatched acknowledgements remain uncertain and cannot trigger replay.

#### Scenario: An old uncertain submission remains on the phone
- **WHEN** a server update repairs queue submission while Android retains an
  earlier uncertain intent
- **THEN** that intent keeps its explicit result-review requirement; ordinary
  reads or the upgrade do not clear it or resend its message automatically.

#### Scenario: A committed message receipt arrives after the phone lost its reply
- **WHEN** the phone retains the exact pending message and the same device and
  current source have a committed accepted receipt for the original chat and
  normalized request
- **THEN** a lookup during normal refresh can settle that exact local command
  while preserving newer draft content and unrelated attachments
- **AND** the lookup neither reserves nor submits a message
- **AND** a missing source binding, mismatched intent, uncommitted or uncertain
  receipt, lost connection, or changed local session keeps the pending state.

#### Scenario: Shutdown interrupts a send in an existing chat
- **WHEN** an initial send or its explicit retry returns HTTP 503 with
  `server_closing`
- **THEN** Android retains the exact request as uncertain. The visible chat
  checks the receipt without sending the message again. A refusal during
  shutdown does not establish whether an earlier attempt reached the queue.
- **AND** only a matching accepted receipt settles the command automatically.

#### Scenario: A saved send has no conclusive receipt after an update
- **WHEN** a send is no longer running, including a retryable send restored
  without its original error
- **THEN** the user can check the conversation and queue and explicitly
  unlock the draft. This releases only the displayed reservation and keeps
  text and attachments. Cancel leaves the reservation intact.
- **AND** review never submits or cancels remote work. A retryable send has a
  separate confirmation for resubmitting its original request. An uncertain
  send cannot be retried.

#### Scenario: A retry control survives after the receipt settles its send
- **WHEN** a displayed retry action runs after its displayed command has settled
- **THEN** Android keeps the current draft and sends no new message.

#### Scenario: Queue protocol proof disappears before dispatch
- **WHEN** the owner remains current but its admitted queue protocol is missing
  or changes before the first request header
- **THEN** the server returns known HTTP 422 `command_rejected` without queue
  dispatch; genuine owner, source or authorization loss retains its own fence.

### Requirement: Explicit project chat creation
The BFF SHALL create a new empty chat only after an authenticated explicit action
with a durable operation ID and either a current server-known project or an
explicit projectless request. Android SHALL offer this action inside project
folders, the No project folder and an existing chat's menu. The phone MUST NOT
supply paths. The BFF MUST refuse unknown source membership before creation.

#### Scenario: Start a separate task
- **WHEN** the user creates a chat from a project folder or project chat menu
- **THEN** Android opens a new empty chat in that project and preserves the
  former chat's draft and attachments.
- **AND** trusted PC project roots determine its workspace.

#### Scenario: Start a task without a project
- **WHEN** the user creates a chat from No project or a confirmed projectless
  chat's menu
- **THEN** Android opens a distinct empty projectless chat and preserves the
  former chat's draft and attachments.
- **AND** native defaults determine its workspace without inheriting the source
  chat's project or directory.
- **AND** fresh catalog reads and process recreation retain its explicit
  projectless membership without inferring membership from its directory.

#### Scenario: Invalid or changed creation context
- **WHEN** a request names both a project and projectless mode, neither mode,
  an unknown project, or a source chat whose fresh membership differs
- **THEN** the BFF refuses creation before starting a native chat.
- **AND** Android clears the pending operation when a specific project check
  confirms this refusal. The next explicit creation gets a fresh operation ID
  even after dismissal or app recreation. An uncertain outcome keeps its ID.

#### Scenario: Lost creation acknowledgement
- **WHEN** a creation request is retried after a lost response or app recreation
- **THEN** Android reuses the saved operation ID and the BFF returns its receipt
  without dispatching another start. An unknown native outcome remains uncertain.

#### Scenario: Selection changes during creation
- **WHEN** the user selects another chat before creation returns
- **THEN** Android offers the new chat for explicit opening. Returning to the
  originating chat before the response still requires explicit opening.

### Requirement: Durable Desktop project membership
The PC server SHALL retain an account-scoped project synchronization intent before
acknowledging an explicitly created chat. It SHALL resolve Desktop identity only
from the exact local profile migration map or an equal explicit project ID.
The ordinary Desktop application SHALL perform its own membership mutation.
The server MUST NOT overwrite Desktop's profile file or start a dummy model turn.

#### Scenario: First real message materializes an empty chat
- **WHEN** a native empty chat is ineligible for the Desktop sidebar
- **THEN** its durable project intent remains pending without sending a message.
  The first real turn enables recovery through the audited Desktop project operation.

#### Scenario: Desktop catalog has a chat whose sidebar state is unmaterialized
- **WHEN** the project operation returns its exact pre-mutation sidebar refusal
  for a Mobile creation with a real first turn and the intended native project
- **THEN** fresh affirmative active-catalog evidence admits one persisted
  availability notification through Desktop's existing state observer
- **AND** the next ordinary project attempt retains its own fresh invocation ID
- **AND** an archived or unknown native state prevents an availability announcement
- **AND** a later external archive is reconciled through the ordered archive-state
  observer after native readback
- **AND** a restart or uncertain project operation preserves the notification and
  project-dispatch fences.
- **AND** pending archive readback continues after project removal while retaining
  its source and recorded Desktop owner checks.

#### Scenario: Desktop is closed or the server restarts
- **WHEN** the ordinary Desktop endpoint is unavailable or the PC server restarts
- **THEN** the exact native chat and project intent survive for later synchronization
  without another creation request or new pairing.

#### Scenario: User moves the chat before synchronization
- **WHEN** Desktop has an explicit membership or projectless decision, or native
  project membership changes
- **THEN** pending synchronization preserves that newer decision.

#### Scenario: Desktop acknowledgement is lost
- **WHEN** the Desktop project operation was dispatched but cannot be confirmed
- **THEN** later checks and server restarts allow readback only and never replay
  the uncertain operation automatically.

#### Scenario: Current Desktop confirms membership outside legacy profile assignments
- **WHEN** a bounded current Desktop catalog read confirms the exact local chat and intended project
- **THEN** recovery can retire its dispatched intent after fresh source, native-project and Desktop owner checks
- **AND** absent or ambiguous readback retains the uncertain reservation without replaying its move.

#### Scenario: Desktop has not discovered the new chat yet
- **WHEN** Desktop explicitly refuses the exact requested local chat lookup before mutation
- **THEN** synchronization retains its prepared intent for another fresh attempt
- **AND** every admitted retry uses a new Desktop invocation ID, including after restart,
  while retaining the original creation operation and persisting the dispatch fence before writing
- **AND** other errors or ambiguous replies retain the uncertain-outcome fence.

#### Scenario: Desktop stores its current renderer owner separately
- **WHEN** Desktop provides a renderer content owner and its owner-qualified document identity
- **THEN** synchronization validates their hash and native account before retaining that owner
- **AND** inconsistent identities or an owner change prevent the project write.

#### Scenario: Desktop project identity is not yet known
- **WHEN** projects share a name or folder, or Desktop membership migration is incomplete
- **THEN** the server retains native project identity and waits for an unambiguous
  explicit mapping. Names and working directories cannot select a destination.

### Requirement: Native server follow-up queue
New messages SHALL use the native queue and coordinator. The `messageQueue`
capability SHALL cover native queue reads and mutations. The API SHALL reject
standalone pause and resume and omit pause fields in replies. Actions SHALL use
native IDs, bounded reads and durable receipts. Pending-state admission SHALL
reread current state and disclose its non-atomic cross-client revision check.
Unknown delivery MUST NOT replay. Saved PC rows require explicit recovery.

#### Scenario: Desktop pending messages after profile migration
- **WHEN** Desktop stores pending follow-ups in SQLite
- **THEN** the server reads that profile's current pending rows independently
  of project data. An invalid queue snapshot cannot become a stale empty
  queue from an older JSON file.

#### Scenario: Stop with queued follow-ups
- **WHEN** the user stops the turn from Mobile while follow-ups remain
- **THEN** the native turn is interrupted and the native queue remains authoritative;
  the client does not invent an unsupported server pause action.

#### Scenario: Continue the interrupted turn from the empty composer
- **WHEN** fresh activity identifies the latest turn as interrupted and the
  current idle owner supports continuing it
- **THEN** Android shows an accessible Continue action in the empty composer.
  Drafted text, attachments and open editors retain their ordinary actions.
- **AND** one explicit click requests an empty next turn in the same chat with
  its current settings and preserves the previous message, partial history and
  queue.

#### Scenario: The stopped turn changes or dispatch becomes uncertain
- **WHEN** the final pre-dispatch observation sees a newer turn, an owner
  without idle authority, or a request waiting for a response
- **THEN** the Bridge refuses the stale continuation.
- **AND** a repeated request for an accepted or uncertain operation returns its
  existing receipt. Android refreshes status and keeps duplicate dispatch locked.

#### Scenario: Send two follow-ups during work
- **WHEN** the user submits two messages while the session is working
- **THEN** both remain queued in order without being injected into the active turn.

#### Scenario: Review the queue above the composer
- **WHEN** Android shows queued messages or saved rows requiring recovery
- **THEN** waiting previews stay bounded with reachable details and actions.
  Waiting, sending, failed, stale and saved recovery states remain distinguishable.

#### Scenario: Read the queue of an archived chat
- **WHEN** the native queue read fails and the current account's catalogs
  confirm that the exact chat is archived and absent from the visible catalog
- **THEN** the queue display returns an empty native queue with any saved rows
  read-only, and its revision cannot authorize a mutation
- **AND** the saved-row status describes preservation without offering an
  action unavailable in that read-only view
- **AND** delivery verification still requires the strict native queue read
- **AND** an unverified archive state preserves the native read failure, and a
  successful queue read after reopening replaces the archive display revision.

#### Scenario: The ordinary Desktop is already running
- **WHEN** either native client adds or removes a waiting message in its active session
- **THEN** the other client observes the original queue identity and content without a Desktop restart or window navigation.

#### Scenario: The local Desktop runs a separate app server
- **WHEN** the shared native app server reports the chat as unloaded and the
  local Desktop app tool confirms its exact latest turn and runtime
- **THEN** an ordinary queued submission with inherited settings uses the shared
  native queue with its original operation identity and the existing journal
- **AND** the Bridge does not resume the chat or update settings on either executor
- **AND** immediate actions requiring the live owner are refused before dispatch
  and explicit settings overrides leave the draft available for correction.

#### Scenario: Mobile sends after Desktop releases the same chat
- **WHEN** the user submits an ordinary message from Mobile and the local
  Desktop app tool confirms the exact terminal turn of the unloaded chat
- **THEN** the Bridge checks for an empty native and Desktop queue and no active
  goal, resumes the original thread ID and starts one turn on that session
  with the original operation ID
- **AND** it rechecks the terminal turn, native queue and goal after acquiring
  the writer and excludes competing local mutations during handoff. A definite
  foreign writer conflict or unfinished work refuses the send before input
  dispatch and preserves the Mobile draft
- **AND** an unknown resume or send outcome never triggers a second dispatch
  or a fallback to the Desktop queue.

#### Scenario: Mobile requests control before composing a new turn
- **WHEN** the selected ordinary chat has a fresh, exact terminal turn and its
  Desktop writer is idle
- **THEN** the composer can offer an explicit handoff action while the existing
  Desktop model, reasoning effort and queue controls retain their authority.
- **WHEN** the user requests handoff and both executions still identify the
  same idle or released terminal context, with empty queues and no active goal
- **THEN** the Bridge attempts to resume the original chat through the native
  writer arbitration. It does not start a turn, alter settings or enqueue input.
- **AND** Mobile enables managed composer and queue controls after ownership is
  confirmed. If Desktop still holds the writer, Mobile explains the refusal
  and retains the draft and the existing queue controls.
- **AND** stale, active or unidentified ownership cannot authorize a handoff.
  A read may refresh the visible idle composer after release without acquiring
  ownership in the background.

#### Scenario: The separate Desktop writer is idle
- **WHEN** an ordinary queue append is accepted while its Desktop writer is idle
- **THEN** a qualified Desktop app server may discover and consume the native
  queue entry through its own cross-process queue watcher
- **AND** native watcher admission is scoped to a verified Windows package and
  performs no protocol activation
- **AND** the Windows Bridge uses its verified local protocol association for a
  qualified package that uses the explicit wake path after queue acknowledgement
- **AND** explicit wake contains only the thread identity, while the queue
  retains the original operation identity and order
- **AND** an unavailable idle wake path refuses before enqueue, and a failed
  wake after acceptance never replays the queue write.

#### Scenario: The shared queue acknowledgement cannot be confirmed
- **WHEN** native queue admission returns an unknown outcome
- **THEN** a complete read from the captured source can confirm acceptance
  through one exact native client ID, original input and client metadata
- **AND** the confirmed item follows ordinary Desktop wake and journal handling
- **AND** missing, different or incomplete evidence leaves the original outcome
  unknown, and neither path repeats the enqueue command.

#### Scenario: Desktop coordinates the chat without the follower channel
- **WHEN** composer capabilities report `queueOnly`
- **THEN** Android keeps ordinary queue submission and retained drafts available
  as allowed by the server. The normal editor has no persistent queue-only
  notice. The composer actions menu explains that Desktop owns immediate commands
  and session settings.
- **AND** when sending is unavailable with a draft ready, Android explains the
  restriction and offers a read-only refresh.
- **AND** pending-only Desktop rows with `canMutate: false` stay visible for
  review. Their menu opens the full preview and explains where to manage them.

#### Scenario: Prioritize a waiting native row
- **WHEN** the current complete queue contains a movable native row behind
  another movable native row and the user selects Move to front
- **THEN** Android submits the ordinary revision-checked move at index zero,
  keeping the message and operation identities and the running turn intact
- **AND** Android disables the move while the queue is stale or has an unsettled
  mutation, regardless of the composer mode. A move cannot cross a pending-only
  Desktop row or become a steer.

#### Scenario: Desktop mirrors a native queue row
- **WHEN** a Desktop pending row's nonempty ID exactly matches a native queue
  row's client message ID
- **THEN** the queue displays the native row in native order and counts it once
  toward the shared capacity. Pending rows with other IDs still count separately,
  even if their text matches. The twenty-message limit still applies to additions.

#### Scenario: Current Desktop uses queue method version 3
- **WHEN** the current admitted owner publishes status stream 13
- **THEN** queued-state writes use Desktop method version 3 with the existing
  queue payload and owner/generation guards before any mutation is dispatched.
- **AND** the audited stream 11 owner retains method version 1. An unsupported
  observation or an ambiguous response never authorizes version probing,
  another writer or a replayed queue submission.

#### Scenario: One waiting message is sent now
- **WHEN** a current native queue row grants immediate delivery and the user
  selects Send now
- **THEN** the operation targets the original native item, preserves neighboring
  entries and reflects the source acknowledgement without duplicate delivery.
- **AND** a stale composer mode cannot hide authority granted by the current
  queue row. The server continues to validate the owner and item.
- **AND** Android uses the existing revision-checked `send_now` request and
  queue response. It labels the action Send now when idle, Steer instead when
  working, and Retry for an eligible failed row.

#### Scenario: A connected direct native owner is idle
- **WHEN** Send now targets an exact waiting row on an already-connected idle
  direct native owner
- **THEN** the server durably retains the original row and confirms exact-row
  removal before sending the original input with its client message ID.
- **AND** when the latest observation still reports idle, the server uses
  `turn/start` and requires a native turn acknowledgement. Other queue rows
  keep their relative order.
- **AND** an observed phase change after removal preserves the original for
  explicit recovery. An ambiguous response keeps the existing delivery fence.

#### Scenario: The exact queued row changes before removal
- **WHEN** the selected row changes after the server saves the original and
  before it authorizes removal
- **THEN** the server returns `409 queue_conflict` and releases the unused
  reservation. The current queue row remains available.

#### Scenario: Send now targets a known active direct native turn
- **WHEN** Send now captures the exact active turn and durably claims the
  original waiting row on its direct native owner
- **THEN** the server steers the original input with that turn's
  `expectedTurnId` only while the same direct owner and turn remain current.
- **AND** if the captured turn ends or is replaced after the claim, the original
  remains saved for explicit recovery.

#### Scenario: A separate Desktop owner lacks a command channel
- **WHEN** a shared queue row belongs to a separate Desktop owner without a
  verified owner command channel
- **THEN** the row does not grant `canSendNow` and an immediate request is
  refused before claiming or starting the original row.

#### Scenario: Rich pending message is sent now
- **WHEN** the user sends a supported queued image or file immediately
- **THEN** the original context is preserved through a durable claim; unsupported opaque context is refused before removal.

#### Scenario: Lost queue response or restart
- **WHEN** an enqueue or edit acknowledgement is lost and the same operation retries
- **THEN** one mutation is retained and unknown dispatches are not sent again.

#### Scenario: The exact receipt cannot be saved on the phone
- **WHEN** a queue refresh returns the matching receipt for an uncertain
  operation and the phone cannot persist its settlement
- **THEN** the phone keeps that operation fenced and can retry saving the
  settlement on the next refresh without issuing another mutation.
- **AND** the selected chat, independent draft and attachments remain intact.

#### Scenario: Concurrent queue edit
- **WHEN** an edit refers to an obsolete queue revision
- **THEN** it is rejected without replacing a newer queue.

#### Scenario: The queue changes around an open editor
- **WHEN** a fresh queue read changes the revision while another row leaves
  or send-now availability changes
- **THEN** Android updates the editor revision with the same snapshot only
  if the selected waiting row remains editable with the same ID, creation
  time, original message, attachments and attachment previews.
- **AND** a queue-wide revision alone does not invalidate dictation for the
  same editor. A change to its original message invalidates a late transcript.
- **AND** it retains the entered text, editor identity and independent draft.
  Saving targets that item by ID with the current revision. A changed,
  missing or read-only item keeps the edited text but blocks saving.
- **AND** after a confirmed `409 queue_conflict` the app refreshes the queue
  and requires a new tap to save an unchanged row. It never updates a pending
  request or repeats an edit on its own.
- **AND** a refresh during a pending write can observe a newer revision.
  A later refusal releases only that write. An observed removal or replacement
  prevents the old editor from targeting a reappearing row.

#### Scenario: Queue previews are shortened while all rows remain visible
- **WHEN** the complete sequence of queue IDs fits within the row limit and
  message previews need shortening to fit the response budget
- **THEN** the server returns the complete order with the applicable row actions.
- **AND** Mobile can move rows within the verified order. An incomplete native
  queue or a recovery preview keeps its existing reorder restriction.

#### Scenario: A selected row is consumed during a queue change
- **WHEN** the PC server returns `409 queue_item_unavailable` for the requested
  queue mutation
- **THEN** Android retires that refused operation, refreshes the queue and uses
  the new revision for actions on remaining rows. The independent draft stays
  available and the refused operation is never replayed.
- **AND** an exact native refusal of a reorder whose set of waiting items
  changed returns `409 queue_conflict` and follows the same refresh behavior.

#### Scenario: A queued edit is refused after its original was claimed
- **WHEN** the PC server returns `409 queue_edit_unavailable` for the requested
  edit and exposes the original as a saved queue row
- **THEN** Android retires only the refused operation, refreshes the queue and
  shows the saved original. The entered edit and independent draft remain
  available. The refused edit is never replayed.

#### Scenario: A PC queue write is awaiting acknowledgement
- **WHEN** another write for the same thread reaches the PC server while the
  first write is pending, including from a different paired device
- **THEN** the second write waits and uses a fresh pending-state read when
  needed. Distinct additions are retained, and read-only queue views stay
  independent of the write lane.

#### Scenario: Native queue support is unavailable
- **WHEN** the paired source cannot provide the native queue
- **THEN** Android reports the limitation and preserves the draft. Immediate
  delivery requires an explicit user action. Saved recovery rows stay separate.

#### Scenario: Android cannot persist a queue edit
- **WHEN** private storage refuses admission of a queue edit
- **THEN** Android keeps the editor text and independent draft and sends no
  mutation. The storage capacity check and write run off the UI thread.

#### Scenario: Idle message is delivered immediately
- **WHEN** a requested queued submission finds an idle session and empty native queue
- **THEN** the client reports Sending and then accepted send, with no artificial waiting row; an uncertain send never falls back to enqueue.

### Requirement: Connected queue and readable attachment previews
Android SHALL show waiting rows in one connected container joined to the editor,
as the owner's explicit exception to the original floating pills. The preview
SHALL format authored text and show safe attachment names without exposing
proven Desktop transport wrappers. The native source payload SHALL remain
unchanged. Image context SHALL retain both renderable display bytes and its
model path, with bounded admission and durable claim storage.

#### Scenario: Review an image-bearing waiting message
- **WHEN** the user opens a message queued with images from Mobile or Desktop
- **THEN** the preview shows authored text and attachment names. The action menu
  remains reachable without scrolling through the transport wrapper.

#### Scenario: Native normalizes a Mobile upload in the shared queue
- **WHEN** a separate Desktop owner receives a queued Mobile message with an
  uploaded image and file, and native converts the image to inline bytes
- **THEN** the queue and resulting history show the uploaded names and authored
  text. Editing the waiting text keeps both attachments and the original queue
  identity. Downloading uses the existing exact history attachment boundary.

#### Scenario: Deliver a Mobile image through the ordinary Desktop
- **WHEN** Mobile uploads an image or file and explicitly sends the queued message now
- **THEN** the native host retains renderable bytes for images and the model
  receives the attachments without restarting Desktop or switching its selected
  chat.

The [historical Desktop check](../../../docs/reference/connected-queue-20261030.md#verification-evidence)
records the ordinary peer's retained bytes and model delivery on 2026-10-30.

#### Scenario: Unproven wrapper-like content
- **WHEN** user-authored text resembles a transport wrapper without matching native
  attachment evidence and approved managed paths
- **THEN** presentation preserves that text and does not authorize a file read.

#### Scenario: Rich queue exceeds its bound
- **WHEN** admitting the complete image context would exceed the private queue budget
- **THEN** the server refuses the entire operation before changing the queue.

#### Scenario: A local image expands during native queue preparation
- **WHEN** a queued upload is prepared as native inline image input
- **THEN** the server checks the prepared input and complete row against a fresh
  native queue snapshot before appending
- **AND** a fitting submission dispatches that same prepared input, while a
  corrupt image or an over-budget append leaves the draft and uploads available
- **AND** only the exact prepared input can confirm an unknown append on readback.

#### Scenario: Desktop consumed a plain-text append before acknowledgement
- **WHEN** acknowledgement of a new plain-text shared queue append without
  plugins or attachments is lost and the complete native queue no longer
  contains its client ID for that particular append attempt
- **THEN** one completed native user item with that ID and exact prepared
  input in a bounded recent history read confirms acceptance
- **AND** a bare operation UUID, ambiguous identity or stale history keeps
  the receipt uncertain
- **AND** the queue and journal present the original API operation UUID
- **AND** the confirmation appends nothing and requests no Desktop wake.

#### Scenario: A text edit would make a rich native queue unreadable
- **WHEN** the complete native queue would exceed its read budget after replacing
  the selected row's input with its edited text and preserved attachments
- **THEN** the server returns `409 queue_full` before issuing the native update.

#### Scenario: An independent Desktop write makes its native queue too large
- **WHEN** the native queue of a separately owned Desktop chat exceeds the
  complete snapshot budget, its reply fits within the hard transport ceiling,
  and a bounded head page is readable
- **THEN** Mobile can review the observed native prefix as an incomplete,
  read-only queue page, with actions returning after a complete refresh fits
- **AND** a preview revision cannot authorize writes or settle delivery,
  even when the native offset scan reaches the end of the queue.
  The current revision, row identities, text and attachment previews stay readable.

### Requirement: Current questions and local dismissal
Only provably pending questions in the current active turn SHALL be offered.
Skip SHALL persist the exact local dismissal; Close SHALL only hide the modal.
Question dictation SHALL edit that answer without changing the main draft or sending.

#### Scenario: A message resembles a question reply
- **WHEN** the current turn contains a question reply envelope
- **THEN** the same bounded parser used by history verifies the envelope and
  matches the reply to the exact question ID before marking it answered
- **AND** a malformed envelope remains ordinary text and leaves the question pending.

#### Scenario: Skip and reopen
- **WHEN** the user skips a question and the app refreshes or restarts
- **THEN** the same question does not reappear for that local account and chat.

#### Scenario: Dictate an answer
- **WHEN** recognition completes for an open question
- **THEN** the text remains editable in that exact answer until explicit submission.

### Requirement: Protected bounded transcription
The BFF SHALL expose only an authenticated fixed-format transcription operation.
Audio bytes, duration, concurrency, response size and retention SHALL be bounded.
PC account credentials SHALL remain on the PC. Observation and transcription SHALL
not start a conversation turn, and audio SHALL not be retained in diagnostic files.

#### Scenario: Oversized or malformed recording
- **WHEN** a recording exceeds the fixed format/size/duration limits or authentication fails
- **THEN** it is rejected before calling the transcription provider.

#### Scenario: Same recording retries
- **WHEN** a device retries the same operation and audio during the retention window
- **THEN** the BFF coalesces an in-flight operation or returns its retained transcript;
  a different payload with the same ID is rejected.

### Requirement: Consistent offline private-state snapshots
Private BFF snapshots SHALL exclude concurrent state owners and preserve the
matching JSON, indexed receipt archives, claim originals and attachment bytes.
Snapshotting SHALL NOT initialize/migrate source state, acquire native session
ownership, reclaim an unverified lock, expose private manifest contents or delete
unknown legacy files. Only fully verified/flushed snapshots SHALL be published.
Restoration SHALL preserve the original absolute attachment namespace.

#### Scenario: A private state owner or changed source prevents a safe snapshot
- **WHEN** a BFF/snapshot lock exists, ownership changes, or source bytes change
- **THEN** no complete snapshot is acknowledged, source bytes remain intact, and
  another process's lock is never removed.

#### Scenario: A stopped BFF is restored from its complete snapshot
- **WHEN** verified files and archives are restored together at the original path
- **THEN** permanent pairing, unknown operation/branch no-replay, private claim
  originals and pinned file bytes remain unchanged without source commands.

#### Scenario: Copying or private archive/reference verification fails
- **WHEN** storage growth fails or required metadata/archive/completed bytes are
  missing, corrupt, changed or outside the selected state
- **THEN** no final snapshot is published, failed attempts remain inspectable and
  terminal output contains no credentials, payloads or manifest hashes.

### Requirement: Source-aware attachment reconciliation
Maintenance SHALL preserve unknown, claimed, queued, active and history-referenced
attachments. Exact committed device/operation/payload refusal MAY release only its
unchanged pin. Confirmed queue disappearance SHALL require complete stable history
evidence; delivery or observed file paths SHALL retain bytes before pin release.
Maintenance SHALL be bounded, coalesced and private; source reads SHALL NOT start
or resume native sessions or override unverified delivery.

#### Scenario: Confirmed queue work disappears while idle
- **WHEN** its native queue row is gone
- **THEN** verified delivery retains the file, full stable absence permits expiry,
  and incomplete/unavailable source evidence retains protection.

#### Scenario: A durable refusal races recovery or metadata failure
- **WHEN** exact refusal proof arrives after a newer pin or cannot be saved
- **THEN** the newer/persisted reservation remains protected without replaying a
  command, and repair can retry only the metadata change.

#### Scenario: Another native message references a file under a different client ID
- **WHEN** history proof observes its exact managed path
- **THEN** the file remains retained even if the inspected client ID is absent,
  and observation batching cannot drop later paths.

### Requirement: Focused voice and media UI contracts
Native voice controls, permission handlers, message attachments, image-view rows
and file previews SHALL accept focused display/owner state and action contracts,
without the controller, credentials, private store or API. Deferred callbacks
SHALL consult current public owner coordinates instead of a stale composition.
Existing action eligibility, exact draft targets, source item IDs, lazy reads,
body bounds, temporary export grants and recovery SHALL remain unchanged.

#### Scenario: Ownership changes before the old voice UI is disposed
- **WHEN** a different connection owns recording before recomposition
- **THEN** the old UI does not cancel that recording; current-owner disposal and
  explicit finish/send/retry retain their existing behavior.

#### Scenario: A file preview is composed through a narrow contract
- **WHEN** its selected descriptor and bytes are available
- **THEN** exact text/image preview and explicit retry/close remain available,
  without loading hidden history or issuing a command.

### Requirement: Focused editor UI contracts
Composer, queued-message editing, goals and questions SHALL render focused state
and dispatch through feature action interfaces. Their projections SHALL retain
source eligibility, original queued settings, independent drafts, active voice
locks and explicit failure/review recovery. Thin compatibility entry points MAY
delegate old source signatures to those same projections without new policy.

#### Scenario: An edit exceeds the local draft limit
- **WHEN** a message, first message or queue edit exceeds 16,000 UTF-16 code
  units or contains an incomplete surrogate pair
- **THEN** the full edit remains available in the active field with a warning
  that leaving loses the unsaved changes and an explicit copy action
- **AND** no shortened text replaces the previous saved draft or queue item
- **AND** the invalid edit cannot create a chat, start a message, enter the
  queue or update an item. Correcting it restores the ordinary action checks.

#### Scenario: The shared editor changes intent
- **WHEN** a queued message or goal uses the editor while a main draft exists
- **THEN** text/settings remain in their original contexts, cancellation restores
  the main draft, and explicit goal commands do not enter the message queue.
- **AND** Plus → Goal preloads the current message text in the goal editor.
  Edit goal preloads the saved objective and offers an explicit Cancel action
  that restores the message draft without changing the saved goal.

#### Scenario: An App Server thread has goal tools disabled
- **WHEN** the installed App Server supports goals but the selected thread
  has goal tools disabled
- **THEN** Mobile shows the thread-specific reason and the Bridge refuses
  creation, edits that activate the goal, and resume before the native goal
  write. A saved goal remains visible with supported pause and remove actions.
- **AND** successful activation on an eligible thread delegates automatic
  continuation and completion to the native runtime. The goal status and the
  current turn are independent observations.

#### Scenario: A question is answered through its UI port
- **WHEN** the current answer is submitted
- **THEN** its exact question/turn/operation payload and acknowledgement recovery
  remain separate from the main message draft and ordinary send.

#### Scenario: A question or goal becomes writable before the composer refreshes
- **WHEN** a current question page grants an exact answer, or a current goal
  page grants a goal action, while the composer still reports `queueOnly`
- **THEN** the applicable controls use that page, including question dictation
  and revision-checked goal editing. A stale or read-only page grants no write.
- **AND** a newly observed composer ownership change retires the earlier
  focused reads. Their in-flight responses cannot grant actions after it.

### Requirement: Edit a sent message at the beginning of a turn

Mobile SHALL offer editing for a source-verified initiating user message in an
eligible idle chat. Steering input within the same turn SHALL remain ineligible.
The source SHALL verify the selected prompt, current owner and exact history
boundary again before any rollback. The confirmation SHALL explain that the
selected turn reruns, identify how many later turns will be removed and state
that changes to local files remain.

#### Scenario: Edit an earlier answered prompt

- **WHEN** the user confirms an edit at a supported shared App Server turn boundary
- **THEN** the preceding turns remain in the same chat and the corrected input
  starts one new turn with supported attachments preserved.
- **AND** the app reloads the history affected by the confirmed rollback.

#### Scenario: Preview an unloaded chat

- **WHEN** an eligible chat is unloaded
- **THEN** the app can preview the edit without resuming the chat or changing
  its general activity phase.
- **AND** the confirmed edit may resume the chat through native writer admission
  before attempting any rollback.

#### Scenario: The thread changes or a native acknowledgement is lost

- **WHEN** the target, owner, queue, goal or confirmed history changes before dispatch
- **THEN** the operation refuses the stale edit and retains the correction.
- **WHEN** rollback or replacement may have been accepted without an acknowledgement
- **THEN** the operation retains its durable outcome and the correction stays available
  for review. The app SHALL never automatically send either step again.

#### Scenario: The edit rolls back but the corrected turn is refused

- **WHEN** App Server confirms the rollback and the replacement cannot be sent
- **THEN** the app reports the partial result, refreshes the history and preserves
  the correction for explicit recovery without changing the existing main draft.
