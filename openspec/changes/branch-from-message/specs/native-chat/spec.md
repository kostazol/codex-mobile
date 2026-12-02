## ADDED Requirements

### Requirement: Branch at a supported conversation response
The native assistant-message menu SHALL offer starting a separate chat at a
source-supported historical boundary. The action SHALL preserve earlier context,
omit later turns and leave the original chat and local draft unchanged. Unsupported
or still-running boundaries SHALL not be presented as successful branching.

#### Scenario: Continue from an earlier response
- **WHEN** the user branches from an eligible earlier assistant response
- **THEN** the new chat contains the conversation through that supported boundary,
  is opened without sending a model message and does not include later turns.

#### Scenario: Return to the original chat
- **WHEN** the user returns after opening the branch
- **THEN** the source draft and saved reading position remain available.
