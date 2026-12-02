## ADDED Requirements

### Requirement: Portable unattended BFF lifecycle
The BFF SHALL run the same foreground application under manual launch or an OS
service manager. Application and recovery logic SHALL remain independent of
WinSW, SCM and systemd. OS hosting, permissions and local endpoint policy SHALL
remain at platform boundaries. Windows service deployment SHALL use explicit
profile, executable, state and working-directory settings and pinned tooling.
It SHALL preserve existing state and reject conflicting instance ownership.

#### Scenario: Source is absent at startup
- **WHEN** the local Codex source is temporarily unavailable
- **THEN** the BFF exposes liveness and authenticated local administration, reports source unavailability separately and retains permanent pairing and existing recovery records
- **AND** source-dependent requests remain authenticated and recoverable until a fresh source is available.

#### Scenario: A connection closes after command dispatch
- **WHEN** transport acknowledgement is lost and a new connection is established
- **THEN** the original command remains uncertain, is not replayed and retains its original operation identity for delivery reconciliation
- **AND** concurrent connection attempts coalesce, retries are bounded and callbacks from retired generations cannot publish into the replacement.

#### Scenario: Desktop IPC closes independently
- **WHEN** Desktop IPC reconnects while the read proxy remains available
- **THEN** retained observation interests are reattached once without loading hidden history or acquiring a session writer.

#### Scenario: Service manager requests stop without a source
- **WHEN** the Windows wrapper or a portable process signal requests shutdown
- **THEN** the same bounded idempotent shutdown stops background attempts and new admission, drains existing work through durable receipts and releases its state lease after owned resources close
- **AND** the local HTTP stop bridge requires loopback PC authorization and does not terminate Desktop or the shared daemon.

#### Scenario: Service package is installed or updated
- **WHEN** an operator activates a prepared Windows package
- **THEN** the installer verifies its complete runtime inventory, wrapper and intended account, stores no password in XML or arguments and preserves pairing, queue, attachments and operation records
- **AND** an update stops the owned service before switching releases, restores its former configuration if startup fails and never replaces another installation implicitly.
