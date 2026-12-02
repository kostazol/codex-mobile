## ADDED Requirements

### Requirement: Published current work and participants
The native conversation SHALL show the bounded source-published current progress
and named participants from verified current-turn events. Selecting a participant
SHALL open its source-linked session and preserve the parent reading position.
Raw reasoning and invented participant status SHALL never be displayed.

#### Scenario: Observe delegated work
- **WHEN** the source publishes a step and direct participant events
- **THEN** the phone shows the step and tappable named participants inline.

#### Scenario: Upgrade a cached activity projection
- **WHEN** an older APK saved an activity revision but discarded newer fields
- **THEN** the upgraded client requests the complete projection before trusting
  that revision, while preserving the older snapshot for offline display.

#### Scenario: Type with an expanded queue
- **WHEN** the keyboard opens while the queue and current work are visible
- **THEN** the full composer send target remains available above the keyboard and
  auxiliary content stays below the floating header within the available height.
