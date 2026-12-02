## MODIFIED Requirements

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
