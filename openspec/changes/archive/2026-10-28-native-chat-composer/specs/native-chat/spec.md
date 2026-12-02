## ADDED Requirements

### Requirement: Familiar native conversation
Android SHALL render a native dark-first conversation with distinct user bubbles,
readable assistant Markdown/code, compact navigation and a persistent composer.

#### Scenario: Open and read a chat
- **WHEN** a paired user selects a chat
- **THEN** the latest bounded history appears with readable message roles and the
  composer remains reachable above the keyboard and system navigation.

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
