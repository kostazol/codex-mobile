## ADDED Requirements

### Requirement: Identifiable Desktop connection and persistent listening port
The native host SHALL retain the Codex Mobile Bridge product name, use its mobile
brand in the executable/window/tray and identify ChatGPT Desktop in localized
connection and activation labels. Users SHALL be able to select a listening port
in the native window, with8787 as the production default.

#### Scenario: A free port is applied in the native window
- **WHEN** the user applies a valid available port
- **THEN** the host serializes the switch with its other lifecycle commands and drains only its owned backend
- **AND** the replacement uses the same state and must reach authenticated storage readiness before atomic persistence
- **AND** its current window address, copied address, CLI status, recovery and subsequent startup use the selected port.

#### Scenario: Port switch fails or another writer changes the configuration
- **WHEN** the requested port is occupied, a replacement fails or settings cannot be saved unchanged
- **THEN** the previous port remains selected and the previously running backend is restored when available
- **AND** an occupied-port preflight leaves the current backend running
- **AND** unrelated settings, concurrent edits, foreign listeners and preview production exclusions are preserved.

### Requirement: Explicit remote activation independent of Codex availability
An enrolled phone SHALL inspect and explicitly start the fixed registered Codex
application through its per-user Bridge. This SHALL require permanent PC/device
authority, current host incarnation and operation UUID. General backend/process
control SHALL remain local. Unknown outcomes SHALL NOT be automatically replayed.

#### Scenario: Codex is closed and the phone access token expired
- **WHEN** the configured Bridge is running and a recognized enrolled phone refreshes
- **THEN** its permanent PC credential remains valid without a ready Codex source
- **AND** the authenticated phone may inspect and explicitly activate Codex
- **AND** source-sensitive operations retain their existing source fences.

#### Scenario: The launch response is lost or settings leave the foreground
- **WHEN** a launch may have been dispatched without a confirmed reply
- **THEN** the phone retains uncertain state and only reads status during recovery
- **AND** a late response cannot update a cleared or replaced connection.

#### Scenario: A different Bridge or revoked device reaches dispatch
- **WHEN** the current host incarnation changed or captured phone authority was revoked
- **THEN** activation is refused before the fixed app launcher is invoked.

### Requirement: Isolated per-user tray hosting
The Windows tray app SHALL supervise only its owned foreground BFF, using the
shared lifecycle and reconnect implementation. Preview SHALL reject the
production port and overlapping persistent state. It SHALL leave the existing
server, proxy, phone binding, service and startup unchanged before explicit
production cutover approval. Windows login startup SHALL be an explicit per-user
setting and SHALL remain disabled in preview.

#### Scenario: The source closes while the backend remains alive
- **WHEN** Codex becomes unavailable and subsequently reconnects
- **THEN** the tray reports waiting followed by ready without restarting the BFF or replaying any command.

#### Scenario: The owned backend crashes
- **WHEN** the BFF exits unexpectedly or a recovery start fails
- **THEN** its supervisor retries with bounded backoff, cancels on stop and cannot publish stale observations into a replacement generation.
- **AND** an occupied port is reported without terminating or taking over its owner.

#### Scenario: The tray host exits unexpectedly
- **WHEN** its inherited standard-input pipe closes
- **THEN** the BFF performs its existing bounded graceful drain, releases its lease and preserves persistent state without killing shared Codex descendants.

#### Scenario: The user requests Codex launch
- **WHEN** the user explicitly chooses Start Codex in the tray app
- **THEN** it activates only the allowlisted registered Codex app, without a versioned install path, arbitrary program or session writer.

### Requirement: Local Bridge CLI controls the same host
The Bridge SHALL provide a console CLI for automated status, start, stop,
restart, quit and explicit Codex activation. It SHALL use the same supervisor
and application-launch boundary as the user interface, through an isolated
current-user local channel. It SHALL NOT require UI automation for these checks,
expose credentials or accept arbitrary executables/native session commands.

#### Scenario: A command is retried after a lost reply
- **WHEN** the same operation ID and action are sent to the same live host
- **THEN** the original result is reused without repeating the action
- **AND** a changed action or obsolete host identity is refused.

#### Scenario: Concurrent CLI bootstrap
- **WHEN** two CLI callers start the same absent profile
- **THEN** they reuse one host/backend and return structured results without holding the caller's output handles open.

#### Scenario: The automation launcher's process job ends
- **WHEN** the automation caller's kill-on-close Windows job ends after bootstrap
- **THEN** the resident Bridge remains available outside that job
- **AND** package handoff uses the same independent CLI bootstrap boundary.

#### Scenario: The current sign-in context recovers its startup host
- **WHEN** the signed-in user's supervised Bridge exits with failure
- **THEN** its native per-session controller restarts the exact owned package with preserved state and capped backoff
- **AND** startup inherits the actual signing-in Shell session even while an older Windows session remains Down
- **AND** a successful explicit Quit retains its normal stopped outcome.

#### Scenario: Preview or a different startup command requests registration
- **WHEN** preview requests startup modification or its scoped shortcut contains another command
- **THEN** modification is refused and the existing registration is preserved
- **AND** an approved migration removes only the prior package's exact startup registration.

#### Scenario: The backend cannot start
- **WHEN** the owned backend factory refuses startup or the packaged launcher is unavailable
- **THEN** CLI reports structured failure with a nonzero exit code instead of false success, a dialog or private stack trace.
