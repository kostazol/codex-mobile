## ADDED Requirements

### Requirement: Bounded native media page recovery
Native item reads SHALL reduce media-heavy pages at the same cursor, direction,
chat, turn and captured source generation. They SHALL preserve complete events
and native continuation. Only exact outstanding item-read responses MAY use the
separate bounded media envelope.

#### Scenario: Several generated images exceed a native frame
- **WHEN** a correlated item-read response exceeds 16 MiB but fits 64 MiB
- **THEN** the observer retains its connection and retries a smaller page at the same boundary within the existing 4 MiB source-page budget.

#### Scenario: One event cannot fit the source page
- **WHEN** one event exceeds the source-page budget
- **THEN** its adapter retains the explicit admission failure without shortening it or retrying indefinitely.

#### Scenario: Source changes during page reduction
- **WHEN** the captured source generation changes during the reduced read
- **THEN** the old result is rejected and cannot populate the new source cache.

#### Scenario: Ordinary native response exceeds its bound
- **WHEN** a notification, command reply or other read exceeds 16 MiB
- **THEN** the item-page exception does not admit it.
