## ADDED Requirements

### Requirement: Inspect individual activity on demand
Completed and running tool activity SHALL initially use compact rows. Explicitly
opening a row SHALL request only that tool's bounded command and readable output,
with actual status, copy controls and honest missing-source or truncation state.
The detail response SHALL fit 64 KiB. Arbitrary tool arguments and raw reasoning
SHALL NOT be projected. Android SHALL keep at most four details in memory for
60 seconds and SHALL NOT persist tool outputs in saved state.

#### Scenario: Open a terminal command
- **WHEN** the user expands a tool row inside the Activity group
- **THEN** the app requests its exact chat, turn and item identity, renders the
  available command and output in bounded scroll areas, and offers copying.

#### Scenario: Switch chats while detail is loading
- **WHEN** a detail request completes after the user changes chat or account
- **THEN** it does not appear in the new chat or repopulate a cleared cache.

### Requirement: Compact Remote conversation presentation
Android SHALL provide a black dark-theme conversation canvas, compact floating
navigation, readable assistant paragraphs and a single-row idle composer. Context
choices SHALL remain reachable without a permanently expanded model control row.

#### Scenario: Read with an empty draft
- **WHEN** the keyboard is hidden and no attachments or selected plugin chips need space
- **THEN** the composer uses a compact pill and the current chat remains readable.

### Requirement: Multiple explicit file selection
The document picker SHALL permit several files in one selection. Existing count,
byte, upload and identity limits SHALL apply to the entire selected batch.

#### Scenario: Select two files at once
- **WHEN** the user confirms two eligible documents in one picker interaction
- **THEN** both appear in the intended draft and upload through the existing
  authenticated path without automatically sending a message.

### Requirement: Actionable dictation recovery
Native dictation SHALL select an available recognition provider deliberately and
distinguish permission, language, provider, network and no-speech failures.

#### Scenario: Recognition provider cannot handle speech
- **WHEN** the provider reports a supported failure category
- **THEN** the app preserves the draft, releases recording resources and offers an
  understandable local recovery action without replaying or sending audio silently.
