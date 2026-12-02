## ADDED Requirements

### Requirement: Compact active outcomes
Active Desktop history SHALL group recognized ordinary tools by type regardless
of success/failure/unknown outcome. Singletons SHALL remain compact lazy summaries.
Closed outlines SHALL not expose their command previews or fetch hidden bodies.

#### Scenario: Follow work with mixed command outcomes
- **WHEN** an active run includes successful, failed, unknown or singleton tools
- **THEN** commentary remains between compact action descriptors without generic outcome-prefixed tool rows
- **AND** explicit expansion retains every source identity/order and exact failure status, command/output and exit code.

#### Scenario: Preserve interactive boundaries
- **WHEN** a question, user message, image view or child event interrupts work
- **THEN** it retains its existing independently reachable native action and source order
- **AND** polling does not load collapsed group bodies or change completed legacy grouping.
