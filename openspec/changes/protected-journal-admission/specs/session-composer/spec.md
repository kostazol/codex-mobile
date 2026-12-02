## ADDED Requirements

### Requirement: Protect committing journal entries from archival
Command and fork journals SHALL archive only previously committed rows other than
the entry currently being committed. New admission, active work and unsaved
settlements SHALL remain available in hot state through durable publication.
Temporary protected growth SHALL NOT introduce a new operation-count quota.

#### Scenario: Every old command is protected when reservation persistence fails
- **WHEN** all old hot rows belong to active work or storage-only settlements and a new reservation cannot be saved
- **THEN** that reservation remains absent from both committed stores, its exact retry can dispatch once after repair or reopen, and earlier unknown/accepted work cannot replay.

#### Scenario: Every old fork is protected during new admission
- **WHEN** another fork is admitted while all old hot rows are active
- **THEN** its hot entry remains available for dispatch and destination checkpoints, its receipt survives restart, and a failed admission can retry exactly once without a phantom archived row.
