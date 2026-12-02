## ADDED Requirements

### Requirement: Lazy server-described history groups
The PC adapter SHALL return persistent messages and truthful group summaries for
closed completed work. Android SHALL fetch a group's body only while expanded,
reuse loaded bodies and retain nested ordering and reading anchors.

#### Scenario: Open a conversation with closed groups
- **WHEN** Android requests one grouped history page
- **THEN** completed turns carry counts and scoped group references without hidden
  commentary/command bodies; source page scanning occurs only on the PC.

#### Scenario: Expand and reopen nested work
- **WHEN** a reader opens outer work and then a command group
- **THEN** each request returns only that group's bounded ordered children;
  collapse/reopen reuses loaded data without reading unrelated groups.

#### Scenario: Retry or restore a group
- **WHEN** source/cache/lifecycle changes interrupt loading
- **THEN** errors remain retryable, stale responses cannot cross scope, restored
  closed groups do not fetch bodies, and follow-ups/questions never duplicate.
