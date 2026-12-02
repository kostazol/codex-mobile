## ADDED Requirements

### Requirement: Desktop conversation hierarchy
The native history SHALL show completed requests and final answers around a
downward work disclosure. Consecutive supported finished tools SHALL form
independent nested groups, preserving source order and per-command detail/copy.

#### Scenario: Inspect a completed request
- **WHEN** the reader opens its previous-messages disclosure and a tool group
- **THEN** commentary remains in order, only that group's tools appear beneath
  its header, and opening a command requests its exact read-only identity.

#### Scenario: Preserve standalone boundaries
- **WHEN** work includes commentary, questions, images, child agents or running,
  failed, unknown or unsupported tools
- **THEN** these stay independent boundaries; only supported consecutive completed
  tools group, and incomplete source counts stay explicitly partial.

#### Scenario: Read a completed turn with follow-up inputs
- **WHEN** the same completed turn contains several user messages
- **THEN** every user message stays visible while intermediate work before and
  after the follow-up belongs inside the outer disclosure; opening it restores
  source chronology and tool groups never cross a user boundary.

#### Scenario: Keep the reading position
- **WHEN** either disclosure level expands or collapses
- **THEN** the clicked header retains its viewport position subject to content
  bounds, independent expansion survives navigation/process restoration, and
  older source pages continue to load only at the upper history boundary.

#### Scenario: Show the request time
- **WHEN** a loaded turn supplies a valid source start timestamp and user message
- **THEN** history shows a localized date and time above that first user message;
  unknown timestamps are not fabricated.
