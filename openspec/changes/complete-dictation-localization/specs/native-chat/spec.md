## ADDED Requirements

### Requirement: System-language voice presentation
The native client SHALL select app-owned voice phase labels, recovery actions,
accessibility descriptions and presentation errors using Android resources and
the system locale, with complete English defaults and Russian alternatives.
Dynamic variables, conditional labels and interpolated descriptions SHALL remain
within the localization regression gate. Protocol sentinels and source/user/model/
plugin/transcript content SHALL retain their original values.

#### Scenario: Localized retained transcription recovery
- **WHEN** RU, EN or an unsupported locale records audio, observes a retryable transcription error and retries
- **THEN** descriptions and actions use Russian or default English consistently; retry retains PCM and operation identity, and retry/discard/dismiss preserve the independent draft without sending a message.

#### Scenario: Edit before inserting a retained transcript
- **WHEN** a returned transcript would exceed the editable draft limit and the user shortens the draft before retrying insertion
- **THEN** the localized insertion action uses the retained transcript without another transcription request, preserves exact source text and sends nothing.

### Requirement: Explicit private extraction exclusions
The client SHALL explicitly exclude private app storage from Android 12+ cloud
backup and device transfer, retaining the existing backup prohibition, no-backup/
cache placement, Keystore alias and signed-update data continuity.

#### Scenario: Inspect the installed extraction policy
- **WHEN** the distribution APK is inspected on supported Android versions
- **THEN** backup remains disabled and declared modern cloud/device extraction rules exclude app-owned private storage without deleting or migrating existing state.

### Requirement: Dynamic presentation regression admission
The localization gate SHALL check local Kotlin expression and variable label flows,
accessibility sinks and paired resource names, types, quantities and format arguments.
It SHALL inventory every main Kotlin input and fail on scanner/parser/coverage errors.
Native system-language journeys SHALL retain source content and existing actions.

#### Scenario: Detect a conditional or interpolated English label
- **WHEN** an app-owned literal reaches a native label or accessibility sink through a variable, conditional or template
- **THEN** the static gate rejects the local flow, while resource values and unchanged source content pass.

#### Scenario: Refuse incomplete analysis
- **WHEN** the scanner times out, cannot parse an input or omits a Kotlin file
- **THEN** localization admission fails without reporting a clean result or disabling an existing journey.

#### Scenario: Detect non-Latin app-owned text
- **WHEN** an app-owned Cyrillic or other Unicode-letter literal reaches a native label or accessibility sink
- **THEN** the gate rejects it while unchanged source values, resources and punctuation-only icons pass.
