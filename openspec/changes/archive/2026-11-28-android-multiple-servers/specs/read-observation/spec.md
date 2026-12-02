## ADDED Requirements

### Requirement: Independent saved PC server sessions on Android

Android SHALL preserve each saved PC's permanent refresh credential and scoped
private state in encrypted storage. The preceding single-server state SHALL
become the first selected connection with its existing credential, snapshots
and durable user intent. Each new connection SHALL use its own API v1 pairing.
Selection SHALL retain inactive connections without revoking them. Explicit
logout and confirmed revocation SHALL affect only their originating connection.

#### Scenario: Upgrade an existing pairing

- **WHEN** an updated app opens an existing paired single-server state
- **THEN** it selects that connection with its original permanent credential, saved chat and drafts, including previously admitted operation IDs and attachment metadata.

#### Scenario: An earlier connection still has work in progress

- **WHEN** an authenticated read, command or refresh outlives a switch to another saved PC
- **THEN** its response cannot update the selected PC's UI, credentials or operation state.
- **AND** an ambiguous command stays bound to its original connection and retains its existing recovery rules.

#### Scenario: One saved server revokes the phone

- **WHEN** the selected connection confirms that its device registration has been revoked
- **THEN** Android clears that connection's private state and retains the other saved connections.

#### Scenario: The selected PC changes while a notification is in flight

- **WHEN** a Push event or notification target belongs to a different saved connection
- **THEN** Android does not display it as an event from the selected PC or open a chat with the same ID there.
- **AND** switching back uses the original PC's saved notification registration when it is still valid.
