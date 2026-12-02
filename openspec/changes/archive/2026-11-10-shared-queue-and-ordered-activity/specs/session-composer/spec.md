## ADDED Requirements

### Requirement: Immediate delivery of an existing Mobile queue item
Mobile SHALL allow an explicit Send now for an eligible queued or confirmed-failed
item using its original operation identity. It SHALL preserve unrelated entries
and the queue pause state, including while the owner is working. Unknown delivery
SHALL remain uncertain and SHALL NOT be replayed automatically.

#### Scenario: Send one paused item while the owner is working
- **WHEN** the user selects Send now for one eligible Mobile queue item while the
  queue is paused and the owner is running
- **THEN** only that item is delivered, its repeated operation does not send again,
  and neighboring items remain queued with the pause state unchanged.

#### Scenario: A worker submission is awaiting acknowledgement
- **WHEN** another item from the same thread is already being submitted
- **THEN** the manual action does not concurrently submit a second item, including
  when the two items belong to different paired devices.

### Requirement: Shared source queue
When supported by both source and Desktop, Mobile SHALL display and mutate the
same native session queue using per-item operations. It SHALL NOT replace an
entire Desktop queue to append or edit one item. Legacy BFF journal records SHALL
remain recoverable until safely reconciled; uncertain delivery SHALL NOT be replayed.

#### Scenario: Concurrent additions from two clients
- **WHEN** Desktop and Mobile add different queued messages concurrently
- **THEN** both remain in the shared source queue and neither client overwrites
  the other's message.

#### Scenario: Send an existing queued message now
- **WHEN** the user selects Send now on a queued item
- **THEN** the operation targets that item's native identity, preserves other
  queued items and reflects the source acknowledgement without duplicating text.

#### Scenario: Native queue consumer is unavailable
- **WHEN** the installed source or Desktop cannot provide shared queue semantics
- **THEN** the app reports that capability limitation rather than presenting an
  independent queue as the shared Codex queue.

#### Scenario: Android cannot persist a queue operation
- **WHEN** the user edits a queue entry and local storage cannot admit the operation
- **THEN** Android leaves the editor text and independent draft intact, and sends no mutation to the server.
- **AND** the storage check and write run off the UI thread.

### Requirement: Thread-scoped fallback pause state
The fallback Mobile queue SHALL allow pause/resume independently of its current
items. These actions SHALL retain device/thread scoping, revision checks and
durable receipts. Per-item actions SHALL still require an actual item identity.

#### Scenario: Resume an empty paused queue
- **WHEN** the last item has been removed and the user selects Resume
- **THEN** the queue becomes unpaused without creating or delivering a message,
  an exact retry has no additional effect, and stale revisions are rejected.
