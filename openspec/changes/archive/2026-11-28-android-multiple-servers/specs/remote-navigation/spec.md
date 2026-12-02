## ADDED Requirements

### Requirement: Saved PC server selection on Android

Android Settings SHALL list saved PC server connections, identify the selected
connection and provide localized actions to add and select a server. The list
SHALL allow more than two servers. Only the selected connection SHALL own chat
navigation and foreground actions. Android SHALL restore the selected connection
after process recreation.

#### Scenario: Add and revisit PC servers

- **WHEN** a user already paired with one PC enrolls a second PC and then a third
- **THEN** all three appear in the saved list with the active selection indicated.
- **AND** selecting an earlier PC opens its own workspace without a new pairing code.

#### Scenario: An added server does not enroll

- **WHEN** adding a new PC is cancelled or its enrollment fails
- **THEN** every existing saved connection remains available with its own credentials and chat state.

#### Scenario: Enter an already saved server address

- **WHEN** an entered address resolves to an already saved origin
- **THEN** Android keeps one saved connection for that origin and can activate it without another enrollment request.

#### Scenario: Two PCs use the same chat ID

- **WHEN** the selected PC changes and both PCs have a chat with the same ID
- **THEN** each workspace loads its own selection, available saved history and draft.
- **AND** returning to the first PC makes its prior draft, completed attachments and pending operations available under that PC's session rules.

#### Scenario: Restore the selected PC

- **WHEN** Android recreates the process after changing the selected PC
- **THEN** it restores that PC's workspace and can switch to the other saved connections.
