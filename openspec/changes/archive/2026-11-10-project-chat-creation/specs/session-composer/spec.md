## ADDED Requirements

### Requirement: Explicit project chat creation
The BFF SHALL create a new empty chat only after an authenticated explicit action
with a durable operation ID and a current server-known project. Android SHALL expose
that action inside project folders and in an existing project's chat menu. Trusted
PC project roots SHALL determine its workspace; the phone MUST NOT supply paths.

#### Scenario: Start a separate task
- **WHEN** the user creates a chat in a project folder or current project chat menu
- **THEN** Android opens a new empty chat in that project and preserves the former chat's draft and attachments.

#### Scenario: Lost creation acknowledgement
- **WHEN** a creation request is retried after a lost response or app recreation
- **THEN** Android reuses the saved operation ID and the BFF returns its receipt without dispatching another start; an unknown native outcome remains explicitly uncertain.

#### Scenario: Selection changes during creation
- **WHEN** the user selects another chat before creation returns
- **THEN** the new chat is offered for explicit opening without replacing that selection.
- **AND** returning to the originating chat before the response still requires explicit opening.

### Requirement: Durable Desktop project membership
The PC server SHALL retain an account-scoped project synchronization intent before
acknowledging an explicitly created chat. It SHALL resolve Desktop identity only
from the exact local profile migration map or an equal explicit project ID.
The ordinary Desktop application SHALL perform its own membership mutation;
the server MUST NOT overwrite Desktop's profile file or start a dummy model turn.

#### Scenario: First real message materializes an empty chat
- **WHEN** a native empty chat is not yet eligible for Desktop's sidebar
- **THEN** its durable project intent remains pending without sending a message
- **AND** the first real turn makes it eligible for the audited Desktop project operation.

#### Scenario: Desktop is closed or the server restarts
- **WHEN** the original Desktop endpoint is unavailable or the PC server restarts
- **THEN** the exact native chat and project intent survive for later synchronization
- **AND** the phone does not need another creation request or new pairing.

#### Scenario: User moves the chat before synchronization
- **WHEN** Desktop has an explicit membership or projectless decision, or native project membership changed
- **THEN** the pending synchronization never overwrites that newer user decision.

#### Scenario: Desktop acknowledgement is lost
- **WHEN** the Desktop project operation was dispatched but cannot be confirmed
- **THEN** subsequent checks and server restarts permit readback only
- **AND** an uncertain operation is never automatically replayed.

#### Scenario: Desktop project identity is not yet known
- **WHEN** projects share a name or folder, or Desktop membership migration is incomplete
- **THEN** the server retains native project identity and waits for an unambiguous explicit mapping
- **AND** names and working directories cannot select a destination project.
