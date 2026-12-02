## ADDED Requirements
### Requirement: Read-only context and account status
The BFF SHALL expose bounded authenticated context and account quota measurements
without resuming, sending, acquiring a writer or changing read state. Context SHALL
use the latest model measurement and its reported window, never cumulative token
spend or an assumed model size. Missing fields SHALL remain unknown. Account
percentages SHALL report remaining capacity for each supplied period and its
source reset time, without inferring recovery solely from the clock.

#### Scenario: View current status
- **WHEN** a user opens the chat overflow menu and then status details
- **THEN** the native menu shows only remaining quota percentages, without reset text
- **AND** context appears only in details, alongside token counts, reported quota periods, absolute reset times and a live days/hours/minutes countdown, while preserving the draft and conversation state.

#### Scenario: Missing or elapsed reset deadline
- **WHEN** a quota window has no reset timestamp or its reported timestamp has elapsed
- **THEN** the menu keeps its reported remaining percentage and details explicitly show unknown reset time or an awaited update
- **AND** it never substitutes a fixed weekly period or infers restored quota from the clock.

#### Scenario: Keep details open
- **WHEN** the status details remain open as time advances
- **THEN** the countdown updates from the current source clock without changing reported quota balances or dispatching commands.

#### Scenario: Device and server clocks differ
- **WHEN** the phone wall clock differs from the server clock
- **THEN** relative reset time advances from source observedAt plus monotonic elapsed time since receipt, without inflating the reported remaining interval from that clock skew.

#### Scenario: Change chat, account or lose a measurement
- **WHEN** selection/source changes or an older request finishes late
- **THEN** no counter from the previous scope is shown as current and missing data does not become zero usage or one hundred percent remaining.
