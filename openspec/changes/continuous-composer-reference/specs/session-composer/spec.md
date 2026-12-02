## ADDED Requirements

### Requirement: Continuous original reference acceptance
The entire bottom chat block SHALL follow the versioned original Android
Remote/Codex reference, including queue actions, input, model and reasoning
selection, files, plugins, recording, sending, stopping and keyboard transitions.
Every affected release SHALL repeat package discovery, signed-package inspection,
component/action tracing, independent runtime comparison and regression checks.
Unknown reference behavior SHALL NOT be accepted as matching.

#### Scenario: Original changes while candidate tests remain green
- **WHEN** a new original version, runtime rollout or user capture contradicts
  an accepted state
- **THEN** that state's acceptance is reopened and the difference is reproduced
- **AND** candidate-only tests cannot authorize a new fidelity claim

#### Scenario: Compact and expanded original input
- **WHEN** the keyboard is hidden and the empty composer is collapsed
- **THEN** input and primary actions occupy one row without a model footer
- **WHEN** the input is focused with the keyboard shown
- **THEN** the editor occupies the upper row and current model/effort shares the
  lower row with attachments, microphone and send/stop
- **AND** opening its settings preserves the keyboard and draft

#### Scenario: Original reference is incomplete
- **WHEN** a required profile, capture, interaction or source check is absent
- **THEN** the release evidence gate rejects fidelity acceptance with specific gaps
- **AND** the accepted baseline is preserved instead of being replaced by the candidate

#### Scenario: Window shrinks while settings are open
- **WHEN** the Activity's window becomes shorter or narrower with settings open
- **THEN** the popup is measured inside the updated system-bar-safe window bounds
- **AND** all effort, model and speed choices remain reachable by scrolling
- **AND** resizing and browsing preserve the draft without dispatching a message
- **AND** the menu can still overlap the keyboard without dismissing it

### Requirement: Source-backed service speed
The composer SHALL expose service speed separately from reasoning effort using
the selected model's source catalog and the current owner's observed setting.
An explicit choice SHALL update only the chosen next-turn model, effort and speed;
it SHALL NOT send a message, change permission policies or switch Desktop's screen.
Unknown source state SHALL remain unknown and prevent a speculative update.

#### Scenario: Choose speed while keeping a draft
- **WHEN** the user selects an advertised speed or Normal
- **THEN** the BFF validates the expected settings, applies a partial owner update
  and confirms the returned state without sending or clearing the draft
- **AND** Normal explicitly clears the service tier rather than omitting it

#### Scenario: Setting update has an uncertain result
- **WHEN** acknowledgement or readback cannot be confirmed
- **THEN** the operation remains uncertain and is not automatically repeated
- **AND** the user can refresh the source setting while retaining their draft

#### Scenario: Establish effective speed and original interaction
- **WHEN** accepting the Speed submenu against the original reference
- **THEN** the evidence includes the effective tier observed for the same
  executed turn and the original submenu interaction in a matched profile.

### Requirement: Source-backed permission observation
The composer SHALL expose current permission state only from its matching
execution owner's bounded observation and host requirements. Policy JSON,
filesystem roots and profile names SHALL remain on the PC. Unknown or custom
policies SHALL NOT be relabeled as Default. The native selector SHALL retain a
local per-chat choice until explicit submission and SHALL expose only verified
presets allowed by current host requirements.

#### Scenario: Current owner differs from global configuration
- **WHEN** the owner publishes next-turn permission overrides or a named profile
- **THEN** observation reflects that owner rather than the global config default
- **AND** reading never changes permissions, starts a turn or navigates Desktop

#### Scenario: Permission source is incomplete
- **WHEN** the owner changes, a policy fragment is incomplete or requirements fail
- **THEN** the unavailable state remains explicit and selection stays disabled
- **AND** a confirmed empty allowlist cannot be interpreted as unrestricted

#### Scenario: Choose permissions without sending
- **WHEN** the user opens the shield and chooses an available preset
- **THEN** the draft, keyboard and other composer choices are retained
- **AND** no execution setting or conversation is changed until explicit submission

#### Scenario: Submit or queue an explicit permission choice
- **WHEN** a message includes a chosen preset
- **THEN** the BFF validates the current owner and requirements before dispatch
- **AND** queue text edits, restart and exact-operation retries preserve that preset
- **AND** inherited or unchanged choices do not reconstruct or overwrite native policy

#### Scenario: Permission changes cannot be applied to active work
- **WHEN** immediate sending would change the active turn's permissions
- **THEN** the operation is refused before dispatch and the draft stays editable.
- **AND** an explicit waiting submission to ordinary Desktop receives a refusal
  before queue mutation if its changed preset cannot be carried by that owner.

#### Scenario: Establish original permission interaction and Desktop integration
- **WHEN** accepting permission selection against the original reference
- **THEN** the evidence includes original menu gestures and geometry in a matched
  profile, and tracks a changed preset through the ordinary Desktop queue to
  execution with its exact permissions.

#### Scenario: Saved permission choice becomes unavailable
- **WHEN** a refresh or dispatch finds a missing source or a new host restriction
- **THEN** no message is sent with substituted permissions
- **AND** the draft intent remains visible until the user changes or clears it
