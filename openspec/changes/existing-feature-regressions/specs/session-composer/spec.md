## ADDED Requirements

### Requirement: Preserve accepted functionality during adapter and UI changes
Development verification SHALL retain a versioned baseline of accepted user journeys. Transport changes SHALL test supported input representations through actual production projection, serialized API and native action handling. A negative unsupported-state test SHALL NOT replace a positive supported workflow.

#### Scenario: Rich queue action disappears at a transport boundary
- **WHEN** a new adapter sets editable false for a supported waiting image or file message
- **THEN** the positive compatibility check fails before that projection is accepted by native UI tests

#### Scenario: An accepted behavior test is removed or skipped
- **WHEN** a required named check is missing, renamed without retaining its stable entry, skipped, todo or failed
- **THEN** verification fails even if the remaining test totals are green

#### Scenario: Evidence belongs to another test binary or source tree
- **WHEN** UI profile receipts differ in APK, instrumentation APK, feature baseline or source inputs
- **THEN** the aggregate feature gate rejects them

#### Scenario: The shipped queue source differs from a legacy mock
- **WHEN** the full CI UI gate executes
- **THEN** it uses the production shared queue and separately executes lazy-history, project-create and pending-confirmation profiles
