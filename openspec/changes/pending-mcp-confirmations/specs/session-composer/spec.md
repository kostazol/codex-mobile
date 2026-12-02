## ADDED Requirements

### Requirement: Live MCP confirmation interaction
The BFF SHALL expose supported live MCP confirmations through the native question
form even when saved history has no question. Consent SHALL use only the exact
current owner request and SHALL NOT become a chat message or an implicit
remembered grant. Explicit persistent consent follows the current
persistent-mcp-confirmations capability extension.

#### Scenario: Notification without a persisted question
- **WHEN** the live coordinator waits for a described empty-form MCP tool approval
- **THEN** the existing APK receives the prompt and Allow once/Decline choices,
  with Allow always only when the current request advertises persistent approval.

#### Scenario: Explicit consent or refusal
- **WHEN** the user submits an offered choice
- **THEN** the audited owner handler receives that response with durable replay
  protection and the mobile form reflects confirmed resolution.

#### Scenario: Request changes or exceeds supported scope
- **WHEN** the source, owner, request content or turn changes, or the form requires
  verification/unsupported fields
- **THEN** no inferred approval is submitted and the caller receives an honest
  unavailable/changed result.
