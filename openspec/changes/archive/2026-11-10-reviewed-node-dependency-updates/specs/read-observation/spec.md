## ADDED Requirements

### Requirement: Reviewed tokenizer updates preserve bounded observation
Dependency updates SHALL preserve framed raw-token source observation, Unicode,
scalar types, message order, exact rich pending claim data and filtering without
using whole-document transcript assembly. Malformed frames SHALL publish nothing;
existing header, nesting, key, scalar, projection and claim bounds SHALL remain.

#### Scenario: Fragmented and adjacent native frames
- **WHEN** source replies and snapshots arrive across arbitrary UTF-8/header byte boundaries or together
- **THEN** admitted values retain their original types and order without retaining discarded transcript bodies.

#### Scenario: Rich claim and unrelated response
- **WHEN** an explicitly pending queue claim contains original text/image/file context and an unrelated reply contains the same data
- **THEN** the pending claim retains exact content/settings while the unrelated reply cannot expose or dispatch it.

#### Scenario: Invalid or excessive frame
- **WHEN** a frame is malformed or exceeds existing wire/depth/key/scalar/projection limits
- **THEN** observation fails closed without partial publication or increasing an existing admission budget.
