## ADDED Requirements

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

#### Scenario: The shared editor changes intent
- **WHEN** a queued message or goal uses the editor while a main draft exists
- **THEN** text/settings remain in their original contexts, cancellation restores
  the main draft, and explicit goal commands do not enter the message queue.

#### Scenario: A question is answered through its UI port
- **WHEN** the current answer is submitted
- **THEN** its exact question/turn/operation payload and acknowledgement recovery
  remain separate from the main message draft and ordinary send.
