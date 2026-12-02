## ADDED Requirements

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
controls, preserving existing action eligibility and permanent host/device scope.

#### Scenario: Codex credentials change on the same paired host
- **WHEN** account epoch or access/refresh tokens change
- **THEN** public push binding remains the same host/device binding, while quota
  freshness and source capabilities are retained in their own UI projections.

#### Scenario: Notification recovery controls are rendered
- **WHEN** notification registration is pending, active or permission-disabled
- **THEN** enable/retry/test/system-settings actions retain their existing
  eligibility through narrow UI actions without private session data.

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
