## ADDED Requirements

### Requirement: Identify the source chat and event freshness
Completion and input notifications SHALL display the observed chat title, event
reason and observation time. The bounded single-line title and time SHALL travel
only inside the existing encrypted event. The relay SHALL receive no clear title.
Missing metadata SHALL use matching cached metadata or a distinguishable chat ID.

#### Scenario: Several chats finish or ask for input
- **WHEN** multiple valid events accumulate on Android
- **THEN** each notification identifies its chat and reason, shows event time
  instead of retry delivery time, and opens its own paired session.

#### Scenario: An old encrypted outbox event arrives
- **WHEN** a valid v1 event has no title or observation-time fields
- **THEN** Android still accepts it with a safe fallback, preserving dedupe,
  pairing, expiry and navigation validation.
