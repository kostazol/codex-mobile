# native-chat Specification

## Purpose
Provide a familiar native conversation with persistent appearance, editable
dictation and explicit file selection while preserving private state on upgrade.

## Requirements

### Requirement: Compact mixed activity in conversation history

Android SHALL summarize long uninterrupted sequences of ordinary work and
agent progress in one expandable line. This presentation SHALL preserve
message order, individual actions, agent links and compaction markers.

#### Scenario: Several actions interleave with repeated agent updates
- **WHEN** edits, commands and agent updates appear between two messages
- **THEN** the collapsed summary fits one line and expands in place to the original rows
- **AND** a subsequent live browser action retains its current label.

#### Scenario: Work reaches a visible boundary
- **WHEN** the next item is a message, a standalone failure or a context compaction
- **THEN** the summary stops before that item and keeps the existing final-answer fold boundary.

### Requirement: Current history and activity contract
The paired Android app and PC server SHALL use one history projection. Turns and
root event reads SHALL use `view=desktop`. The activity poll SHALL use
`view=compact`. Group reads SHALL request only the selected group and its cursor.
Every returned turn SHALL include its grouped root outline. The `activity`
capability SHALL cover compact status, verified progress and verified direct
subagent participants. Compact activity SHALL omit raw tool rows.

#### Scenario: A retired history or activity view is requested
- **WHEN** an authorized turns, root events or activity request omits its view or
  specifies another view
- **THEN** the server returns 400 before reading the source.

#### Scenario: A reply uses a retired projection
- **WHEN** a Desktop history reply lacks its grouped outline or a compact
  activity reply contains raw tool rows
- **THEN** Android rejects the reply and keeps the last valid reading state.

#### Scenario: Open saved history that predates grouped outlines
- **WHEN** Android opens a conversation whose saved history predates grouped
  outlines
- **THEN** its saved messages remain readable until a successful current
  history response replaces the snapshot. Network reads use the Desktop view.

### Requirement: Verified settings in Desktop history
The PC server SHALL attach optional `settings` to a turn only when a complete
local `turn_context` verifies both `model` and `effort` for that exact thread
and turn. It SHALL expose `serviceTier` only with independent evidence for
that turn. The original history and its disclosure boundaries take priority.

#### Scenario: Recover settings for a page of turns
- **WHEN** the active profile supplies a verified rollout for the thread
- **THEN** one bounded tail read can supply settings for up to ten unique
  turn IDs on the page. A cached observation requires the same source,
  thread, turn set and unchanged file identity.
- **AND** the server returns only the verified fields. Paths, instructions
  and other rollout content stay private.

#### Scenario: A sampling request supplies the missing reply speed
- **WHEN** a verified model and effort have no tier field in the rollout
- **THEN** a bounded read of the current profile's existing feedback log
  may supply the last matching requested tier for that thread, turn and model.
- **AND** an explicit or conflicting rollout field takes precedence. An
  unrecognized latest observation cannot restore an older request's tier.
  A missing log leaves the rest of history usable.

#### Scenario: Evidence is partial or conflicting
- **WHEN** a turn lacks a usable model or effort, or records disagree on either
- **THEN** the server omits that turn's settings. Missing or conflicting
  tier evidence alone leaves the verified pair intact and the speed unknown.
- **AND** unavailable evidence or insufficient response space leaves original
  messages and outlines intact. Later settings update the history revision
  without invalidating unchanged event windows or group references.

### Requirement: Show confirmed setting changes in the conversation
Android SHALL display changes as read-only dividers, preserving message
order, copy text, grouping and reading anchors. A divider SHALL describe the
observed values without assigning an actor, exact change time or routing cause.

#### Scenario: Compare adjacent turns
- **WHEN** two consecutive visible turns have different verified model,
  reasoning effort or recognized service tier values
- **THEN** one divider before the later turn shows the previous and new
  values for each changed setting. Distinct model IDs remain distinguishable
  even when their display names coincide.
- **AND** the first visible turn, a hidden intervening turn, a paging gap
  or missing evidence for a setting cannot establish a change in that setting.

#### Scenario: Observe a chat speed change between history reads
- **WHEN** two confirmed composer observations show different speeds for the
  same selected chat and current history supplies a matching latest turn
- **THEN** Android can show the change after that turn's observed message or
  at the end of its visible rows when the message is unavailable. The next
  turn boundary does not repeat the same observed destination speed.
- **AND** Android retains up to 32 such observations with that chat's local
  snapshot. Changes between reads may be missed. A change in chat speed
  alone establishes no service tier for the running turn.

### Requirement: Desktop conversation hierarchy
Completed Desktop history SHALL keep user inputs, interactive questions and
the final answer visible with a preceding-work disclosure. Consecutive
supported finished tools SHALL form nested groups where there is more than
one tool. Source order, partial counts and exact per-command detail and copy
actions SHALL be preserved. Subagent events SHALL show the source task label
when available and offer navigation only to a verified child session.

#### Scenario: Inspect a completed request
- **WHEN** the reader opens the preceding work and then a command group
- **THEN** commentary remains in source order, the command group's children
  appear below its header, and opening a command requests its exact read-only
  identity.

#### Scenario: Preserve completed history boundaries
- **WHEN** commentary, questions, images, child events or running, failed,
  unknown or unsupported tools interrupt consecutive completed tools
- **THEN** those events remain distinct from the tool group, and incomplete
  source counts remain marked partial.

#### Scenario: A subagent finishes after the final answer
- **WHEN** a completed turn contains an explicit final answer and a subsequent
  terminal subagent event for that turn
- **THEN** the subagent event appears inside the work disclosure above the
  final answer and retains its exact event identity and any verified child link.
  Other trailing events retain their original positions relative to the answer.

#### Scenario: Read a completed turn with follow-up inputs
- **WHEN** a completed turn contains several user messages
- **THEN** every user message stays visible when work is collapsed. Opening
  the work restores source chronology before and after each follow-up without
  duplicating it or grouping tools across that boundary.

#### Scenario: Show the request time
- **WHEN** a loaded turn supplies a valid source start time and user message
- **THEN** Android shows a localized date and time above the first user message.
  An unknown source time has no label.

#### Scenario: Consecutive subagent activity
- **WHEN** events for distinct subagents share a lifecycle state and are
  consecutive within the same turn and disclosure level
- **THEN** Android presents one row with source task labels, colored icons, one
  shared lifecycle label and running indicators where applicable. Each verified
  child destination remains individually reachable. Other events, including
  another event for a child already in the row, preserve their source position
  and break the group.

### Requirement: Desktop activity summaries and context compaction
Android SHALL keep secondary activity concise, with one line per summary and
distinct icons for commands, edits, search, integrations and context compaction.
The PC server SHALL keep a Computer Use run separate from nearby tools, preserve
the exact children in order and expose only a bounded display caption for the
current step or a single step. A missing caption SHALL use a localized fallback.
GitHub SHALL be named for verified GitHub calls, never inferred from a command.

#### Scenario: Follow an active browser step
- **WHEN** a command, two Computer Use calls and a GitHub integration run
  consecutively
- **THEN** the browser group describes its running step when available. It
  exposes no code, general arguments, command preview or tool output. Explicit
  expansion reveals each step in order with its existing detail target.

#### Scenario: See compaction between actions
- **WHEN** the native timeline contains a context compaction event
- **THEN** it occupies a noninteractive row between action groups, visible
  also when preceding work is closed. Opening that work shows exactly one
  instance at the source position. No context or replacement text is shown.

#### Scenario: Distinguish current and saved compaction
- **WHEN** a start is visible without a completion timestamp
- **THEN** only a current in-progress turn can show ongoing compaction.
  Completion requires a native completion timestamp. Missing timing or a
  stale start shows a neutral label. Changes in token usage create no events.

### Requirement: Lazy Desktop history bodies
The PC server SHALL scan source pages and return persistent messages and scoped
group descriptors. Closed descriptors SHALL omit hidden commentary and command
previews. Active history SHALL preserve visible commentary and group consecutive
recognized tools, including single tools and any outcome, with their categories.
Compact progress and pending questions SHALL remain independently available.
Android SHALL load only expanded groups and reuse unchanged loaded bodies.

#### Scenario: Open a conversation with closed groups
- **WHEN** Android requests a Desktop history page
- **THEN** closed completed work carries counts and group references. No
  closed body is fetched, and expanding either level requests only that
  group's bounded ordered children.

#### Scenario: Follow mixed outcomes while work is active
- **WHEN** running work appends tools with successful, failed or unknown
  outcomes and publishes reasoning summaries
- **THEN** commentary remains between compact action descriptors and progress
  appears separately. Closed work exposes no reasoning headings or generic
  outcome-prefixed tool rows. Explicit expansion preserves the exact source
  identity, order, command, output and available exit code and failure status.

#### Scenario: Active work changes while a group is open
- **WHEN** a running action group grows and the turn then completes
- **THEN** append preserves its display key and unchanged siblings. Changed
  references refresh only expanded rows, unchanged bodies remain reusable,
  and completion installs the completed hierarchy without duplicate keys.

#### Scenario: Reopen a turn just after it finishes
- **WHEN** mobile reads a completed turn after its event pages were read while it
  was active and the source now includes its final answer
- **THEN** the PC server reads events for the completed turn revision. The first
  read and subsequent reads show the final answer and a disclosure for any
  preceding work.

#### Scenario: Interactive items interrupt active work
- **WHEN** a question, user message, image view or child event interrupts tools
- **THEN** it retains its source order and independent native action. Polling
  keeps collapsed bodies closed.

#### Scenario: A single turn exceeds one history indexing window
- **WHEN** more source pages remain after a bounded read of a running or
  completed turn
- **THEN** history and event reads show the newest admitted messages and
  actions in chronological order. A reader can page back across windows and
  open a group from an earlier page without fetching other closed bodies.
- **AND** an append to the same running turn preserves the issued reading
  boundary. Completion, invalidation and source replacement fence old windows.
  A missing window requires a fresh outline. A cyclic continuation fails.
- **AND** each page keeps complete messages. Counts limited to a window are
  marked partial. An earlier continuation alone does not imply lost text.

#### Scenario: Retry or restore a group
- **WHEN** source, cache or lifecycle changes interrupt loading
- **THEN** errors remain retryable and stale responses cannot cross scope.
  Restoring a closed group does not fetch it, reopening unchanged work reuses
  the loaded body, and follow-ups and questions appear only once.

### Requirement: Anchored preceding-work disclosure
Android SHALL reveal preceding work below its control in source order before
the final answer. Expanding or collapsing either disclosure level SHALL
preserve the clicked control's viewport position subject to content bounds.
Nested and outer expansion state SHALL remain independent across navigation
and process restoration. Older source pages SHALL load at the upper history
boundary.

#### Scenario: Expand or collapse completed work
- **WHEN** the reader taps a preceding-work or nested tool control
- **THEN** expansion shows events below that control and collapse hides them.
  The control remains reachable at the reading position, the final answer
  stays visible in the transcript, and disclosure does not follow the tail,
  mutate the source or start execution.

### Requirement: Continuous history with a single top paging boundary
Android SHALL display a contiguous root history window with one top paging
control. The button and actual edge gesture SHALL request the nearest missing
root event page, turn outline or earlier-turn page. One gesture SHALL load at
most one page. Closed group descriptors SHALL count as loaded spans.

#### Scenario: The readable root window has an earlier gap
- **WHEN** an earlier root event page or a known turn outline is missing
- **THEN** the top control fills that gap before requesting older turn
  metadata. The window does not expose older summaries across the gap.

#### Scenario: The loaded turns have complete root outlines
- **WHEN** the reader presses the top button or reaches the upper edge with
  a gesture
- **THEN** the same control requests the next earlier-turn cursor. Closed
  groups remain closed and a programmatic scroll does not trigger a read.

#### Scenario: A top page is pending or fails
- **WHEN** the next page loads
- **THEN** progress occupies the same minimum height as the top button.
  A failure keeps readable content and offers retry through the shared
  bottom recovery surface.

### Requirement: Safe anchored history prepending
History prepending SHALL preserve source identity, order and the visible
reading anchor within content bounds. Reads SHALL remain bounded,
authenticated, read-only, deduplicated and owned by the selected chat.

#### Scenario: Navigation during a pending page
- **WHEN** a page completes after the reader switches chats
- **THEN** it does not populate the new selection or change its position.

#### Scenario: A new tail arrives while older history is being read
- **WHEN** the newer turn does not yet have a complete root event page
- **THEN** the window containing the reading anchor remains visible. The
  explicit latest action is available and the viewport does not jump.

#### Scenario: An updated root does not contain the visible anchor
- **WHEN** polling replaces a turn outline with a disjoint window or regroups
  the visible event inside a closed body
- **THEN** Android SHALL preserve the reader's window and expose a separate
  latest action. An older window cannot acknowledge the newer tail as read.

#### Scenario: Navigate from the chat menu

- **WHEN** the reader opens the chat menu
- **THEN** it offers **Find in chat** and **My messages**. The floating latest
  action remains available while reading earlier messages.
- **AND** **My messages** lists standalone user messages, including
  follow-ups and attachment-only messages, in newest-first order. Pure
  question replies and assistant content are omitted. Earlier messages are
  loaded automatically near the end of the list through bounded root and history
  pages without expanding groups. A short list fills the visible area as more
  pages arrive. Loaded messages remain selectable while the list loads earlier
  pages.
- **AND** selecting a message returns to the conversation at its exact turn
  and event identity. Closing without selecting preserves the reading anchor.
  Searching and listing messages never changes the draft or sends a message.
  A partial turn keeps already available results and earlier pages reachable.
  A shortened preview does not produce a message-loading error. Unavailable
  history is shown as an inline notice, and failed reads pause automatic paging
  until the reader retries.

#### Scenario: Only an earlier page failed
- **WHEN** all current read failures belong to earlier pages
- **THEN** the recovery surface identifies the earlier messages and retries
  those pages without restarting the successful foreground observers.

### Requirement: Complete conversation message text
Agent and user message text SHALL remain complete in summary, ordered and grouped
history reads. Final agent answers SHALL NOT be shortened to a preview. Page
budgets SHALL paginate between whole events; an individual large message SHALL
remain whole. Hard source/transport admission failures SHALL be explicit errors
rather than successful shortened messages. Closed group bodies SHALL still load
only on expansion, with top continuation and exact source identity retained.

#### Scenario: A final answer exceeds the former text and page preview limits
- **WHEN** a final answer contains a long Markdown table, Unicode text or links
- **THEN** its complete ending reaches Android, renders and copies without loss,
  including through grouped history and explicit group disclosure.

#### Scenario: Open a workspace link after the first eight descriptors

- **WHEN** a complete assistant message contains a workspace link beyond the first eight descriptors
- **THEN** supported clients can open the link from the message when it falls within the additional descriptor budget
- **AND** the server reads the exact source item and applies the same workspace and protected-path checks as for the first eight descriptors

#### Scenario: A complete message exceeds the attachment descriptor limit
- **WHEN** a history message contains more attachments or workspace links than
  the response can describe
- **THEN** Android shows and copies the full message text, and the attachment
  limit is reported independently in `attachmentsTruncated`.

#### Scenario: A structured reply exceeds its existing card limits
- **WHEN** its complete source envelope cannot fit the structured history card
- **THEN** the ordinary message retains the complete envelope rather than hiding
  its remainder behind an unavailable PC-only preview.

#### Scenario: Upgrade from a shortened cached projection
- **WHEN** Android revalidates an older history or timeline projection
- **THEN** it performs a full read instead of reusing that projection through 304.

### Requirement: Bounded native media page recovery
Native item reads SHALL reduce oversized pages at the same cursor, direction,
chat and turn without mutating the caller's request. Retries SHALL preserve
whole events, native continuation, cancellation and the captured source
generation. Only exact outstanding item-read responses MAY use the 64 MiB
native envelope.

#### Scenario: Several generated images exceed an ordinary native frame
- **WHEN** a correlated item-read response exceeds 16 MiB but fits 64 MiB
- **THEN** the observer retains its connection and requests smaller pages at
  the same boundary until the response fits the 4 MiB source-page budget or
  the adapter reports an admission failure.

#### Scenario: One event cannot fit the source page
- **WHEN** one event exceeds the source-page budget
- **THEN** its adapter reports an explicit admission failure without
  shortening the event or retrying it.

#### Scenario: Source changes or the reader cancels during reduction
- **WHEN** the captured source changes or the page read is cancelled
- **THEN** the old result cannot update the source cache and further page
  retries stop.

#### Scenario: Another native response exceeds its bound
- **WHEN** a notification, command reply or another read exceeds 16 MiB
- **THEN** the ordinary frame limit still applies.

### Requirement: Focused history UI contracts
History messages/questions, activity/details/progress, timeline rows, top paging
and bottom read recovery SHALL receive scoped display data and feature actions
rather than private session data or the application controller. Source identity,
answer authority, branch eligibility, reading order and interaction policy SHALL
remain unchanged. Compatibility entry points SHALL retain established callers.

#### Scenario: A message contains a source question or reply
- **WHEN** its focused UI projection is rendered
- **THEN** source answers retain priority over receipts/live answers, recording
  retains its interaction lock, and supported terminal-message branches remain
  available with their exact source message/turn identity.

#### Scenario: A closed or expanded lazy outline is rendered
- **WHEN** its row receives a new display projection
- **THEN** only its own load/error/continuation state is displayed, closed bodies
  are not requested, and expansion/paging/retry retain existing scoped actions.

#### Scenario: Reading controls and progress render
- **WHEN** paging, source errors or fresh activity change
- **THEN** the same top reading boundary, deduplicated bottom recovery and fresh
  activity/catalog/project precedence remain, without changed labels or layout.

### Requirement: Focused navigation and notification UI contracts
Status/menu/subagent views and create/branch dialogs SHALL receive focused display
data and feature actions rather than a controller or private credentials. Push
settings SHALL separate Android permission/runtime wiring from its stateless
controls, preserving permanent host/device scope.

#### Scenario: Codex credentials change on the same paired host
- **WHEN** account epoch or access/refresh tokens change
- **THEN** public push binding remains the same host/device binding, while quota
  freshness and source capabilities are retained in their own UI projections.

#### Scenario: Notification recovery controls are rendered
- **WHEN** notification registration is pending, active or permission-disabled
- **THEN** narrow UI actions expose registration recovery only after a setup
  failure, server-confirmed registration loss or expiration of its verification
  window; healthy/pending states hide recovery, and Android permission failures
  lead to system settings without private session data.

### Requirement: Consistent chat options
Android SHALL use the same leading icon slot, label style and row padding for
status, New chat, Subagents and Refresh. New chat SHALL retain the current
project or requested projectless context and capability guards. The BFF SHALL
refuse unknown source membership before creating a chat. Subagents SHALL use its
own outline robot icon.

#### Scenario: Identify quota at a glance
- **WHEN** current quota is available in the chat menu
- **THEN** the icon uses the smallest reported remaining percentage and fills
  one quarter per started 25 percent. Zero fills none, and unknown quota has
  its own indicator. Text shows the remaining percentages, with context and
  reset countdowns in status details.

#### Scenario: Use a chat menu action
- **WHEN** the user opens status, creates a project chat, opens Subagents or
  refreshes
- **THEN** the controls remain readable with large text and retain the existing
  action, draft isolation and scope checks.

### Requirement: Settings navigation by section

Android Settings SHALL provide separate pages for Computers, Notifications,
Dictation and Appearance. The overview SHALL distinguish the phone's options
from PC-scoped settings. Back navigation from a page SHALL return to the page
that opened it and leave the selected chat and draft intact.

#### Scenario: Read the title of a Settings page
- **WHEN** the user opens Settings or any of its pages
- **THEN** the title is centered across the screen and Back is at the leading
  edge of the header.

#### Scenario: See delivery status for all saved PCs
- **WHEN** the user opens Notifications
- **THEN** each saved PC has one overview row with its saved name or address
  and its delivery status below the name. The PC active for chats is marked.
- **AND** the phone section shows the current vibration preset and Android
  settings. A notification or vibration restriction identifies its affected
  scope and links to the relevant Android settings. An unverified PC status
  stays distinct from delivery that is off.

#### Scenario: Open notification delivery for a saved PC
- **WHEN** the user opens a PC from the Notifications list
- **THEN** the centered page title names that PC. The delivery switch, test
  and any applicable recovery action target its exact saved pairing, including
  when another PC is active for chats.
- **AND** Back restores the list, and opening or changing delivery preserves
  the active PC, chat and draft.

#### Scenario: Choose the phone vibration preset
- **WHEN** the user opens Vibration in the phone section
- **THEN** a bottom sheet shows all available presets and marks the current one.
- **AND** selecting a preset updates the row and closes the sheet. Dismissing
  the sheet preserves the preset. Both actions preserve every PC's delivery preference.

### Requirement: Installed app version in Settings
Native Settings SHALL display the installed APK version name and build number
when opened, using the application locale and theme. The label SHALL be
available independently of the server.

#### Scenario: Identify an installed update
- **WHEN** the user opens Settings after installing an APK
- **THEN** the version name and build number match Android package metadata.
  Opening Settings or changing theme preserves pairing, the selected chat and
  drafts.

### Requirement: Reconcile uncertain edits against the saved operation
Android SHALL match an uncertain edit to the current source, thread and exact
operation receipt before retiring its pending state.

#### Scenario: Desktop has replaced the edited queue item
- **WHEN** an accepted, queued or delivered edit receipt is saved durably
- **THEN** only an editor still matching the saved request closes. A
  recoverable outcome keeps the edited text. No write is replayed and the
  independent draft remains intact.

### Requirement: Optional Bridge-provided Android Push configuration

One Android package SHALL support any compatible paired Bridge. The package
SHALL contain no owner-specific Firebase identifiers, key, or relay URL. Android
SHALL discover only public Firebase client fields over its exact authenticated
Bridge connection. Chat, file and suggestion requests SHALL keep using that
connection. Only notification delivery uses the HTTPS relay and Firebase.

#### Scenario: A Bridge has no runtime notification configuration

- **GIVEN** a paired phone uses a Bridge without a relay and Firebase client configuration
- **WHEN** Android restores or uses the pairing
- **THEN** chat, files, and suggestions use the paired Bridge as usual, and Android does not initialize Firebase for that pairing.

#### Scenario: The administrator configures Push on the Bridge

- **GIVEN** the Bridge and relay use one Firebase project and the Bridge has the corresponding Android client fields
- **WHEN** the paired phone enables notifications and Android grants permission
- **THEN** the same APK obtains the client fields over its authenticated session and completes the existing proof-of-possession enrollment.
- **AND** the phone's PC pairing remains independent of the Push registration.

#### Scenario: A configuration read fails or a saved PC uses another Firebase project

- **WHEN** the configuration read fails temporarily
- **THEN** the client preserves the last verified configuration for that exact pairing.
- **WHEN** delivery is enabled for another saved PC with a different Firebase configuration
- **THEN** the client identifies the conflicting PC and preserves existing enabled registrations.

### Requirement: Durable PC Push confirmation

The PC SHALL publish active registration and acknowledge confirmation only after
its private state commits. A known relay confirmation with a failed local save
SHALL remain a local settlement; retry SHALL persist it without repeating relay
confirmation. Replacement or revoked registrations cannot inherit that settlement.

#### Scenario: Relay confirmation succeeds but private persistence fails
- **WHEN** the relay accepts confirmation and the PC cannot commit it locally
- **THEN** status and target eligibility remain at the committed view; exact retry
  still fails while storage is unavailable, then persists the known result once.

### Requirement: Push registration recovery
While Notifications is resumed, Android SHALL read each enabled saved pairing's
registration on entry and at most once per thirty-second polling cycle.
A failed status read SHALL preserve the last known registration and SHALL NOT
imply re-enrollment. Test-send errors SHALL remain separate from registration
errors. Status reads and hidden recovery actions SHALL preserve notification
keys and paired credentials.

#### Scenario: A server-confirmed device loses its registration
- **WHEN** a fresh server status reports that a locally confirmed registration is inactive
- **THEN** settings show an explicit retry-setup action for the current pairing.

#### Scenario: A verification message is delayed
- **WHEN** registration is inactive within the ten-minute proof window plus the bounded PC request allowance
- **THEN** settings continue waiting without recovery; after expiry recovery becomes available.

#### Scenario: The owner retries a failed registration
- **WHEN** the owner invokes retry setup for a failed or expired current registration
- **THEN** Android requests a fresh notification key/proof and fences old queued intents, while preserving permanent pairing and seen-event deduplication.

#### Scenario: Registration works but status or test delivery fails
- **WHEN** registration remains confirmed and a status read or test-send fails
- **THEN** settings show the specific failure without offering re-registration; the test action remains separate.

#### Scenario: Registration is active but the server reports a delivery problem
- **WHEN** current status reports a known relay, local-capacity or uncertain-delivery error
- **THEN** settings show a localized delivery warning separately from registration, preserve it through a failed status read, and clear it after fresh healthy status without rotating notification keys or offering unnecessary setup recovery.

### Requirement: Quiet diagnostic Push delivery

Production Push SHALL exclude exact-ID registered diagnostic chats for both
input and completion notifications. The private registration SHALL survive
renaming and server restart and SHALL take effect before new outbox admission
and before dispatch of tagged pending rows. Ordinary chats and explicit
device notification self-tests SHALL retain their existing behavior. Quiet
registration SHALL use only the existing loopback PC-administrator boundary.

#### Scenario: A diagnostic input request or completion is observed

- **WHEN** the exact chat is registered as a diagnostic before its first turn
- **THEN** no production device receives its input or completion notification,
  including after the chat is renamed or the server restarts.

#### Scenario: A tagged notification is pending when the chat is designated

- **WHEN** quiet registration completes before its final relay dispatch
- **THEN** that diagnostic row is excluded without clearing unrelated events or
  changing permanent phone registration.

### Requirement: Recoverable automatic Push delivery

The PC SHALL preserve an observed completion until its final current-source,
same-turn idle proof and durable outbox admission succeed, within the existing
thirty-second verification window. A retry SHALL recheck the complete empty
queue and current authority. Startup, source changes and read gaps SHALL retain
their baseline behavior and SHALL NOT replay completed history.

#### Scenario: Multiple Desktop turns complete between polls
- **WHEN** a confirmed Desktop running turn and a newer idle completed turn are
  connected by an exact bounded native history prefix of completed turns
- **THEN** the observer may nominate the newest completion for the same source,
  subject to the existing fresh idle proof and complete empty queue checks
- **AND** an unknown, different, or interrupted sequence does not authorize
  completion publication.

#### Scenario: The final proof or durable write fails transiently
- **WHEN** the same observed completion remains current and its final proof or outbox write fails
- **THEN** a later observation cycle retries within the original verification window and admits the event once; newer work, source replacement and expiry still refuse it.

#### Scenario: Idle metadata changes during admission
- **WHEN** a current Desktop callback refreshes the same completed idle turn while admission is in progress
- **THEN** the pending transition keeps its original settling time and uses the refreshed guarded observation instead of disappearing before the final proof.

#### Scenario: Optional chat discovery fails during an existing follow
- **WHEN** catalog discovery fails while a previously tracked chat completes
- **THEN** its independent observation continues and the same completion can reach normal settling, fresh source and idle verification, complete empty queue checks and durable admission without replaying completed history.

#### Scenario: Optional acquisition is still waiting
- **WHEN** a catalog or question read remains pending across background timer ticks
- **THEN** existing follows, completion settlement and admitted outbox delivery continue without a foreground HTTP request; acquisition and dispatch remain single-flight and shutdown drains both before releasing the source or private state.
- **AND** pending or incomplete queues, newer work, changed authority and expiry still refuse completion admission.

#### Scenario: A background observation phase fails
- **WHEN** source identity, subscription connection, catalog discovery, refresh or question acquisition fails
- **THEN** PC-only bounded diagnostics record the failed phase with fixed reason labels, without retaining exception details, chat titles or raw source identifiers.

#### Scenario: Another client broadcasts chat read or display metadata
- **WHEN** a different client publishes read state, display state, membership, archive or follow metadata for a tracked chat
- **THEN** the status observer preserves its confirmed owner, running baseline and source guards; only thread stream state and the audited queue state event can enter owner replacement handling, and a genuine new owner or unsupported stream retains its existing fencing and compatibility checks.

#### Scenario: Desktop runtime precedes its new turn metadata
- **WHEN** native newest-turn reads have observed a specific turn in progress but Desktop publishes runtime before that turn's metadata
- **THEN** that exact progress witness survives Desktop authority selection and can nominate its successful completion only with current same-turn idle proof; read gaps, source changes and newer work invalidate the witness, and a late invalidation cannot erase a newer completion publication.

#### Scenario: The bounded subscription set contains old chats
- **WHEN** a new observed chat needs a subscription and the thirty-two-chat budget is full
- **THEN** eligible cold idle or unknown interests can be retired with invalidated guards and owned follow cleanup, while active, input, queued and recent completion interests retain their protection; capacity does not authorize completed-history replay.

#### Scenario: Google authorization fails before notification dispatch
- **WHEN** OAuth fails before FCM is called, or FCM explicitly rejects the request
- **THEN** the relay releases that event's claim for bounded retry; malformed failure bodies do not turn known rejection into acceptance or uncertainty.

#### Scenario: FCM dispatch has an unknown outcome
- **WHEN** the send was dispatched but its acceptance cannot be established
- **THEN** the durable uncertain claim prevents an automatic resend, including when a successful response body is malformed.

#### Scenario: A confirmed replacement token follows an explicit invalid-token rejection
- **WHEN** FCM explicitly rejects an obsolete token as unregistered and the phone later confirms a replacement
- **THEN** the undelivered event can retry with the same event identifier, while accepted or uncertain dispatch receipts remain protected against resend.

#### Scenario: A previously confirmed phone renews its token with the same encryption key
- **WHEN** registration temporarily waits for a new delivered proof using the same previously confirmed key
- **THEN** observation and encrypted admission continue for the bounded proof window while relay dispatch waits for active confirmation; retained rows preserve their original expiry, do not block another phone, and resume once without re-encrypting or replaying history. First enrollment, a changed key and an expired renewal window cannot authorize observation or admission.

#### Scenario: A remote Push binding is explicitly unavailable
- **WHEN** the relay refuses a send with binding_unconfirmed
- **THEN** the PC marks only the current Push registration inactive, exposes the existing explicit setup recovery, and preserves permanent pairing and keys; unrelated network or authentication failures retain the registration.

#### Scenario: Local admission capacity is temporarily unavailable
- **WHEN** the encrypted outbox or deduplication receipt budget prevents a current target from being admitted
- **THEN** admission reports a retryable capacity failure, preserves any already admitted per-device event, and permits the original completion to retry within its existing verification window without duplicating admitted events.

### Requirement: Device-side Push receipts

Android SHALL acknowledge validated Push events and successful Android
notification posts to the originating paired PC without opening a chat or
selecting its connection. The PC SHALL verify the delivery, device, binding
and source. Receipts record no claim of physical display.

#### Scenario: Receipts arrive late, duplicated, or out of order
- **WHEN** the paired phone sends a validated receipt after recovering its
  connection, retries an acknowledged receipt, or reports posting first
- **THEN** the PC records each stage at most once. Posting also establishes
  receipt. A later receipt cannot regress the recorded posting outcome.
- **AND** Android retries within the retention window independently of posting.

#### Scenario: The phone cannot post the notification
- **WHEN** the phone validates a received event and Android denies or fails
  the notification post
- **THEN** receipt can be recorded without a posting claim. Existing
  notification policy and local recovery remain effective.

#### Scenario: Receipt authority cannot be verified
- **WHEN** a receipt targets another delivery, device, binding, or source, or
  its verification has expired
- **THEN** the PC refuses it without recording a new outcome.

#### Scenario: Receipt storage is unavailable
- **WHEN** the PC cannot persist a receipt
- **THEN** regular Push delivery continues and private diagnostics report
  that the receipt could not be recorded.

#### Scenario: An administrator checks a device receipt
- **WHEN** an authorized local administrator reads the receipt diagnostics
- **THEN** the readback contains only hashed identities and acknowledgement times.

### Requirement: Chat notification lifecycle

Android SHALL scope chat notifications to their originating PC, account, chat
and event. It SHALL retire completion notices for viewed results and earlier
observed results superseded by accepted work. Input notices SHALL remain
relevant until authoritative evidence establishes that the question is resolved.

#### Scenario: The owner opens a chat independently of its notification
- **WHEN** the current completed result is viewed in that chat
- **THEN** its completion notification disappears from the Android shade.
- **AND** notifications from other chats, accounts and saved PCs retain their
  own lifecycle.

#### Scenario: The owner answers a question from the phone or Desktop
- **WHEN** an accepted answer or fresh authoritative observation establishes
  that the question is resolved or no longer pending
- **THEN** the phone retires that question's notification, including while the
  app is in the background when a Bridge invalidation is delivered.
- **AND** simply opening a still-pending question does not retire it.

#### Scenario: A dismissal precedes its original notification
- **WHEN** a validated silent invalidation arrives before the original event,
  or a previously consumed result is received through delayed delivery or retry
- **THEN** bounded durable lifecycle evidence prevents the obsolete event from
  being posted, including after app process recreation.
- **AND** the invalidation produces no notification, sound or posted receipt.

#### Scenario: A question or completion cannot be observed authoritatively
- **WHEN** the current source, exact question state or result is unavailable
  or ambiguous
- **THEN** resolution waits for sufficient evidence. Failed or incomplete reads
  do not imply that pending questions have been resolved.

### Requirement: Visible Android notification channel blocks
Android SHALL distinguish global notification permission from the system settings
of its completion and input channels. Settings SHALL identify a blocked channel
and offer its Android system settings without overriding the user's choice or
requesting Push re-enrollment. Blocking one channel SHALL NOT disable delivery
through the other channel.

#### Scenario: Completion notifications alone are disabled
- **WHEN** Android permits the app globally but the Work completed channel is disabled
- **THEN** settings identify that channel's block and its system settings, disable a test that uses that channel, and preserve input delivery and pairing.

### Requirement: Android Push vibration presets
Android SHALL provide a device-wide setting for the vibration of completion,
input and test notifications from all enabled saved PCs. System vibration SHALL
be the default. The available choices SHALL also include a short pulse, two
pulses, a long pulse and Silent. The preference SHALL survive process recreation.

#### Scenario: A Push notification arrives after choosing a preset
- **WHEN** an enabled saved PC sends a completion, input or test event
- **THEN** Android posts through the stable native channel for the current preset
  and event category. Test and completion use the same category.
- **AND** the System choice uses Android's vibration pattern. Silent initializes
  a channel without sound or vibration. Android ringer, Do Not Disturb and
  user-controlled channel settings govern delivery and alerts.

#### Scenario: An existing notification category was blocked before the update
- **WHEN** the user updates from a version with a blocked completion or input
  channel
- **THEN** the app preserves the category block and links to the original
  channel's Android settings. The other category and registration remain usable.

#### Scenario: Android suppresses vibration for an enabled category
- **WHEN** notifications are enabled and permitted, a vibrating preset is
  selected, and the category has inherited low importance or its selected
  Android channel suppresses vibration
- **THEN** the app identifies that category's vibration restriction and links
  to the selected channel's Android settings. Visible notification delivery
  can continue through the category.

### Requirement: Daily quiet hours for Android Push
Android SHALL expose one persistent quiet-hours schedule in the phone's
notification settings. It SHALL apply to all saved PCs and use the current
local time on that phone. The schedule SHALL start disabled with 22:00 and
07:00 as the suggested times. Enabled schedules require distinct times and
can cross midnight. The quiet period includes its start and excludes its end.

#### Scenario: An eligible notification is posted during quiet hours
- **WHEN** a completion, input or test notice is ready to post during the
  enabled quiet period
- **THEN** Android posts it immediately on its normal category and preset
  channel, with sound and vibration suppressed for that notification instance.
- **AND** the notice retains normal permissions, visibility and tap routing.

#### Scenario: A notification is posted outside quiet hours
- **WHEN** quiet hours are disabled or the local time is outside the quiet
  period at the final post attempt, including a delayed local retry
- **THEN** Android uses the selected vibration preset and the ordinary system
  alert settings for the existing channel.

#### Scenario: A notification retry crosses a quiet-hours boundary
- **WHEN** the phone retries a previously failed local post after the schedule
  or the phone's local time has changed
- **THEN** Android uses the current schedule and local time at that attempt
  and posts the notice if its delivery checks succeed.

### Requirement: Recoverable local notification posting
Android SHALL save an eligible alert's seen receipt only after the system
notification post succeeds. A failed local post SHALL use a bounded unique local
retry of the existing encrypted event, preserving its stable per-connection
notification identifier and current pairing, intent, permission and expiry
validation. It SHALL NOT request
another relay send or retry invalid ciphertext and foreign or expired events.

#### Scenario: A validated notification cannot be posted temporarily
- **WHEN** the system notification post throws before acceptance
- **THEN** the event remains unseen and a bounded local worker can post it after recovery; success records it once and repeated delivery uses the same notification identity without repeated alerts to an existing notice.

#### Scenario: Pairing or expiry changes before the local retry
- **WHEN** the saved pairing or notification intent changes, or the encrypted event expires before retry
- **THEN** the worker refuses the stale event without posting it, changing credentials or contacting the relay.

#### Scenario: Private state cannot be read on initial event receipt
- **WHEN** an initial encrypted event encounters a temporary private-state read failure
- **THEN** only a strictly bounded event envelope can be staged for local retry, without plaintext or keys; a captured intent remains fenced, and an initially unknown intent grants no authority before current binding, saved host/device, key and expiry validation. Malformed envelopes and enrollment challenges are not staged by this path.

### Requirement: Application composition and execution
Android SHALL construct platform/data dependencies in an application root and
provide them to a plain ViewModel. The ViewModel SHALL own its controller scope
and network subscription without constructing Android services or retaining a
Context. Blocking capture, storage, file-part and HTTP work SHALL use injected
execution dependencies while preserving existing validation and payloads.

#### Scenario: Retire a ViewModel with pending work
- **WHEN** its store is cleared while a private restore or network callback is pending
- **THEN** its retired work cannot publish or mutate UI state, and a replacement
  ViewModel retains its independent subscription and restored state.

#### Scenario: Optional recording-cache preparation fails
- **WHEN** temporary recording storage cannot be prepared during startup
- **THEN** private-state restore and network observation remain available, with
  the established explicit capture recovery retained.

### Requirement: Application operation ownership
Android SHALL register answer jobs before execution and remove only that exact
job during cleanup. Replacing a connection SHALL retain independent pending
answers and drafts even when the same chat ID exists on both connections.

#### Scenario: Retired answer finishes after its replacement starts
- **WHEN** a noncancellable old answer completes while a new answer is pending
- **THEN** cleanup cannot release the new operation or permit Retry to dispatch
  another request, and the current answer text and main draft remain intact.

#### Scenario: Return to a chat while its current answer is active
- **WHEN** its current connection still owns an executing answer job
- **THEN** the answer remains visibly busy without a delivery-recovery warning.
- **AND** a finished failed request retains explicit recovery and the exact retry
  operation, while an uncertain receipt retains its separate review guidance.

### Requirement: Native dictation feature ownership
Android SHALL own capture, retained audio, multipart transcription, explicit finish,
send intent and legacy text targets in an independent feature through narrow data
and action ports. Existing main, queued-edit, goal and question destinations,
limits and recovery SHALL remain. Actual microphone admission SHALL remain shared
until the prior resource is released, including across connection replacement.

#### Scenario: Replace a connection during capture or transcription
- **WHEN** an old noncancellable operation completes after a new attempt starts
- **THEN** old progress, text, revocation and cleanup cannot alter the new attempt
  or its PCM, draft or send intent, while physical capture still waits for release.

#### Scenario: Retry retained speech
- **WHEN** a later part fails or the combined destination exceeds its capacity
- **THEN** Retry reuses successful parts or the completed transcript and stable IDs,
  inserts no partial text, and never inherits a failed recording Send intent.

#### Scenario: Retire a currently revoked transcription
- **WHEN** its current authorization is explicitly revoked
- **THEN** feature cleanup releases owned audio without cancelling the originating
  coroutine before private cleanup completes.

### Requirement: Enforced security delivery evidence
Local full verification and CI SHALL require pinned secret, strict source-security
and public dependency-advisory checks before delivery. Evidence SHALL bind current
inputs, full reachable history, policy, rules and inspected APK. Missing evidence
SHALL fail; only exact, reasoned, expiring exceptions MAY authorize reviewed
matches. Raw credentials and private source SHALL remain local.

#### Scenario: A previously deleted credential or new unsafe operation exists
- **WHEN** a pinned real scanner finds an unreviewed secret in current input or
  reachable history, or a high-confidence unsafe product operation
- **THEN** delivery fails and public evidence contains only bounded locations,
  rule identifiers and counters, without matched credential or source values.

#### Scenario: Source coverage or finding classification is incomplete
- **WHEN** a source parser fails, a required product file is unscanned, or an
  unreviewed HIGH warning/error or unclassified error remains
- **THEN** delivery fails; lower-confidence findings remain in the sanitized
  audit list, without a broad path or severity exception.

#### Scenario: Dependency evidence is incomplete
- **WHEN** public package queries fail, paginate incompletely, include unreviewed
  private sources or omit either resolved Android runtime variant
- **THEN** verification fails instead of treating the missing evidence as zero.

#### Scenario: Build inputs or reviewed evidence change
- **WHEN** source, lock/configuration, policy, tool rules or Git history differ
  from a receipt, the receipt expires, or the inspected APK differs
- **THEN** APK delivery/publication verification refuses stale evidence, while
  the existing signed-upgrade and full functional gates remain required.

### Requirement: Hardened compatible distribution
The distributed APK SHALL disable debugging, test-only installation, backup and
global cleartext traffic. It SHALL preserve the existing installed application ID
and signing certificate. Developer test activities SHALL NOT be shipped. The
existing exact local-origin transport exceptions SHALL remain independent of
debugger access; other origins SHALL require platform-trusted HTTPS.

#### Scenario: Replace an installed debug build
- **WHEN** the user installs the hardened distribution over the previous signed APK
- **THEN** pairing, drafts, queue state, attachments and appearance remain available
  without uninstalling or clearing application data.

#### Scenario: Reject an unsafe distribution candidate
- **WHEN** an APK enables debugging or changes the installed signing identity
- **THEN** distribution/upgrade verification fails on its actual manifest and
  verified certificate, even if its filename says release.

#### Scenario: Validate an upgrade and current-APK diagnostic profiles
- **WHEN** a selected native upgrade journey and current-APK composer, queue,
  question or FCM profiles are required for the same candidate
- **THEN** the upgrade journey retains both baseline APK identities and every
  selected diagnostic runs against the admitted candidate without incompatible
  upgrade arguments; no profile or signed-upgrade assertion is omitted.

### Requirement: One conversation read-recovery surface
The conversation SHALL aggregate observation failures into one compact surface
above the composer. Equal current causes SHALL appear once; different causes
SHALL have a count and details. Success SHALL remove recovered failures and the
surface when none remain. Pending recovery SHALL keep the surface mounted and
disable duplicate retries.

#### Scenario: An already readable chat has a brief background read failure
- **WHEN** an automatically retried background read fails temporarily while a
  snapshot for the current conversation is available
- **THEN** Android gives automatic recovery a bounded interval before showing
  Retry. A failure that clears during that interval does not show the surface.
- **AND** a lasting failure becomes actionable, and a failure on the initial
  load, an explicit read or a compatibility boundary remains immediately
  visible.

#### Scenario: A connection outage affects several observers
- **WHEN** history, queue, questions, activity or composer observation fail with
  the same cause
- **THEN** the chat shows one bottom Retry rather than an error in every section.

#### Scenario: Only some observations recover
- **WHEN** a retry repairs history and activity while the queue still fails
- **THEN** obsolete failures disappear and the one surface retains the queue
  failure; another successful retry removes the surface.

#### Scenario: History paging fails
- **WHEN** a requested earlier page or expanded body cannot be read
- **THEN** existing source content remains contiguous and its loading controls
  stay at the source boundary, while the failure shares the bottom recovery
  surface. Closed bodies SHALL NOT become recovery fetch targets.

#### Scenario: An earlier event cursor becomes stale
- **WHEN** the server refuses a previously issued earlier-event cursor with
  `group_changed` because its bounded history window changed or expired
- **THEN** Android reads a fresh outline and pages back to the oldest event in
  the displayed window, using stable event IDs or group keys, before admitting
  additional earlier events. It retains the user's reading anchor and draft.
- **AND** if the old boundary cannot be recovered within the existing reading
  limits, the readable window remains available and an explicit reload is
  offered. The same stale cursor is never used repeatedly inside one recovery.

### Requirement: Read-only conversation recovery
Retry SHALL restart exhausted read loops and failed, already requested visible
pages/media, preserving the draft and reading window. It SHALL NOT replay sends,
answers, queue mutations or goal commands. Explicit command delivery review and
recording recovery SHALL retain their separate safe actions.

#### Scenario: An uncertain command exists during recovery
- **WHEN** the user retries failed conversation reads
- **THEN** the saved command and its independent review action remain intact,
  without dispatching that command or discarding the draft.

### Requirement: Desktop chat markers in Android history

Android SHALL present supported assistant Desktop markers as native history
content. Message identity, original copy text and existing attachment authority
SHALL be preserved. User messages, code and unrecognized syntax SHALL retain
their ordinary Markdown behavior.

#### Scenario: Browser completion in an assistant message

- **WHEN** an assistant message contains a standalone
  `::browser-complete{title="…"}` marker
- **THEN** Android shows the completion title as a native status without the
  directive syntax.

#### Scenario: An assistant created or linked another chat

- **WHEN** a standalone `::created-thread{threadId="…"}` marker or a Markdown
  link to `codex://threads/<uuid>` identifies a chat
- **THEN** Android presents a chat action, preserving the label on a Markdown
  link. An explicit tap resolves the exact thread on the current paired PC.
- **AND** an unavailable thread leaves the current chat in place and shows a
  readable status.

#### Scenario: An older PC server returns a raw visualization marker

- **WHEN** an assistant message contains a standalone Codex visualization
  directive and the PC server has supplied no authorized preview link for it
- **THEN** Android shows that the preview is unavailable in the message,
  without exposing the directive payload or attempting to open a local path.

#### Scenario: An assistant image refers to an unavailable PC file

- **WHEN** an assistant Markdown image points to an absolute PC path and no
  authorized attachment accompanies that path
- **THEN** Android shows its nonempty alt text without a file action.

### Requirement: Quiet background observation
Routine history and chat-catalog reads SHALL NOT display a loading strip or move
navigation, the reading viewport or the composer. An initial uncached read SHALL
show a floating circular indicator, below the chat header, until a response or
error. An empty or saved response SHALL count as an established reading window.
Explicit earlier-history/group loading, actionable errors and the agent's live
progress footer SHALL remain independent and visible.

#### Scenario: Poll a readable conversation
- **WHEN** repeated history, catalog, activity or queue reads start and finish
- **THEN** the visible history and header retain their bounds, the draft remains
  intact and no network progress indicator appears for those reads.

#### Scenario: Open without a saved history
- **WHEN** the first history request is pending
- **THEN** a localized circular loading indicator floats below the navigation
  without inserting a strip or changing the history layout.

#### Scenario: Expand a lazy group
- **WHEN** an opened group's body is pending, including before the request starts
- **THEN** a circular loader occupies its fixed disclosure-arrow slot, with no
  transient retry row or progress strip, and received rows appear smoothly below
  the anchored header. Cached rows remain mounted during revalidation and actual
  errors retain explicit retry.

### Requirement: Familiar native conversation
Android SHALL render a native dark-first conversation with distinct user bubbles,
readable assistant Markdown/code, compact navigation and a persistent composer.

#### Scenario: Open and read a chat
- **WHEN** a paired user selects a chat
- **THEN** the latest bounded history appears with readable message roles and the
  composer remains reachable above the keyboard and system navigation.

#### Scenario: Extend selection across Markdown list items
- **WHEN** the reader selects text in a numbered or bulleted Markdown list and
  drags a selection handle into an adjacent item in that list
- **THEN** the selection extends into that item. Copying the range preserves
  the selected rendered text, including selected list markers and line breaks.

#### Scenario: Select across the Markdown blocks of one response
- **WHEN** the reader extends a selection from a paragraph into headings, lists
  or other rendered text in the same response, or chooses Select all
- **THEN** the selection includes the requested text across block boundaries,
  including content beyond the visible viewport for Select all.
- **AND** copying the selection preserves rendered markers and line breaks.
  Action labels and other message controls stay outside the selected text.

### Requirement: Persistent appearance and safe upgrade
Android SHALL offer dark, light and system themes without discarding pairing,
selected chat or drafts, including after an update signed with the existing key.

#### Scenario: Change appearance and reopen
- **WHEN** the user chooses a theme and recreates the activity
- **THEN** the selected theme and private session/draft remain available.

### Requirement: Explicit voice and attachment interaction
Android SHALL expose user-controlled dictation and file selection with visible
progress, cancellation and understandable provider/permission/upload failures.

#### Scenario: Dictation completes
- **WHEN** recognition returns text
- **THEN** it is placed in the intended chat's editable draft without automatic send.

#### Scenario: Input fails
- **WHEN** recognition is unavailable or a file cannot upload
- **THEN** the current draft and shown conversation remain intact with a local error.

### Requirement: Show a terminal failure and offer supported continuation

The conversation SHALL show the latest failed run above the composer even
when its tool history is collapsed. Error copy SHALL use the app locale.

#### Scenario: Retry a current capacity failure
- **WHEN** the Desktop owner or a shared native session reports a current terminal capacity failure
- **THEN** the app SHALL offer an explicit Retry that requests an empty
  continuation in the same chat without resending the original input
- **AND** the BFF SHALL reject stale and blocked requests and SHALL admit at
  most one continuation per failed turn across paired devices

#### Scenario: Automatically recover repeated model overloads
- **WHEN** the machine-wide automatic continuation setting is enabled and an
  interactive unarchived chat ends with a confirmed model overload
- **THEN** Bridge SHALL retry that exact failed turn after 30 seconds, then
  after 1, 3 and 5 minutes for successive overloads, and every 5 minutes
  thereafter until a turn succeeds
- **AND** retries SHALL use empty input and the existing chat context, including
  for chats that were not opened on the phone
- **AND** the schedule SHALL survive a Bridge restart and share the manual
  Retry receipt so a failed turn is dispatched at most once
- **AND** an interrupted turn, a different failure, changed source or writer,
  an archived chat or an uncertain dispatch SHALL stop that chain; a known
  refusal before dispatch MAY be retried after the same deadline
- **AND** disabling the setting SHALL close automatic dispatch admission while
  the manual Retry remains available for an eligible failed turn

#### Scenario: Read a retry receipt after the latest turn changes
- **WHEN** a paired device repeats Retry for a failed turn with an existing
  accepted or uncertain receipt in the current source
- **THEN** the BFF SHALL return that receipt without dispatching a continuation

### Requirement: Inspect individual activity on demand
Completed and running tool activity SHALL initially use compact rows. Explicitly
opening a row SHALL request only that tool's bounded command and readable output,
with actual status, copy controls and honest missing-source or truncation state.
The detail response SHALL fit 64 KiB. Arbitrary tool arguments and raw reasoning
SHALL NOT be projected. Android SHALL keep at most four details in memory for
60 seconds and SHALL NOT persist tool outputs in saved state.

#### Scenario: Open a terminal command
- **WHEN** the user expands a tool row inside the Activity group
- **THEN** the app requests its exact chat, turn and item identity, renders the
  available command and output in bounded scroll areas, and offers copying.

#### Scenario: Switch chats while detail is loading
- **WHEN** a detail request completes after the user changes chat or account
- **THEN** it does not appear in the new chat or repopulate a cleared cache.

### Requirement: Compact Remote conversation presentation
Android SHALL provide a black dark-theme conversation canvas, compact floating
navigation, readable assistant paragraphs and a single-row idle composer. Context
choices SHALL remain reachable without a permanently expanded model control row.

#### Scenario: Read with an empty draft
- **WHEN** the keyboard is hidden and no attachments or selected plugin chips need space
- **THEN** the composer uses a compact pill and the current chat remains readable.

### Requirement: Multiple explicit file selection
The document picker SHALL permit several files in one selection. Existing count,
byte, upload and identity limits SHALL apply to the entire selected batch.

#### Scenario: Select two files at once
- **WHEN** the user confirms two eligible documents in one picker interaction
- **THEN** both appear in the intended draft and upload through the existing
  authenticated path without automatically sending a message.

### Requirement: Actionable dictation recovery
Native dictation SHALL distinguish microphone permission, capture availability,
server capability and transcription failures while preserving the editable draft.
It SHALL not require a configured Android speech recognition provider.

#### Scenario: Recognition provider cannot handle speech
- **WHEN** an Android recognition provider is missing or cannot run
- **THEN** direct microphone capture and server transcription remain available,
  subject to microphone permission, capture support and an authorized server.

#### Scenario: Transcription cannot finish
- **WHEN** the server fails to transcribe a completed recording
- **THEN** the app preserves the draft, releases the microphone and offers explicit
  Retry of the retained recording or Discard without silently replaying audio.

### Requirement: System-language voice presentation
The native client SHALL select app-owned voice phase labels, recovery actions,
accessibility descriptions and presentation errors using Android resources and
the system locale, with complete English defaults and Russian alternatives.
Dynamic variables, conditional labels and interpolated descriptions SHALL remain
within the localization regression gate. Protocol sentinels and source/user/model/
plugin/transcript content SHALL retain their original values.

#### Scenario: Localized retained transcription recovery
- **WHEN** RU, EN or an unsupported locale records audio, observes a retryable transcription error and retries
- **THEN** descriptions and actions use Russian or default English consistently; retry retains PCM and operation identity, and retry/discard/dismiss preserve the independent draft without sending a message.

#### Scenario: Edit before inserting a retained transcript
- **WHEN** a returned transcript would exceed the editable draft limit and the user shortens the draft before retrying insertion
- **THEN** the localized insertion action uses the retained transcript without another transcription request, preserves exact source text and sends nothing.

### Requirement: Explicit private extraction exclusions
The client SHALL explicitly exclude private app storage from Android 12+ cloud
backup and device transfer, retaining the existing backup prohibition, no-backup/
cache placement, Keystore alias and signed-update data continuity.

#### Scenario: Inspect the installed extraction policy
- **WHEN** the distribution APK is inspected on supported Android versions
- **THEN** backup remains disabled and declared modern cloud/device extraction rules exclude app-owned private storage without deleting or migrating existing state.

### Requirement: Published current work and participants
The native conversation SHALL show the bounded source-published current progress
and named participants from verified current-turn events. Selecting a participant
SHALL open its source-linked session and preserve the parent reading position.
Raw reasoning and invented participant status SHALL never be displayed.

#### Scenario: Observe delegated work
- **WHEN** the source publishes a step and direct participant events
- **THEN** the phone shows the step and tappable named participants inline.

#### Scenario: Upgrade a cached activity projection
- **WHEN** an older APK saved an activity revision but discarded newer fields
- **THEN** the upgraded client requests the complete projection before trusting
  that revision, while preserving the older snapshot for offline display.

#### Scenario: Type with an expanded queue
- **WHEN** the keyboard opens while the queue and current work are visible
- **THEN** the full composer send target remains available above the keyboard and
  auxiliary content stays below the floating header within the available height.

### Requirement: Direct recorded dictation
Dictation SHALL capture microphone audio without requiring an Android speech
recognition provider. The native UI SHALL distinguish recording from transcription,
offer explicit Finish and Cancel, and insert the result into the original editable
draft or question answer without sending a message.

#### Scenario: Microphone allowed but recognizer unavailable
- **WHEN** microphone access is granted and the phone recognition provider cannot run
- **THEN** the app can still capture bounded audio and request server transcription.

#### Scenario: Finish twice
- **WHEN** the user presses Finish repeatedly
- **THEN** capture stops once and only one transcription operation is initiated.

#### Scenario: Leave the dictation target
- **WHEN** the user cancels, closes the target editor, or changes chat, connection or account
- **THEN** recording resources and retained audio are released and late text is not inserted.

#### Scenario: Retry transcription
- **WHEN** transcription fails while the target remains current, including while the app is backgrounded
- **THEN** the draft remains intact and explicit Retry uses the same retained recording,
  while Discard releases it without starting another request.

#### Scenario: Rapidly restart capture
- **WHEN** a user cancels one recording and immediately starts another
- **THEN** the second capture waits until the previous microphone resource is released.

#### Scenario: Transcript exceeds remaining draft capacity
- **WHEN** the combined transcript and existing draft exceed the draft or answer limit
- **THEN** the original text remains unchanged, the transcript is retained in memory,
  and the user can shorten the draft and insert it without another transcription call.

#### Scenario: Speech continues beyond one minute
- **WHEN** measured audio contains speech during a recording longer than sixty seconds
- **THEN** capture and its measured waveform continue without an elapsed-time cutoff
- **AND** audio uses private temporary storage with bounded upload parts rather than growing heap usage.

#### Scenario: One full minute of continuous silence
- **WHEN** sixty seconds of consecutive measured near-silence follow the last non-silent audio
- **THEN** capture stops with a visible completed-recording notice and no automatic send
- **AND** quiet speech resets the silence interval and missing samples do not count as silence.

#### Scenario: Long recording transcription fails partway through
- **WHEN** a later bounded audio part fails transcription
- **THEN** the original draft stays unchanged and explicit Retry reuses successful part text and stable part IDs
- **AND** completion, cancellation or target change releases private audio and rejects late results.

### Requirement: Dictation across saved servers
Android SHALL check the current sign-in and transcription support for every saved
PC using its existing pairing. The Audio transcription providers section SHALL
list confirmed sources and reachable older Bridges advertising dictation. Users
SHALL be able to manage one independent OpenAI-compatible provider there.
Android SHALL prefer confirmed sources, with the selected PC first among them.
The original editor SHALL retain its send authority.

#### Scenario: Another saved PC can transcribe
- **WHEN** the current PC lacks dictation and another paired PC confirms availability
- **THEN** Android routes recorded audio to that paired PC and inserts the transcript into the original draft.

#### Scenario: Manage an independent provider
- **WHEN** the user opens the Audio transcription providers section with no saved PCs,
  while PC checks are pending, or while a saved PC can transcribe
- **THEN** the user can add, edit or remove the independent HTTPS provider with a model and optional encrypted API key.
- **AND** PC entries appear only for confirmed sources and reachable older Bridges advertising dictation.

#### Scenario: Enter a provider address
- **WHEN** the user enters a host, an HTTPS `/v1` base URL, or the full HTTPS transcription route
- **THEN** the app infers HTTPS for an address supplied without a scheme and adds any missing parts of `/v1/audio/transcriptions`.
- **AND** an existing reverse-proxy path prefix is preserved.

#### Scenario: Refresh PC provider availability
- **WHEN** PCs are saved, including when none of their rows are visible in the provider list
- **THEN** the section offers a separate refresh control to check their dictation availability again.
- **AND** the control is disabled during an active check.

#### Scenario: No saved PC can transcribe
- **WHEN** all saved PCs confirm dictation is unavailable
- **THEN** Android uses the configured endpoint for bounded multipart audio only, with its encrypted device-local API key when configured.
- **AND** a missing provider prompts the user to configure one without modifying the draft.

#### Scenario: A server cannot confirm its status
- **WHEN** a status check fails or times out
- **THEN** the server's eligibility remains unverified and the failed check does not authorize fallback.
- **AND** a reachable older Bridge advertising dictation remains usable with its legacy status indicated, below confirmed sources.

#### Scenario: A chosen source fails after dispatch
- **WHEN** a request fails after a recording has selected a source
- **THEN** the recording does not automatically move to another destination or replay there.
- **AND** an explicit Retry uses the same source and resumes from the first unsuccessful part.

### Requirement: Background recorded dictation
Android SHALL keep a microphone foreground service active during user-initiated capture.
When Android allows notifications, the app SHALL show an ongoing recording
notification with actions to return to the app or stop and transcribe.

#### Scenario: Switch apps while dictating
- **WHEN** the user opens Recents, goes Home or switches apps during a recording
  while its editor remains current
- **THEN** capture continues and preserves the original draft target.
- **AND** Stop in the recording notification ends capture and requests
  transcription for that target without sending a message.

### Requirement: Source-linked message attachments
Mobile SHALL show the actual user text and source-proven attachment cards for
messages sent from Desktop and Mobile. Images SHALL have bounded native previews;
files SHALL have an explicit Open action. Generated transport wrappers SHALL NOT
be presented as the request when their matching attachment structure is verified.

#### Scenario: Desktop clipboard image and short request
- **WHEN** a user message contains a verified file wrapper, a local image part and
  the user's short request
- **THEN** Mobile shows that request and an image card, without generated headings
  or a raw PC path in the bubble.

#### Scenario: Literal Markdown resembles a file wrapper
- **WHEN** the user writes similar headings without matching attachment evidence
- **THEN** their text remains unchanged.

#### Scenario: Source file is unavailable
- **WHEN** the source file is missing or unavailable
- **THEN** its card remains visible and reports the specific unavailable state.

#### Scenario: Open a preview through the attachment download stream
- **WHEN** Android requests a preview of a source-backed attachment
- **THEN** it reads the authenticated name and size before requesting any bytes.
- **AND** if the size fits the Android viewer budget of 20 MiB for ordinary files
  or 8 MiB for native images and visualization documents, it reads the exact
  original through the same stream used to save a file and determines its preview
  type locally.
- **AND** closing or replacing an ordinary-file preview cancels its pending read.
- **AND** if a user-selected file exceeds that budget, Android opens the full
  download confirmation with the verified metadata. No file body is fetched
  until the user confirms a system download or selects a custom destination.

#### Scenario: Save a file from a chat link to the phone
- **WHEN** the user selects Download for an available source-backed file
- **THEN** on Android 10 and newer the app obtains a short-lived PC credential
  restricted to that exact attachment and queues Android's DownloadManager
  to save it to Downloads. Android owns progress, completion and the download
  after the user leaves the conversation or backgrounds the app.
- **AND** the ticket binds the authorized device, source, name and size.
  The PC rejects a ticket if its device is revoked or the file name or size changes.
  Concurrent transfer saturation returns a retryable response to Android.
  An expired ticket or a server restart may require a new download.
- **AND** an older PC server or Android version offers the document picker
  flow, and public web links use the system browser as before.

#### Scenario: Save a file to a chosen location
- **WHEN** the user selects Save as for an available source-backed file
- **THEN** the app shows the name and actual size for confirmation before
  opening the Android system destination picker.
- **AND** after confirmation and destination selection it streams the exact
  file bytes using the source name and extension, without the preview size limit.
- **AND** cancelling either prompt consumes no file body, changes to the
  confirmed size require fresh consent, obsolete selections cannot supply bytes,
  and a failed save does not report success.

#### Scenario: Track a custom-destination file save in Android notifications
- **WHEN** Android allows notifications and a chat file starts saving to the
  chosen destination
- **THEN** a silent notification shows the filename and the progress of writing
  the confirmed bytes.
- **AND** the same notification reports success only after the destination
  closes successfully, or reports failure or interruption if the save stops.
- **AND** dismissing the destination picker starts no notification, and
  Android notification restrictions do not block saving the file.

#### Scenario: Open a Windows workspace link with a slash before its drive
- **WHEN** an assistant message links to a file in the source session workspace
  using a Windows drive path such as `/C:/workspace/artifacts/update.apk`
- **THEN** Mobile offers the same file actions as for `C:/workspace/artifacts/update.apk`.
- **AND** Copy path retains the exact link text and the existing workspace and
  protected-path checks apply to the resolved file.

#### Scenario: Recreate the Activity while choosing a download destination
- **WHEN** the Activity or its saved composition is recreated with a document
  picker request outstanding
- **THEN** the confirmed request retains its serializable source identity and is
  consumed at most once using current actions; a retired or unrestorable owner
  produces explicit cancellation feedback and writes no bytes.

#### Scenario: Download an assistant output file citation
- **WHEN** an assistant message publishes a supported `codex-file-citation`
  directive for a file in its source session workspace
- **THEN** Mobile shows a filename link with the existing preview and Download
  actions instead of raw directive syntax.
- **AND** spaces, Unicode and literal URI punctuation in the filename preserve
  the exact source file and downloaded bytes.
- **AND** the existing exact-item authorization and protected-path checks apply;
  user-authored text, code examples and malformed directives remain literal.

#### Scenario: Open a source-backed visualization
- **WHEN** an assistant publishes a standalone Codex visualization for an
  HTML file in the source thread's dated visualization directory
- **THEN** the PC server projects an opaque openable link for that item.
  Both the default and wide layouts use the same attachment routes.
- **AND** an optional string title is accepted without changing the source
  filename, attachment identity or file authorization.
- **AND** Android presents a labeled preview button that opens a local viewer.
- **AND** the viewer supports locally supplied visualization controls in a
  frame isolated from app credentials and external resources.
- **AND** Download saves the original HTML bytes.

#### Scenario: Open a screenshot linked from an assistant message
- **WHEN** the assistant links to a supported screenshot directly inside the
  source thread's dated visualization directory outside the workspace
- **THEN** the original Markdown label opens preview and download actions.
- **AND** the server rechecks the exact source item, thread, directory, file
  identity and image signature before serving the attachment.
- **AND** literal examples, other threads, linked files and unrelated private
  state do not grant access.

#### Scenario: Preview plain text within the display limit
- **WHEN** Android opens a plain-text file within its attachment preview budget
- **THEN** it displays up to 65,536 UTF-16 code units without splitting a
  surrogate pair and marks the preview when content was omitted.
- **AND** opening in another app or saving uses the complete original.

#### Scenario: Read and search a Markdown attachment
- **WHEN** an authorized Markdown attachment within the 20 MiB preview budget
  is opened and decodes as UTF-8 text
- **THEN** Android offers a formatted preview and the Markdown source,
  including for files served as generic binary media. It prepares formatting
  automatically through 5 MiB.
- **AND** both modes initially show up to 128,000 UTF-16 code units without
  splitting a surrogate pair. Android identifies shortened content and offers
  an explicit action to load and search the full source locally.
- **AND** case-insensitive search highlights matches in the selected mode and
  navigates between them, and the formatted view can jump to a heading.
- **AND** the viewer can copy the full source through 512 KiB. It renders locally using the
  existing text and link policy, without fetching document resources.
- **AND** documents outside the native formatting bounds can still use
  source view when decodable. Unsupported previews retain original export.

#### Scenario: Request formatting of a large Markdown attachment
- **WHEN** the UTF-8 attachment exceeds 5 MiB and fits in the preview budget
- **THEN** Android opens the searchable source excerpt and offers the Preview
  mode and access to the full source.
- **AND** selecting Preview prepares formatting in the background while the
  source remains readable, then shows the result if Preview is still selected.
- **AND** the reader can return to source and the app reuses completed
  formatting for this opened file.

#### Scenario: Explicitly run an interactive preview of a linked HTML file
- **WHEN** a reader opens an ordinary file from a server-authorized link
- **THEN** the file preview starts with scripts disabled.
- **AND** Android offers a separate interactive preview button only for an
  openable `.html` or `.htm` file with a nonempty `text/html` or
  `application/octet-stream` response of at most 8 MiB.
- **AND** only tapping that button runs local controls in the isolated
  visualization viewer with external resources blocked.
- **AND** system Back restores the file preview. Reopening the file starts
  with scripts disabled again. Download preserves the original bytes.

#### Scenario: Refresh a saved projection that lacks media metadata
- **WHEN** saved history or timeline data predates the current attachment or
  viewed-image projection
- **THEN** Android preserves readable offline text, pairing and drafts and
  requests a full projection before trusting its revision.

### Requirement: Source viewed-image activity
Native imageView items SHALL remain activity events in source order. Android
SHALL offer a compact disclosure, an on-demand thumbnail below it and an
explicit native preview. It SHALL keep opaque source identity and bounded
authenticated media reads without exposing raw paths or adding chat messages.

#### Scenario: Expand a viewed image
- **WHEN** the user expands its source activity row and taps the thumbnail
- **THEN** the exact authenticated item and attachment open in the native
  preview and the chat and draft stay in place.

#### Scenario: Image source is missing or unsupported
- **WHEN** the image is missing or outside supported storage or media bounds
- **THEN** the row remains readable and preview offers explicit retry without
  reading another attachment, arbitrary path or remote URL.

### Requirement: Reviewed public dependency admission
Runtime dependency updates SHALL pin reviewed versions with registry integrity,
retain unrelated lock entries and existing contracts, and remove obsolete advisory
exceptions. Fresh checks SHALL disclose only public package coordinates and fail
closed on incomplete results. Reviewed version matches are not proof of an exploit.

#### Scenario: Replace reviewed vulnerable versions
- **WHEN** Ajv and the raw tokenizer are updated to reviewed fixed versions
- **THEN** the four obsolete exact advisory entries are removed, unrelated secret exceptions remain unchanged and fresh public package checks report no matching advisories.

#### Scenario: Upgrade a dependency API
- **WHEN** a new tokenizer factory changes its Node stream API
- **THEN** the adapter preserves byte-mode writes, original projection bounds and existing serialized rich-input/Android journeys before delivery.
