## ADDED Requirements

### Requirement: Reconcile uncertain queue delivery by exact source identity
The PC adapter SHALL reconcile saved uncertain claims using exact queue and user-message identities. Complete stable absence SHALL permit explicit recovery; unknown reads SHALL preserve the original without replay. Android SHALL clear only a matching durable operation receipt.

#### Scenario: Missing message is recoverable after complete stable inspection
- **WHEN** the original and replacement identities are absent from the complete queue and full stable history
- **THEN** the saved message becomes recoverable and no send is performed by the inspection

#### Scenario: Lost acknowledgement after delivery
- **WHEN** history contains a user message whose clientId matches the saved submission
- **THEN** the duplicate saved copy is resolved and no message is sent again

#### Scenario: Incomplete or changed source
- **WHEN** history or queue is incomplete, failed or changed during verification
- **THEN** the saved claim remains uncertain without dispatch

### Requirement: Preserve rich input during queued text editing
Editing supported complete primary text SHALL retain every image/file input part, original context, queue position and collaboration setting.

#### Scenario: Edit text beside an image
- **WHEN** a waiting message contains primary text and supported image/file parts
- **THEN** editing changes only the primary text while preserving the original attachment context
