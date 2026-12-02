## ADDED Requirements

### Requirement: Authenticated device boundary
The BFF SHALL require a valid device session for all private resources and SHALL
support one-use registration, expiry, refresh and immediate revocation.

#### Scenario: Unauthenticated access
- **WHEN** a caller requests history, events or diagnostics without a valid token
- **THEN** no private content is returned and the request fails with HTTP 401.

#### Scenario: Revoked device
- **WHEN** a previously paired device is revoked on the PC
- **THEN** its access and refresh requests fail and Android clears private state.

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

#### Scenario: Idle cache expiry
- **WHEN** a prepared session is idle and unused for ten minutes
- **THEN** its temporary BFF state is released without deleting Codex history.

### Requirement: Reproducible acceptance evidence
The project SHALL provide pinned bootstrap, doctor, verification, APK and UI commands
and SHALL report mock, real BFF, live Codex, emulator and physical-device evidence separately.

#### Scenario: Android UI verification
- **WHEN** the vertical-scenario test runs on an emulator or device
- **THEN** it drives actual Compose screens and retains test results, screenshot and logcat.
