## ADDED Requirements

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
use at most four parent frames within eight MiB of encoded history and SHALL be account-scoped.

#### Scenario: Inspect and return while drafting
- **WHEN** the user opens a subagent and returns to its parent
- **THEN** the parent draft, selected chat and reading position remain intact.

#### Scenario: Account changes during child loading
- **WHEN** an old child response arrives after an account/server switch
- **THEN** it cannot restore the old list, transcript or parent navigation path.

#### Scenario: Reopen a selected child after process recreation
- **WHEN** compatible encrypted state contains a child and parent path
- **THEN** the app restores the child view and safe parent return while refreshing
  only bounded current snapshots, without persisting expanded history.
