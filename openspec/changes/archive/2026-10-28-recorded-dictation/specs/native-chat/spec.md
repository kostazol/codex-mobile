## ADDED Requirements

### Requirement: Direct recorded dictation
Dictation SHALL capture microphone audio without requiring an Android speech
recognition provider. The native UI SHALL distinguish recording from transcription,
offer explicit Finish and Cancel, and insert the result into the original editable
draft or question answer without sending a message.

#### Scenario: Microphone allowed but recognizer unavailable
- **WHEN** microphone access is granted and the phone recognition provider cannot run
- **THEN** the app can still capture bounded audio and request server transcription.

#### Scenario: Finish twice
- **WHEN** the user presses Finish repeatedly
- **THEN** capture stops once and only one transcription operation is initiated.

#### Scenario: Leave the dictation target
- **WHEN** the user cancels, closes its question, changes chat/account or backgrounds the app
- **THEN** recording resources and retained audio are released and late text is not inserted.

#### Scenario: Retry transcription
- **WHEN** transcription fails while the target remains open
- **THEN** the draft remains intact and explicit Retry uses the same retained recording,
  while Discard releases it without starting another request.

#### Scenario: Rapidly restart capture
- **WHEN** a user cancels one recording and immediately starts another
- **THEN** the second capture waits until the previous microphone resource is released.

#### Scenario: Transcript exceeds remaining draft capacity
- **WHEN** the combined transcript and existing draft exceed the draft or answer limit
- **THEN** the original text remains unchanged, the transcript is retained in memory,
  and the user can shorten the draft and insert it without another transcription call.

## MODIFIED Requirements

### Requirement: Actionable dictation recovery
Native dictation SHALL distinguish microphone permission, capture availability,
server capability and transcription failures while preserving the editable draft.
It SHALL not require a configured Android speech recognition provider.

#### Scenario: Recognition provider cannot handle speech
- **WHEN** an Android recognition provider is missing or cannot run
- **THEN** direct microphone capture and server transcription remain available,
  subject to microphone permission, capture support and an authorized server.

#### Scenario: Transcription cannot finish
- **WHEN** the server fails to transcribe a completed recording
- **THEN** the app preserves the draft, releases the microphone and offers explicit
  Retry of the retained recording or Discard without silently replaying audio.
