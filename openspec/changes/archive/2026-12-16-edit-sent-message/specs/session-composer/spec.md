## ADDED Requirements

### Requirement: Edit a sent message at the beginning of a turn

Mobile SHALL offer editing for a source-verified initiating user message in an
eligible idle chat. Steering input within the same turn SHALL remain ineligible.
The source SHALL verify the selected prompt, current owner and exact history
boundary again before any rollback. The confirmation SHALL explain that the
selected turn reruns, identify how many later turns will be removed and state
that changes to local files remain.

#### Scenario: Edit an earlier answered prompt

- **WHEN** the user confirms an edit at a supported shared App Server turn boundary
- **THEN** the preceding turns remain in the same chat and the corrected input
  starts one new turn with supported attachments preserved.
- **AND** the app reloads the history affected by the confirmed rollback.

#### Scenario: Preview an unloaded chat

- **WHEN** an eligible chat is unloaded
- **THEN** the app can preview the edit without resuming the chat or changing
  its general activity phase.
- **AND** the confirmed edit may resume the chat through native writer admission
  before attempting any rollback.

#### Scenario: The thread changes or a native acknowledgement is lost

- **WHEN** the target, owner, queue, goal or confirmed history changes before dispatch
- **THEN** the operation refuses the stale edit and retains the correction.
- **WHEN** rollback or replacement may have been accepted without an acknowledgement
- **THEN** the operation retains its durable outcome and the correction stays available
  for review. The app SHALL never automatically send either step again.

#### Scenario: The edit rolls back but the corrected turn is refused

- **WHEN** App Server confirms the rollback and the replacement cannot be sent
- **THEN** the app reports the partial result, refreshes the history and preserves
  the correction for explicit recovery without changing the existing main draft.
