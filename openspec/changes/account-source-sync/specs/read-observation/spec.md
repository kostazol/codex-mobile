## ADDED Requirements

### Requirement: Follow explicit local PC sign-in changes
The local native proxy SHALL use the PC's current managed sign-in after an account
or same-account credential replacement. The BFF SHALL detect that change before
source-scoped commands and SHALL use a bounded native-to-native credential handoff.
Credentials SHALL remain on the PC. A remote shared server SHALL retain its own
account authority. Native auth refresh SHALL NOT replay a mobile command or change
the phone's permanent pairing namespace.

#### Scenario: Native daemon retains revoked credentials
- **WHEN** Desktop replaces the local managed sign-in but the daemon still has its former credential
- **THEN** the local adapter synchronizes the selected account before subsequent quota, dictation or execution operations
- **AND** it preserves devices, pending input and existing conversation writers without restarting Desktop or the daemon.

#### Scenario: Workspace changes under the same email
- **WHEN** the selected workspace changes without changing the account email
- **THEN** the source epoch changes, caches are invalidated and saved queue rows remain paused until explicit recovery.

#### Scenario: Account changes during token refresh
- **WHEN** a native request asks for refreshed tokens for the former account after another account is selected
- **THEN** the refresh response rejects that request without returning the new account's credential or replaying the command.
