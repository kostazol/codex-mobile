## ADDED Requirements

### Requirement: Joined goal and explicit control availability
The client SHALL display an observed goal in the connected tray below waiting
messages. The goal SHALL retain its native state and identity, independent of
the message draft and queue ordering. It SHALL expose only the actions supported
by the current transport and native goal status.

#### Scenario: Goal action on a supported connection
- **WHEN** the user edits, pauses, resumes or removes a goal
- **THEN** the authenticated operation validates the current control revision,
  preserves usage/budget and leaves unrelated messages/drafts unchanged.

#### Scenario: Stale editor or uncertain delivery
- **WHEN** the goal changed elsewhere or the last operation was not confirmed
- **THEN** the editor remains available for review and no native write is automatically replayed.

#### Scenario: Desktop does not expose the goal command
- **WHEN** the ordinary Desktop session has no authenticated goal mutation handler
- **THEN** the client explains control unavailability without taking over execution,
  sending agent text commands, navigating or restarting Desktop.
