## MODIFIED Requirements
### Requirement: Protected bounded attachments
Uploads SHALL authenticate every bounded transfer request and remain scoped to the
paired device. New native clients SHALL stream selected files without an imposed
total per-file or accumulated-history upload quota. Sent and uncertain attachments
SHALL remain retained; unsubmitted drafts and incomplete transfers SHALL expire.

#### Scenario: Another file is being verified
- **WHEN** whole-file verification of one transfer is still running
- **THEN** independent upload, cancellation and use of an already verified attachment
  remain available; operations on the same transfer retain their order.

#### Scenario: File changes at the verification boundary
- **WHEN** the file path, identity, length or bytes change before final publication
- **THEN** verification cannot publish an attachment from the changed file, and a
  failed read releases its coordination without acknowledging completion.

#### Scenario: Large file and retained history
- **WHEN** a paired device uploads a file above two MiB after 32 retained files
- **THEN** bounded chunks and verified exact bytes allow submission without deleting history or requiring a new pairing.

#### Scenario: Interrupted or unauthorized transfer
- **WHEN** a chunk is retried or another device references the transfer
- **THEN** identical retries resume safely, changed bytes conflict, unauthorized references reveal no file, and incomplete files cannot be sent.

#### Scenario: Unauthorized or oversized upload
- **WHEN** a request lacks a valid session or exceeds the bounded chunk request limit
- **THEN** it is rejected without exposing private files or changing a conversation; a valid large file uses further chunks rather than a larger request body.

## ADDED Requirements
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
