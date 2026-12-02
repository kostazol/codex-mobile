## ADDED Requirements

### Requirement: Silence-based recording completion
Recorded dictation SHALL continue while speech is present without a total-time
cutoff. It SHALL automatically stop only after sixty seconds of consecutive
measured near-silence, show that recording has stopped, and wait for explicit
Finish/Send/Cancel. Quiet speech SHALL reset the timer. Missing PCM SHALL NOT be
interpreted as silence. Audio SHALL use private temporary storage, bounded upload
parts and target-scoped cleanup. No partial transcript SHALL be inserted or sent.

#### Scenario: Long speech and pauses
- **WHEN** speech continues beyond one minute with pauses shorter than sixty seconds
- **THEN** capture and measured feedback continue until explicit finish or sixty seconds of continuous silence.

#### Scenario: Retrying a later transcription part
- **WHEN** a later part fails after earlier parts succeeded
- **THEN** explicit Retry retains successful text and stable IDs, without inserting partial text or inheriting failed send intent.

#### Scenario: Leaving retained audio
- **WHEN** capture is cancelled, the target changes or the process restarts
- **THEN** owned temporary audio is deleted and late results cannot reach another target.
