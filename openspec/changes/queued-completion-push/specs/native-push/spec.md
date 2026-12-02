## ADDED Requirements

### Requirement: Completion means drained session work
The PC SHALL emit completion only after an observed successful turn has settled,
the native session queue including Desktop handoff rows is freshly known empty,
and no new turn or input request supersedes it. Cached queued flags SHALL NOT
substitute for the current queue. Input notifications SHALL remain independent.

#### Scenario: More queued messages await processing
- **WHEN** a turn completes while messages remain queued, paused or dispatching
- **THEN** no completion push is enqueued for that intermediate turn.

#### Scenario: The final queued message completes
- **WHEN** the latest successful completion is still idle after settling and its current complete queue is empty
- **THEN** one completion notification may be enqueued for that chat.

#### Scenario: Queue read or source is uncertain
- **WHEN** queue state is unavailable or incomplete, a new turn starts, or observation loses its source
- **THEN** the PC does not fabricate completion; retry is bounded to the same recent observed candidate.

#### Scenario: Input needed while other messages wait
- **WHEN** the agent requires a known user response with more work queued
- **THEN** the input notification remains available without waiting for queue completion.
