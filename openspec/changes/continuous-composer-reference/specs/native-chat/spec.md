## MODIFIED Requirements

### Requirement: Direct recorded dictation
Dictation SHALL capture microphone audio without requiring an Android speech
recognition provider. The native UI SHALL distinguish recording from transcription
and provide Cancel, Stop recording and an explicit Send arrow for the main draft.
Stop SHALL insert editable text without sending. Only the explicit Send arrow
SHALL request normal send/queue after successful transcription for the same target.
Question and queued-text-edit dictation SHALL remain insert-only.

#### Scenario: Microphone allowed but recognizer unavailable
- **WHEN** microphone access is granted and the phone recognition provider cannot run
- **THEN** the app can still capture bounded audio and request server transcription.

#### Scenario: Finish twice
- **WHEN** the user presses Stop recording repeatedly
- **THEN** capture stops once and only one transcription operation is initiated
- **AND** the resulting text is editable without sending a message.

#### Scenario: Explicit recording Send
- **WHEN** the user presses the recording Send arrow
- **THEN** one successful transcription is appended to the retained main draft
- **AND** one ordinary send/queue request preserves selected model, effort and attachments
- **AND** duplicate taps cannot start a second capture, transcription or send.

#### Scenario: Leave the dictation target
- **WHEN** the user cancels, closes the target editor, or changes chat, connection or account
- **THEN** recording resources and retained audio are released
- **AND** late text is neither inserted nor sent.

#### Scenario: Retry transcription
- **WHEN** transcription fails while the target remains current, including while the app is backgrounded
- **THEN** the draft remains intact and explicit Retry uses the same retained recording
- **AND** any earlier send intent is cleared, so successful Retry inserts editable text
- **AND** Discard releases it without starting another request.

#### Scenario: Rapidly restart capture
- **WHEN** a user cancels one recording and immediately starts another
- **THEN** the second capture waits until the previous microphone resource is released.

#### Scenario: Transcript exceeds remaining draft capacity
- **WHEN** the combined transcript and existing draft exceed the draft or answer limit
- **THEN** the original text remains unchanged and any send intent is cleared
- **AND** the transcript is retained in memory for insertion after shortening the draft
- **AND** insertion does not repeat transcription or send automatically.

#### Scenario: Record with an open keyboard
- **WHEN** recording begins from the focused main draft
- **THEN** a single recording strip replaces the visual editor and preserves the IME
- **AND** Cancel restores the same draft and editing selection.

#### Scenario: Speech continues beyond one minute
- **WHEN** measured audio contains speech during a recording longer than sixty seconds
- **THEN** capture and its measured waveform continue without an elapsed-time cutoff
- **AND** audio uses private temporary storage with bounded upload parts rather than growing heap usage.

#### Scenario: One full minute of continuous silence
- **WHEN** sixty seconds of consecutive measured near-silence follow the last non-silent audio
- **THEN** capture stops with a visible completed-recording notice and no automatic send
- **AND** quiet speech resets the silence interval and missing samples do not count as silence.

#### Scenario: Long recording transcription fails partway through
- **WHEN** a later bounded audio part fails transcription
- **THEN** the original draft stays unchanged and explicit Retry reuses successful part text and stable part IDs
- **AND** completion, cancellation or target change releases private audio and rejects late results.

## ADDED Requirements

### Requirement: Observable composer goal
The bottom block SHALL show the installed goal from authenticated observation,
with details on tap. It SHALL distinguish cached data from a current read, scope
the goal to its chat and clear it after confirmed removal.

#### Scenario: Goal removed or chat changed
- **WHEN** observation confirms no goal or selection changes
- **THEN** the current view shows only a goal belonging to its current chat and
  reflects confirmed absence.

### Requirement: Measured dictation feedback
Dictation waveform heights SHALL come from measured PCM samples. Quiet speech
SHALL appear above the silence floor. The app SHALL NOT synthesize speech
amplitude.

#### Scenario: Silence followed by quiet speech
- **WHEN** measured PCM changes from silence to quiet speech during recording
- **THEN** the visible strip responds to its amplitude
- **AND** a new recording starts with an empty signal history.
