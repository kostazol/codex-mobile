## ADDED Requirements

### Requirement: Durable explicit branch creation
Branch creation SHALL require device authentication, a validated source boundary
and a durable operation ID. Repeating the same operation SHALL return the known
branch or its unresolved outcome without creating another chat. Reading history
SHALL never create or resume a chat. Arbitrary native RPC parameters SHALL not be
accepted from the phone.

#### Scenario: Lose a creation acknowledgement
- **WHEN** the fork might have completed but the acknowledgement is lost
- **THEN** the original operation remains unresolved and is not silently repeated.

#### Scenario: Source boundary is unavailable
- **WHEN** the supplied turn or message does not belong to the eligible source boundary
- **THEN** the operation is rejected before fork dispatch and the original chat remains intact.
