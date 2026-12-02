## ADDED Requirements

### Requirement: Place precise quota reset countdowns in details
The compact chat menu SHALL show only reported remaining quota percentages.
The full status sheet SHALL calculate days, hours and minutes until each reported
reset timestamp, retain the absolute local reset date and update while open.
Only a final partial minute may be rounded up; full days/hours SHALL be retained
rather than rounded into a coarser single unit. Source observedAt plus monotonic
receipt age SHALL remain authoritative for the relative countdown.

#### Scenario: Open quota details
- **WHEN** a user opens the compact menu and then full status details
- **THEN** the menu contains no reset text, while details show all three remaining time components and the absolute reset date for each available deadline.

#### Scenario: Time advances or a timestamp is unavailable
- **WHEN** details stay open, the deadline elapses, or no deadline was reported
- **THEN** the countdown advances to explicit pending/unknown status without modifying quota percentages, restoring credit or dispatching a command.
