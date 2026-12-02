## ADDED Requirements

### Requirement: Supported composer catalog
The BFF SHALL expose actual supported model, mode and plugin choices with explicit
capabilities; Android SHALL not represent unsupported actions as working controls.

#### Scenario: Select a model
- **WHEN** the user chooses an advertised model and supported options
- **THEN** those choices are retained for that chat and validated at submission.

### Requirement: Owner-directed authenticated commands
Session commands SHALL require a valid mobile session and use the existing execution
owner with bounded payloads and operation IDs. They MUST NOT turn observation into
an implicit resume/start or permit an arbitrary native RPC passthrough.

#### Scenario: Lost acknowledgement
- **WHEN** a command may have reached its owner but the response is lost
- **THEN** retrying the same operation cannot silently create a duplicate message.

#### Scenario: Session has no supported owner
- **WHEN** the owner cannot accept the requested action
- **THEN** the request returns an explicit unavailable result and preserves the draft.

### Requirement: Protected bounded attachments
Uploaded files SHALL require device authentication, be bounded by count and bytes,
and remain scoped to their authorized device/session rather than arbitrary PC paths.

#### Scenario: Unauthorized or oversized upload
- **WHEN** a request lacks a valid session or exceeds the upload limit
- **THEN** it is rejected without exposing private files or changing a conversation.
