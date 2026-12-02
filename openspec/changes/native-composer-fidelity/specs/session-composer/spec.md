## ADDED Requirements

### Requirement: Foreground Desktop settings recovery
A selected Desktop chat SHALL obtain its actual bounded settings snapshot even
when the background observer cache is full or a stream revision gap invalidated
the cached snapshot. Concurrent foreground reads SHALL share recovery, healthy
reads SHALL reuse their snapshot, and source/owner cancellation guards SHALL
remain valid. Recovery SHALL NOT resume execution, submit a message, change
settings, invent collaboration defaults, or replay a saved command.

#### Scenario: Select a chat after thirty-two background interests
- **WHEN** the bounded observer already contains thirty-two other chats
- **THEN** a cold interest yields to the selected chat, the observer remains
  bounded, and queue preparation receives its actual collaboration settings.

#### Scenario: First read precedes the initial snapshot or follows a revision gap
- **WHEN** a selected chat has no accepted settings snapshot
- **THEN** a bounded serialized read-only refresh waits for the real snapshot,
  preserves its mode and instructions, and admits no command for a changed owner.

#### Scenario: An earlier message has an uncertain saved outcome
- **WHEN** settings recover while Android retains a previous uncertain command
- **THEN** no message is automatically resent or reclassified; its existing
  explicit review and independent draft remain intact.

### Requirement: Bounded sequential command acknowledgements
Authenticated command routes and Android command clients SHALL allow bounded
sequential owner settings and dispatch acknowledgements beyond ordinary read
budgets. Ordinary observation, body limits and authorization SHALL retain their
existing bounds. A timeout SHALL preserve the original operation without replay.

#### Scenario: Successful owner acknowledgement exceeds observation timeout
- **WHEN** sequential owner operations succeed after the ordinary read deadline
- **THEN** the command-specific budget can receive their acknowledgement, and
  repeated receipt reads do not dispatch a second command.

#### Scenario: Proxy has a shorter configured timeout
- **WHEN** an existing reverse proxy imposes a shorter deadline than the command client
- **THEN** the deployment limit is documented; no APK claim implies that an
  external proxy was automatically changed or the command was not delivered.

### Requirement: Compact pending-message interactions
Queued messages SHALL appear as bounded, scrollable compact rows above the editor
without a count-toggle. Each row SHALL expose only supported safe contextual
actions in verified source order. The separate Mobile queue SHALL retain its
source identity until shared cache refresh and immediate delivery are verified.

#### Scenario: Open pending reply actions
- **WHEN** the row action menu opens
- **THEN** supported actions appear in order: edit, immediate steering or sending,
  retry or resume, move up, move down, cancel.

#### Scenario: Edit an existing queued message
- **WHEN** the user edits a row and saves or cancels
- **THEN** its text is edited in the main composer, saving updates only that row,
  its files and settings are preserved, the independent draft is restored after
  save or cancel, and stale revisions cannot overwrite newer queue contents.

#### Scenario: Dictation while editing a queued message
- **WHEN** transcription completes for a queued-message editor
- **THEN** text is inserted only into that exact editor without sending; cancelling
  editing or switching chat cannot redirect the result into another draft.

#### Scenario: Queue with uncertain delivery
- **WHEN** a row has an unconfirmed dispatch outcome
- **THEN** it cannot be immediately resent or silently deleted as if unsent;
  review and allowed recovery remain explicit.

#### Scenario: Queue under the keyboard
- **WHEN** several rows are present with the keyboard visible
- **THEN** queue rows remain scrollable and the complete send/stop target and
  model control remain reachable above the keyboard.

### Requirement: Independent model and plugin availability
Failure to load plugins SHALL NOT suppress a successfully loaded model catalog.
Plugin unavailability SHALL be explicit. Selected plugin references SHALL remain
visible and removable; they SHALL NOT be silently discarded during a refresh.

#### Scenario: Plugins unavailable while models succeed
- **WHEN** model discovery succeeds and plugin discovery fails or times out
- **THEN** model and reasoning selection remain available, plugin-free sending
  remains possible if the owner allows it, and selected unavailable plugins cause
  an actionable refusal before owner dispatch.

### Requirement: Discoverable current model and effort
The native composer SHALL expose current model and reasoning effort directly
and permit supported changes without traversing attachment controls. The selected
effort SHALL remain reachable with a long model catalog and reflect supported
values for the chosen model.

#### Scenario: Change model and effort before queued sending
- **WHEN** the user selects an available model and effort then queues a message
- **THEN** the displayed selection and queued request preserve those values and
  the request does not silently inherit a different model or effort.

### Requirement: Owner-resolved model and effort
For new mode-omitted messages, the BFF SHALL preserve the existing owner's mode,
custom instructions and permissions while applying the selected model and effort.
If an inherited collaboration mode overrides top-level request values, the BFF
SHALL use the audited conditional owner settings operation and verify its result
before message dispatch. It SHALL NOT reconstruct a default mode or expose private
instructions to the phone. Legacy pending explicit-mode requests remain unchanged.

#### Scenario: Select a model different from the inherited mode
- **WHEN** a new message selects a different advertised model or supported effort
- **THEN** the owner-resolved mode retains its kind and custom instructions while
  the selected model and effort are applied before dispatch.

#### Scenario: Settings conflict or unknown acknowledgement
- **WHEN** settings changed concurrently, the owner changed, or the settings ACK is unknown
- **THEN** no subsequent message dispatch occurs; a known refusal retains the draft
  and an unknown result retains the existing operation without automatic replay.

#### Scenario: Desktop changes settings after verification
- **WHEN** Desktop changes settings after the BFF verified its update but before dispatch
- **THEN** the client does not claim an atomic settings-and-send guarantee; this
  source protocol limitation remains explicit in the integration evidence.
