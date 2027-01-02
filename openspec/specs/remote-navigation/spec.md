# remote-navigation Specification

## Purpose
Provide familiar native navigation, explicit project membership and bounded
source activity while preserving the existing Desktop owner's control.

## Requirements

### Requirement: Unified Android conversation navigation

Android SHALL open Chats with All selected on normal launch. The active
conversation's title SHALL open the same list over its existing view. The
header SHALL group Scheduled tasks and Projects before the title, then Search
and Settings after it. The list SHALL retain an accessible New chat action,
including on empty lists and in search. Pairing, deep links, notifications and
foreground resume SHALL retain their established destinations.

#### Scenario: Scan chats across saved PCs
- **WHEN** Chats shows All
- **THEN** it shows priority chats once and up to ten other chats sorted by
  update time across reachable saved PCs. Local date sections can collapse.
- **AND** unavailable PCs remain visible with their state and healthy PCs
  remain usable. A scoped PC list provides full paging and avoids repeated PC
  labels. A sole paired PC opens its catalog without a filter strip.

#### Scenario: Enter Projects directly
- **WHEN** the user opens Projects from an explicit PC scope
- **THEN** Projects opens immediately on that PC, including while it is offline.
- **AND** from All, Projects chooses once using the newest valid update time in
  the available priority and recent summaries, with ties in saved order. If
  none has a timestamp, it uses the first available PC, then the first saved
  PC when all are offline. Late responses leave the selected scope intact.
- **AND** each PC retains its pinned projects, No project, empty folders and
  independent paging. Project name search is available above the list.

#### Scenario: Switch Codex accounts on the paired computer
- **WHEN** a user signs in to another identified Codex account on the same
  local App Server profile
- **THEN** the phone retains its pairing. The server retires the previous
  source generation and lists local chats available through the new source,
  including conversations created under earlier sign-ins.
- **AND** an active chat remains eligible for priority. The feed, project
  folders, search and ID lookup agree on visibility with or without the index.
  A chat absent from the new native listing cannot be restored by a cached row.
- **AND** on a managed shared profile that confirms the paired PC's Codex home,
  the browsing catalog explicitly lists all local providers. Dedicated
  provider-only profiles and unidentified accounts retain restricted listing.
  A change of source cannot replay commands or confer ownership of a thread.

#### Scenario: Switch between ChatGPT and an API-key provider on the paired computer

- **WHEN** the current managed shared App Server confirms the paired PC's
  Codex home, an accountless response, and its qualified local `codex-lb`
  route before and after the account read
- **THEN** Bridge SHALL follow that provider with the existing phone pairing,
  even when the profile still stores a prior OAuth sign-in.
- **AND** in managed account-following mode, the chat list, folders, search and
  exact lookup SHALL list local chats across all providers in that same profile.
  Every row requires membership in the current native catalog. A visible chat
  retains its existing provider and command authority.
- **AND** provider-bound commands remain in force. ChatGPT quota and dictation
  remain unavailable.
- **AND** returning to ChatGPT SHALL revalidate the active OAuth account.
  Every source switch SHALL invalidate outstanding authorization for the
  previous source, including when a previous account returns.
- **AND** Bridge SHALL reject an unknown provider, another Codex home or a
  route that changes during verification without trying OAuth as a fallback.

#### Scenario: Search loaded rows or the full catalog
- **WHEN** a query is entered
- **THEN** the phone immediately filters its loaded rows, matching titles,
  projects, scheduled task labels and applicable PC names before the ten-row
  limit. The query stays when the user selects a PC.
- **AND** a PC or exact folder scope exposes full catalog search for a nonblank
  query even when loaded matches exist. Selecting it or submitting with the
  keyboard searches that scope with independent continuation and no transcript
  reads. The phone distinguishes incomplete, unsupported and offline results
  and reports zero results only after exhaustion.
- **AND** the server returns verified matches from the first matching page
  without waiting for older pages to fill ten slots. Continuations preserve
  any buffered matches and scan the remaining visible local interactive
  chats. A missing project assignment for an unrelated chat does not delay a
  title or task match when no eligible project name can match the query.
- **AND** edits, clearing, cancellation and scope changes prevent late remote
  replies from replacing loaded matches. Opening a result selects its saved
  connection and exact chat. Back restores its results and list position.

#### Scenario: Inspect navigation over an existing conversation
- **WHEN** the user browses a PC, Projects or a folder over an active chat
- **THEN** browsing acquires no writer and leaves the conversation, scroll
  position and unsent text intact. Back closes the top layer and restores the
  originating scope, query, expansion and scroll. Activity updates never
  change the selected route.

#### Scenario: Distinguish loaded results from a complete search
- **WHEN** a chat has a saved project label without a confirmed project ID
- **THEN** local project-name filtering ignores that label and still matches
  the chat title and scheduled-task label independently.
- **AND** an empty result names the loaded list, the whole PC or the whole
  folder as appropriate. Only a complete, settled remote search can report
  that the entire scope contains no matches.

#### Scenario: Open Settings from Chats
- **WHEN** the user opens Settings
- **THEN** Notifications starts expanded. Another section collapses the
  previous one. Search and shortcuts use the same controls as the detail
  pages. Opening another PC's settings preserves the active chat computer.

#### Scenario: Navigate with theme, large text and TalkBack
- **WHEN** Chats, Projects, Settings or search opens
- **THEN** system insets, theme colors, accessibility labels and touch targets
  remain usable at large text sizes. The last row scrolls clear of the 56 dp
  New chat action.

### Requirement: Verified Android update preload

Android SHALL check the configured GitHub release channel and enable
preloading by default. A separate setting SHALL disable automatic downloads
while preserving foreground discovery and manual checks. These settings
SHALL apply across computers and preserve existing opt-outs.

#### Scenario: An update becomes ready while away
- **WHEN** a background check finds a newer published APK for this application
- **THEN** it checks both the release checksum and the downloaded bytes, Android package, version code and signing identity before advertising installation
- **AND** the app shows the version, an install action and a dismiss action on entry without starting an installer in the background.

#### Scenario: A user defers installation
- **WHEN** the user closes the notice or cancels Android confirmation
- **THEN** the app retains the verified download for another visit, including offline use
- **AND** it rechecks the bytes and identity before use and rejects incomplete, stale or mismatched files.

#### Scenario: The user disables background downloads
- **WHEN** automatic checks remain enabled and a new release is found
- **THEN** Android offers a manual download and leaves installation to an explicit action and Android confirmation.

### Requirement: Scheduled conversations stay on their originating PC

Android SHALL group known runs by saved connection and task ID, keeping
priority, search and access to each original conversation. It SHALL expose
a per-PC task list and run history with the PC's time zone.

#### Scenario: Two machines use the same task name and ID
- **WHEN** a user expands one task and opens a run
- **THEN** only that PC's runs appear there and the selected chat opens on that PC
- **AND** unrelated chats and the previous draft remain available.

#### Scenario: Review and change a schedule
- **WHEN** the user confirms a schedule change for the selected PC
- **THEN** Desktop handles creation, editing, pause or resume for supported tasks
- **AND** stale revisions require a refresh and unknown outcomes never cause automatic replay.

#### Scenario: Start a one-off chat
- **WHEN** the user explicitly confirms a manual run of a supported local task
- **THEN** Android opens the acknowledged new chat with the task instructions on that PC
- **AND** the manual association is visible separately from scheduled executions without changing the schedule.

### Requirement: Semantic automatic chat titles
After the first acknowledged message to an empty default-named chat, the BFF
SHALL request a concise semantic title in the request's language through bounded
native ephemeral metadata generation. The result SHALL fit 60 characters and
SHALL NOT add a turn to the user's chat or delay its delivery acknowledgement.

#### Scenario: First text or attachment request
- **WHEN** an empty New chat accepts its first text, image or file message
- **THEN** metadata generation summarizes the request and available attachment
  names and updates only the unchanged automatic placeholder/default name.

#### Scenario: Naming fails or the user renames the chat
- **WHEN** generation fails, authority changes, or an explicit name replaces the
  placeholder while generation is pending
- **THEN** accepted input stays accepted, the current name is preserved and no
  message or uncertain metadata command is automatically replayed.

### Requirement: Rename the current chat
Android SHALL provide a localized Rename chat action in the current header menu.
The authenticated BFF SHALL use a source-bound, journaled native name mutation.
The same chat ID, project membership and message draft SHALL be retained.

#### Scenario: Rename and reopen
- **WHEN** a valid new name is saved through the header menu
- **THEN** the header and lists show it after reopening the same chat.

#### Scenario: Uncertain acknowledgement
- **WHEN** the client checks a saved rename request again
- **THEN** the BFF reuses its receipt and confirms an exact source name match
  without sending a second name mutation.

#### Scenario: Access expires after confirmed rename
- **WHEN** native acknowledgement and persisted-name verification succeed before
  the captured request token expires
- **THEN** the effect is durably accepted independently of response authorization;
  an authorized exact retry after refresh returns that result without another rename.

### Requirement: Server-native chat archiving

The authenticated PC API SHALL archive an exact chat through its native channel
using a source-bound operation ID and durable receipt. An archived result SHALL
require positive native archive-state confirmation. Archiving SHALL preserve
history, attachments, quiet exclusions and unrelated executions. Repeated or
uncertain operations SHALL NOT replay a potentially dispatched archive command.

#### Scenario: Archive a settled chat and retry its operation

- **WHEN** the chat has no active turn, input, goal, queued work or unresolved
  delivery and its native writer is released
- **THEN** the server archives it once, verifies native archived membership and
  absence from the unarchived catalog, and returns the saved result on an exact
  retry or after a server restart.
- **AND** both membership checks use the same PC history scope as the feed,
  including after a login change. Both lists select the exact ID and its native
  model provider regardless
  of folder size. A missing, partial or ambiguous match cannot authorize an
  archive.

#### Scenario: A writer or incomplete observation prevents safe archiving

- **WHEN** work is active, queues are incomplete, owner/archive state cannot be
  verified, or the verified owner's supported archive operation is unavailable
- **THEN** the server reports the concrete unavailable boundary without
  stopping or resuming another executor, changing a database directly, hiding
  the chat locally as success or falling back to UI automation.

#### Scenario: A settled chat retains a Desktop owner

- **WHEN** the exact Desktop owner is current and idle with complete empty queues,
  no pending input and an inactive goal
- **THEN** the server requests `set_thread_archived` through the documented local
  app-tools channel and requires an exact thread acknowledgement plus positive
  native archive-state confirmation.
- **AND** owner, source or device changes before dispatch refuse the operation.
- **AND** in installed shared mode, archive readiness and dispatch use the
  verified shared Desktop process's app-tools endpoint when other Desktop
  processes offer their own endpoints.

#### Scenario: Both app servers have unloaded a settled chat

- **WHEN** the Desktop follower connection is absent and fresh native and local
  Desktop app-tools observations report the same terminal chat unloaded with
  complete empty queues and an inactive goal
- **THEN** the server repeats readiness and requests `thread/archive` on the
  managed app server, requiring affirmative native archived membership and
  unarchived absence.
- **AND** a foreign writer that acquires the chat before dispatch causes a
  known refusal. A tracked idle Bridge writer may finish its normal release
  using the same archive operation ID.

#### Scenario: Desktop removes its documented archive operation

- **WHEN** the authenticated app-tools channel explicitly reports that
  `set_thread_archived` is unsupported
- **THEN** the server returns the existing `desktop_incompatible` error with
  `requiredAction: adapt_pc_server` and preserves that known refusal on retries.

#### Scenario: The archive acknowledgement is lost

- **WHEN** native dispatch may have occurred but the result is uncertain
- **THEN** a subsequent same-operation check reads the actual archive state and
  confirms only positive matching evidence, without dispatching another archive.

#### Scenario: Archive races a native writer for the same chat

- **WHEN** archive and a Bridge send, queue, goal, consent or retry mutation overlap
- **THEN** a shared same-chat exclusion prevents their native commands from
  overlapping through archive acknowledgement and catalog verification.
- **AND** a writer that already holds the chat prevents archive, an archive
  holder refuses a new writer before its first command, and other chats remain
  independent in both observation modes and for Desktop-routed Bridge commands.

### Requirement: Search within the selected conversation

Android SHALL offer case-insensitive message search and both directions of
navigation among standalone user requests. A match identifies a message in
one selected conversation. Search SHALL leave the draft and closed work
groups untouched and SHALL NOT send or repeat a command.

#### Scenario: Find an earlier message

- **WHEN** the reader searches the selected chat for text
- **THEN** the newest matching standalone user or assistant message is
  highlighted, with previous and next actions in conversation order.
  Multiple occurrences in one message give one destination.
- **AND** gaps require bounded read-only root and turn paging. Stopping at
  a limit, cancellation or a failed read cannot establish absence. A stale
  result cannot move another chat. The query stays on the device.

#### Scenario: Follow the user's requests

- **WHEN** the reader moves to an older or newer request
- **THEN** the nearest standalone request in that direction is selected,
  skipping question-only replies, without wrapping at the ends.

### Requirement: Separate progress from synchronization

Android SHALL distinguish the last observed agent step from the most recent
successful status read and show elapsed time only for a matching active turn
with a valid time reference.

#### Scenario: Confirm an unchanged step and then lose contact

- **WHEN** a successful unchanged read is followed by a failed status refresh
- **THEN** the confirmation advances without manufacturing a new agent step.
  The last known phase is not presented as live or completed. The compact
  recovery surface identifies the failing read and shows the previous
  confirmation when available. Recovery uses the existing read-only retry.

### Requirement: Explicit project navigation
The BFF SHALL expose authenticated bounded project metadata and filtered chat pages
using explicit source membership. Android SHALL offer projects and projectless
chats separately from its compact recent-chat switcher.

#### Scenario: Switch between recent chats with project membership
- **WHEN** the server returns a project name for a recent chat
- **THEN** the switcher shows its project name and includes it in chat search.

#### Scenario: Create a chat in No project
- **WHEN** the user opens No project with chat creation available
- **THEN** the folder offers New chat even when it contains no chats.
- **AND** a successful explicit projectless creation appears in that folder
  after a fresh read or restart, without requiring a project or directory match.

#### Scenario: Open a mobile-created chat in Desktop
- **WHEN** the Bridge has confirmed a new chat or explicit branch on its
  fallback server, and no work is running or queued there
- **THEN** it releases its own subscription so Desktop can open the saved chat
  by its original ID. The Desktop project assignment remains discoverable.

#### Scenario: Open a project with older chats
- **WHEN** a user selects a project not represented in the first recent page
- **THEN** the client loads that project's chats through a bounded server filter
  and can request subsequent pages without inventing membership from a directory.

#### Scenario: A selected project no longer exists under its saved ID
- **WHEN** a named project chat request for the current server and current
  selection returns HTTP 404 with `project_unavailable`
- **THEN** the client clears that folder selection and refreshes the catalog of
  that server so the user can choose a current project.
- **AND** a response from a previous server or selection cannot replace the
  current view. The account, pairing, drafts, and pending operations are retained.
- **AND** a temporary project read failure stays in the selected folder and can
  be retried there.

#### Scenario: A pending Desktop assignment cannot reach its coordinator
- **WHEN** a pending chat's Desktop project lookup or availability publication
  fails with a retryable Desktop unavailability
- **THEN** the worker retains that chat's durable intent and continues processing
  later eligible intents within the same bounded scan under current authority.
- **AND** it preserves the original operation identity and dispatch fences.

#### Scenario: Project metadata is unavailable
- **WHEN** the source cannot supply explicit project metadata
- **THEN** the client shows an unavailable/retry state rather than an empty success.

#### Scenario: Desktop has migrated its local profile to SQLite
- **WHEN** a chat has no native project and the current profile stores a
  local assignment in SQLite alongside an older JSON snapshot
- **THEN** the recent list, project folder and new chat action use the same
  exact local assignment and host mapping without requiring a running Desktop.
- **AND** an unreadable database cannot restore an older assignment or
  authorize a projectless creation. A profile without SQLite still uses JSON.

#### Scenario: The Desktop profile omits saved chat assignments
- **WHEN** the readable Desktop profile exposes its local projects object and omits
  `thread-project-assignments`, and the local Desktop tools can supply a complete
  project catalog and chat history
- **THEN** the BFF can use the same Desktop project identifiers for browsing and
  for loading a named folder, including when the native App Server uses different
  project identifiers.
- **AND** the BFF joins Desktop assignments by exact native chat ID. Existing
  explicit assignments retain precedence. Unknown chat membership remains unknown.
- **AND** the general chat list supplies the same verified project ID and label
  as the named folder, so the chat header and recent-chat picker display the
  same project when opened from either list.
- **AND** an unavailable or incomplete Desktop snapshot leaves the bounded native
  project list usable when it is available. A folder with unverified membership
  reports it as unavailable.

#### Scenario: Desktop migrates project IDs before thread assignments
- **WHEN** the native project catalog uses new IDs while saved thread memberships
  retain legacy IDs and native thread metadata has no project ID
- **THEN** the BFF resolves memberships through Desktop's explicit migration map
  for the local Codex home, ignoring other hosts and deleted projects
- **AND** every filtered chat page retains exact membership without using names or cwd.

#### Scenario: Create a chat in an explicitly linked Desktop project
- **WHEN** the user selects a current local Desktop project and the PC can
  verify its unique explicit link to an App Server project and that project's roots
- **THEN** the Bridge creates an empty chat with the verified native project ID
  and returns the public project ID selected by the user.
- **AND** the Bridge records the Desktop assignment intent durably for its
  existing post-first-turn synchronization, with exact readback and no replay
  after an uncertain dispatch.
- **AND** missing or ambiguous identity evidence stops creation before native
  dispatch. The selected project remains browsable when its membership is known.

#### Scenario: Create a chat with a confirmed signed-out local Desktop
- **WHEN** the verified shared `codex-lb` source has no OpenAI account and the
  current local Desktop confirms the signed-out profile and the exact linked project
- **THEN** the Bridge can create the empty project chat and retain its Desktop
  assignment intent across the first turn.
- **AND** a different Desktop owner or an unverifiable link stops synchronization
  before a membership write.

#### Scenario: Desktop history has a project assignment missing from native metadata
- **WHEN** authenticated local Desktop history reports a project ID for an exact
  local Codex chat and the native catalog can resolve that ID
- **THEN** the BFF can display the matching project in the recent switcher and
  include the chat in its project folder.
- **AND** explicit projectless membership and existing source assignments retain
  precedence. Unavailable Desktop history leaves the existing source data usable.
- **AND** a shared App Server configuration retains this read-only metadata
  source while selecting native turn observations and commands.

#### Scenario: An incomplete Desktop history scan obscures a visible chat's project
- **WHEN** a whole-history read fails to complete through one verified caller
- **THEN** the Bridge tries the next verified caller within the existing deadline.
- **AND** if the complete history is unavailable, the recent and priority lists
  can recover a project from a fresh exact Desktop assignment for one of the
  three newest unresolved interactive chats within that same deadline.
- **AND** persisted assignments, explicit projectless membership and native
  project IDs retain precedence. An exact fallback cannot supply a complete
  folder snapshot or authorize a membership write.

#### Scenario: A previously resolved project survives a restart or Desktop timeout
- **WHEN** the current owner, account, profile and project map are verified
  and a visible native chat temporarily lacks fresh membership
- **THEN** the server may show the saved label without asserting a project ID.
- **AND** an unknown chat cannot appear as confirmed projectless or authorize
  creation. An unreadable profile or different account cannot use the saved label.

#### Scenario: Project membership changes outside the phone
- **WHEN** an archive, restoration, deletion, project change or history revert
  arrives through the native connection or a later indexed reconciliation
- **THEN** the server invalidates stale list results and fences older work.
- **AND** archived or deleted IDs cannot enter a list from cache. A restored
  chat is checked again. A revert alone preserves the chat.
- **AND** bounded private SQLite storage retains at most 10,000 chat bindings
  across at most four profiles, removes entries unseen for 90 days and caps
  the database at 8 MiB. Loss of cache storage leaves native reading available.

#### Scenario: A folder is opened after the membership cache expires
- **WHEN** a current chat catalog is available for that account and PC
- **THEN** opening a folder, the recent feed or full search uses the same
  verified generation. The request does not scan every native page again.
- **AND** notifications update changed IDs. A reconnect, a missed update
  or an interrupted delta requires reconciliation. An interrupted scan
  cannot retire absent rows or restore a known archived or deleted chat.
- **AND** the bounded SQLite catalog stores explicit chat names and metadata
  without previews, messages or live activity. A restart head is rechecked
  against the current native listing and marked as refreshing.

#### Scenario: Concurrent folders overlap with background observation
- **WHEN** catalog, activity and push reads overlap on a shared native source
- **THEN** the server reuses observed phases within the page, bounds background
  work across readers and reserves capacity for account verification.
- **AND** if a read-only account check is refused locally twice for lack of
  capacity, that request fails with retryable `503 source_busy`. The server
  preserves the last verified generation for independently verified requests.
- **AND** an account change, disconnection or failed authentication still
  retires the old source. A login command cannot be replayed by this retry.

#### Scenario: An older chat changes while the phone displays a folder
- **WHEN** the current server publishes a changed generation
- **THEN** Android refreshes the visible scope using fresh cursors, preserves
  the scroll position and distinguishes provisional rows from a confirmed
  empty list. A provisional omission cannot retire a selection or pin.
- **AND** an expired cursor can restart the window once. A late reply for
  another connection, query or folder cannot replace the current window.

#### Scenario: The source changes during the first catalog read
- **WHEN** a first-page GET for the feed, a folder or a search returns
  retryable `409 source_changed` and the read is still active
- **THEN** Android retries that GET once with the same connection and query
  and without a prior revision. Cancellation suppresses the retry.
- **AND** this recovery does not repeat a cursor request or a command.

#### Scenario: A saved PC is slow while another PC changes
- **WHEN** the Android chat switcher is visible
- **THEN** each saved PC refreshes independently within a shared concurrency limit.
- **AND** visible older rows, folders, searches, pins and the selected header
  reconcile within their original connection. A stale response cannot override
  a newer update. Refresh preserves the user's scroll position.

#### Scenario: Continue a folder after opening more than five pages
- **WHEN** the server reissues an indexed first-page cursor at the same
  current revision after the user has read six pages
- **THEN** the phone retains its position and the next tap loads page seven.
- **AND** a changed generation uses fresh cursors. The five-page background
  budget does not force the user to request already visible rows again.
  Expiry permits one restart to the explicitly requested depth.

#### Scenario: Recover a catalog independently of a transcript
- **WHEN** the PC is busy, denies access or explicitly revokes a phone
- **THEN** the feed and search identify the cause separately from a network
  outage. Only confirmed revocation or a changed identity prompts pairing.
- **AND** a failed history read alone cannot mark an available catalog offline.

#### Scenario: Ordinary changes arrive during failed synchronization
- **WHEN** a catalog synchronization has failed within the last 30 seconds
- **THEN** routine metadata events wait for the next full scan. Activity
  invalidations still work and membership changes and lost events immediately
  fence older generations and keep their reconciliation path.

#### Scenario: An ordinary Desktop is open alongside the shared Desktop
- **WHEN** more than one local Desktop exposes an app-tools endpoint and the
  Bridge can verify the shared launcher's current Desktop owner
- **THEN** project history and assignment synchronization use the endpoint
  whose live server process matches that owner.
- **AND** the mobile catalog displays the verified assignment and a new chat
  from the existing chat's menu inherits the same project.
- **AND** an unavailable or ambiguous owner cannot authorize a project write
  or a projectless creation from a chat whose membership is unknown.

#### Scenario: Find a project not yet loaded on the phone
- **WHEN** the user types part of a project's name in Projects
- **THEN** the server searches the complete bounded catalog case-insensitively
  before pagination and returns only matching projects
- **AND** the user can open a match and page through its chats without changing
  the current chat until a chat is selected.

#### Scenario: Change or clear the project search
- **WHEN** a search changes while an older request or page is pending
- **THEN** older results cannot replace the current search or its pagination
- **AND** search results cannot overwrite the saved unfiltered project catalog
- **AND** clearing the query restores browsing all projects.

### Requirement: Familiar composer and navigation
Android SHALL put device settings in full navigation, keep the conversation header
compact, expose named selected plugins and offer model/effort in a combined picker.
The same editable draft SHALL survive expanding/collapsing and opening menus.

#### Scenario: Select plugins while drafting
- **WHEN** a user searches and selects enabled plugins
- **THEN** selected names remain visible and individually removable without sending.

### Requirement: Copy the selected session's details
The conversation menu SHALL copy the selected session's exact thread ID, its
Desktop deep link, and its source-reported working directory as separate actions.
The same menu SHALL be available in a read-only child session. ID and link copies
SHALL use the current selection without making a network request.

#### Scenario: Copy the directory of an opened child
- **WHEN** the user requests the working directory of an open subagent
- **THEN** the server reads only that child's authenticated native metadata and
  Android copies its exact path without deriving a value from the parent or project.
- **AND** an unavailable path or response from a retired selection leaves the
  clipboard unchanged.

### Requirement: Visible source activity
Android SHALL display current source activity and expand available bounded per-turn
reasoning summaries/tool status, including explicit truncation and failures.
Historical detail absent from summary reads SHALL NOT be fabricated or claimed
as fully available.
The BFF MUST NOT expose raw private reasoning content or infer thoughts.

#### Scenario: Observe an active tool operation
- **WHEN** the existing owner reports activity and available items change
- **THEN** the visible chat updates source summaries/status without starting,
  resuming, acquiring ownership or marking that chat read.

#### Scenario: Activity transport fails
- **WHEN** refresh fails after activity was displayed
- **THEN** shown content remains available with an honest stale/unavailable state.

#### Scenario: The selected row has a stale catalog phase
- **WHEN** current activity for the selected chat differs from its catalog row
- **THEN** every list uses that activity phase for the same chat, including idle
  and waiting transitions, while retaining the title, project and queue marker.
- **AND** a two-line title and enlarged text leave the status visible; cached
  activity or activity belonging to another selection cannot override a row.

#### Scenario: An unopened recent chat is active outside the Desktop observation
- **WHEN** the native recent-list row reports current activity and its Desktop
  observation is absent or unknown
- **THEN** the catalog preserves the native running, waiting or idle phase without
  requiring the user to open the chat or fetching its transcript.
- **AND** a known Desktop phase remains authoritative; an unavailable native phase
  stays unknown, and a catalog fallback never becomes a retained Desktop phase.
- **AND** subsequent recent-list refreshes reflect native completion and change
  the response revision when the visible phase changes.

#### Scenario: Active sessions arrive with the first catalog response
- **WHEN** the phone connects or refreshes its unfiltered catalog
- **THEN** the server discovers bounded loaded native sessions independently of
  recent pagination and acquires current Desktop observations before replying.
- **AND** every discovered running, waiting or queued session is in priority,
  including an older loaded session outside the first ten recent rows, without
  duplicates in recent or requiring selection, history, resume or writer access.
- **AND** subagent executions remain in the parent's child-session view, and
  process-local or bounded discovery retains honest observed coverage.

#### Scenario: A recent continuation contains an older copy of a loaded chat
- **WHEN** the exact loaded-thread read and a recent page contain the same chat
- **THEN** the catalog uses the phase from the exact loaded read when no current
  Desktop owner phase exists. A stale recent row cannot hide active work or
  leave a working indicator after completion.
- **AND** priority membership and the catalog revision reflect that phase, with
  the existing native continuation cursor and no duplicate rows.

#### Scenario: A login changes before the next direct recent page
- **WHEN** the phone continues a native recent page from a retired source
  while the catalog is warming up
- **THEN** the server returns `project_snapshot_expired` before forwarding
  the old cursor. The phone can restart at the first page.
- **AND** the paired server confirms loaded and external active rows
  against the current listing even with indexing disabled.

#### Scenario: A direct native observation has cached running activity
- **WHEN** the exact shared App Server read reports an older running chat is
  now idle
- **THEN** the unfiltered and project catalogs use its fresh native phase.
  A previously cached direct observation cannot keep it in active priority or
  suppress the matching recent row.

#### Scenario: The first catalog observation misses a separately owned Desktop session
- **WHEN** the Desktop history catalog reports a local Codex chat as active
  that has no confirmed activity in the current catalog response
- **THEN** bounded discovery confirms the exact chat through the paired native
  account and a current Desktop turn read before adding it to priority.
- **AND** stale, foreign or unavailable observations do not change membership or
  confer write access, and recent pagination keeps its native cursor.

#### Scenario: A previously observed Desktop owner disappears
- **WHEN** current discovery reports that the previous owner is absent
- **THEN** its retained phase and ownership cease to be authoritative, so current
  native activity is visible immediately and old running activity cannot stick.

#### Scenario: An idle separate Desktop session has a shared queued message
- **WHEN** the catalog confirms an idle local Desktop owner and a current native
  queue read validates a waiting row for the exact chat
- **THEN** the row carries the queue marker and joins unfiltered priority,
  with existing membership and pagination retained on filtered pages.
- **AND** only a currently validated native row supplies the native marker.
  Empty, malformed or unavailable reads preserve the legacy queue observation.

#### Scenario: An optional loaded chat cannot be read
- **WHEN** one loaded metadata read fails transiently or optional discovery exceeds its bounded deadline
- **THEN** independently acquired valid activity and the readable recent page remain available with observed coverage, without accepting malformed identities, excessive metadata or a changed source.

#### Scenario: A native project chat becomes active
- **WHEN** a recent chat with explicit native project membership moves into priority
- **THEN** its project metadata survives that promotion, while explicit Desktop assignment and projectless intent retain precedence.

#### Scenario: A project page opens before its chats are observed
- **WHEN** the client requests a project or projectless page without selecting its chats
- **THEN** the server acquires bounded fresh metadata and current Desktop activity for the returned rows; known Desktop authority takes precedence, native activity fills unknown authority and unavailable activity remains unknown.
- **AND** activity can change within the pinned membership snapshot without changing its membership or cursor, resuming a chat or acquiring a writer.

### Requirement: Explicit subagent session discovery
The BFF SHALL expose authenticated child-session metadata using audited explicit
parent relationships. A list SHALL fit 64 KiB, include honest status and indicate
bounded or unavailable source coverage. Ordinary agent-created chats SHALL NOT
be classified as subagents without an explicit parent relationship.

#### Scenario: Open the parent's subagents
- **WHEN** the user opens Subagents for a conversation
- **THEN** the app lists only its actual direct child sessions with source names
  and available status, without requesting every child's transcript.

#### Scenario: Child source cannot be read
- **WHEN** discovery fails or is unsupported
- **THEN** the app retains any displayed data as stale and offers a suitable
  unavailable/retry state rather than presenting a successful empty list.

### Requirement: Read-only child inspection and parent return
Android SHALL open a selected child's bounded history and preserve the parent
draft and reading position. Child inspection SHALL NOT execute commands, resume
or start work, acquire ownership or mark the child read. Back navigation SHALL
use at most four parent frames within eight MiB of encoded history and SHALL be
scoped to the stable host/device identity. A native login change SHALL NOT clear
the phone's host registration or compatible navigation state.

#### Scenario: Inspect and return while drafting
- **WHEN** the user opens a subagent and returns to its parent
- **THEN** the parent draft, selected chat and reading position remain intact.

#### Scenario: Account changes during child loading
- **WHEN** the native source changes while an old child request is pending
- **THEN** that request cannot replace the current transcript; the BFF rejects it
  with source_changed while the authorized phone retains its prior saved view.

#### Scenario: Phone changes server or registration
- **WHEN** the user changes the phone's BFF server or device registration
- **THEN** old responses cannot restore another host's parent navigation path.

#### Scenario: Reopen a selected child after process recreation
- **WHEN** compatible encrypted state contains a child and parent path
- **THEN** the app restores the child view and safe parent return while refreshing
  only bounded current snapshots, without persisting expanded history.

### Requirement: Saved PC server selection on Android

Android Settings SHALL show a card for each saved PC, including the active PC.
Opening a card SHALL leave the active workspace intact. Localized actions SHALL
add, activate and name PCs. The list SHALL support more than two PCs. Only the
active connection SHALL own open conversations and foreground actions. Android
SHALL restore the active connection and each connection's optional local name
after process recreation.

#### Scenario: Add and revisit PC servers

- **WHEN** a user already paired with one PC enrolls a second PC and then a third
- **THEN** all three have individual cards with the active PC indicated.
- **AND** inspecting an earlier PC keeps the active workspace, while explicitly
  activating it opens its own workspace without a new pairing code.

#### Scenario: Check a saved PC before opening its details

- **WHEN** the user opens Computers
- **THEN** each verified network status is shown before feature information and
  is based on the paired origin's PC server response, independently of the
  Codex application or the active chat selection.
- **AND** a card shows a dictation label only for confirmed support. Named PCs
  show their addresses in their details, while unnamed PCs use the address as
  their label.
- **AND** leaving Computers cancels its probes. Reading status does not start
  Codex, switch PCs, or change pairing or notification settings.

#### Scenario: An added server does not enroll

- **WHEN** adding a new PC is cancelled or its enrollment fails
- **THEN** every existing saved connection remains available with its own credentials and chat state.

#### Scenario: Enter an already saved server address

- **WHEN** an entered address resolves to an already saved origin
- **THEN** Android keeps one saved connection for that origin and can activate it without another enrollment request.

#### Scenario: Name a saved PC from Android Settings

- **WHEN** a user saves a display name for a paired PC
- **THEN** Settings, the server picker and chat source labels use that name.
- **AND** the saved origin, credentials, chats and exact operation journal remain
  associated with that same connection. Older saved profiles and profiles with a
  cleared name use their existing address label.

#### Scenario: Change the HTTPS address of a saved PC

- **WHEN** the user opens a saved PC card and saves its new HTTPS address
- **THEN** Android verifies a fresh proof from the existing pairing bound to
  the address configured on that PC before refreshing the saved credential.
- **AND** the edit requires only the address and creates no device enrollment.
- **AND** the app keeps the PC's saved name, drafts, notification binding and
  pending operations. An inactive PC stays inactive.
- **AND** the old address need not be reachable. A failed verification or a
  destination belonging to another saved PC leaves the previous address in use.
- **AND** an older Bridge or a missing server-side address configuration leaves
  the previous pairing available and shows the corresponding recovery action.

#### Scenario: Two PCs use the same chat ID

- **WHEN** the selected PC changes and both PCs have a chat with the same ID
- **THEN** each workspace loads its own selection, available saved history and draft.
- **AND** returning to the first PC makes its prior draft, completed attachments and pending operations available under that PC's session rules.

#### Scenario: Restore the selected PC

- **WHEN** Android recreates the process after changing the selected PC
- **THEN** it restores that PC's workspace and can switch to the other saved connections.

### Requirement: Android application updates

Android Settings SHALL provide an app update page with the installed version,
private release access, an automatic check preference and a manual check.
Configured automatic checks SHALL run during foreground use with a bounded
cadence. This preference applies to the installation across saved PCs.

#### Scenario: Check for an update from the Settings overview

- **WHEN** a check from the expanded Updates section finds a newer APK
- **THEN** the section offers Download and install, or Install once the APK is
  verified and ready, without leaving the Settings overview.
- **AND** the action uses the same verification, permission recovery and Android
  confirmation flow as the full update page, and is disabled during update work.

#### Scenario: Open the release list from Android Settings

- **WHEN** the installation has a configured GitHub repository
- **THEN** the expanded Updates section and its full page offer a link to the
  repository's releases in the system browser, independently of update checks.
- **AND** the link includes only the repository address. A private repository
  uses the browser's own GitHub session.

#### Scenario: The private preview has a newer APK

- **WHEN** the configured GitHub credential can read the existing private
  preview repository and a published preview contains a newer APK
- **THEN** Android offers the version for download from Settings.
- **AND** the app keeps the credential in encrypted app-local storage and
  sends it only to the GitHub API. Release downloads require the published
  checksum and the installed application's package and signing identity.
- **AND** Android's package installer controls the final confirmation. A
  compatible update preserves the installation and its saved state.

#### Scenario: Release access or verification fails

- **WHEN** private release access is unavailable, the APK fails verification
  or Android blocks installation from this source
- **THEN** Settings shows the applicable recovery state, and failed
  verification prevents installation.

### Requirement: Active chats across saved PCs on Android

The chat title SHALL open a full-height switcher without discarding the
conversation or its draft. With multiple saved PCs, the switcher SHALL open on
All and combine priority and recent rows from paired PCs. Its horizontally
scrollable PC filter SHALL apply to both priority and recent chats.
The full catalog, older chat pages and projects SHALL use an explicit PC scope.
One saved PC SHALL keep ordinary catalog search and paging without a PC filter.

#### Scenario: Scan compact chat rows

- **WHEN** All shows a chat with a long title, computer name and project
- **THEN** the title occupies one line with room for status indicators.
  The PC and project share the next line, with independent truncation.
- **AND** selecting a PC removes repeated PC labels and retains the project.
  Search matches loaded titles, projects and PC names before the ten-row limit.

#### Scenario: Scan a project history

- **WHEN** Android shows conversations in a project or No project
- **THEN** the header identifies the PC and folder. Conversation titles may
  wrap to two lines, with known last activity shown beneath as secondary text.
- **AND** today and yesterday show the local time. Older activity includes the
  local date. The caption uses the phone's clock format and omits unknown times.

#### Scenario: Find chats by local activity date

- **WHEN** a chat list shows priority and recent rows
- **THEN** priority comes first. Recent groups use the phone's calendar for
  Today, Yesterday, 2–7 days ago, 8–30 days ago and earlier months. Missing
  timestamps fall under Older. Only nonempty sections have headings.
- **AND** each heading collapses or expands its own rows without changing the
  active chat. A new search can reveal matches in previously collapsed sections.

#### Scenario: Browse active chats across three or more PCs

- **WHEN** the switcher opens with several saved PCs
- **THEN** All shows available active chats from every paired PC, using its
  authenticated catalog priority and server name. The filter row can be swiped
  horizontally to reach off-screen PCs.
- **AND** changing the PC filter or returning to All does not switch the open
  conversation or acquire a writer.

#### Scenario: Find recent chats across the selected PCs

- **WHEN** the quick switcher receives current first-page catalogs from the
  reachable PCs in the chosen filter
- **THEN** it shows up to ten recent rows in descending last-updated order below
  the active section, including when the active section is empty.
- **AND** a chat present in both sections appears in the active section, using
  saved connection and chat ID as the identity.

#### Scenario: A saved PC cannot return current activity

- **WHEN** an independently requested catalog is unavailable or needs reconnection
- **THEN** the switcher identifies that PC's unavailable state and shows current
  rows from the other reachable PCs.

#### Scenario: Chats share an ID on different PCs

- **WHEN** different PCs report active or recent chats with the same chat ID
- **THEN** the switcher keeps separate rows using the saved connection and chat ID.
- **AND** opening a row selects that exact connection and chat before loading its
  history and exposing its draft or foreground actions.

#### Scenario: Open the ordinary browser for one PC

- **WHEN** a user explicitly chooses a PC for browsing
- **THEN** that PC's ordinary catalog provides its recent and inactive chats,
  older pages and project membership. The open conversation, its draft and the
  PC filter stay in place while the user browses.
- **AND** opening a browsed chat activates its source PC, and its message history
  loads through the ordinary conversation view.
