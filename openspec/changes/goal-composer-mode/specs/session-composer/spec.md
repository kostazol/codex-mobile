## ADDED Requirements

### Requirement: Goal intent in the existing editor
Plus SHALL offer Goal, which SHALL select a visible goal intent in the existing
message editor. Submit SHALL use the goal API and MUST NOT send or queue an
ordinary message. Cancel and success SHALL preserve the independent message
draft, attachments, settings and queued messages.

#### Scenario: Create or edit using the ordinary input field
- **WHEN** the user selects Plus → Goal or Edit goal in details
- **THEN** the same mounted input becomes the goal editor, with a visible mode
  indicator, and editing preloads the current objective/revision.
- **AND** selecting Plus → Goal preloads the current message text. An explicit
  Cancel action exits the goal editor and restores the independent message draft.

#### Scenario: Replace an existing goal from Plus
- **WHEN** goal intent contains a different objective while a goal already exists
- **THEN** replacement requires explicit confirmation and a fresh matching revision.

#### Scenario: Goal intent survives restart or uncertain delivery
- **WHEN** the app restarts or the user leaves an uncertain goal submission
- **THEN** the goal draft and exact operation receipt remain recoverable without
  replay, and the independent message draft remains available.

### Requirement: Compact goal state and concrete actions
The connected row SHALL show the goal state, pause for active goals and play for
other states, with truthful enabled states. Details SHALL offer Edit goal and
Remove goal. Edit SHALL return to the normal input. Refresh SHALL NOT be the
normal goal action; errors and unresolved receipts MAY expose explicit recovery.

#### Scenario: Unsupported Desktop transport
- **WHEN** the installed Desktop cannot accept an external goal command
- **THEN** state remains visible with disabled unsupported actions and an explicit
  reason; the client does not replace a goal operation with a prompt or writer takeover.
