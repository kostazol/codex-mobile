## ADDED Requirements

### Requirement: Voice question completion preserves explicit review
Stopping a question recording SHALL only insert its transcript into that exact
answer draft. The question SHALL remain open for correction and additional voice
recordings until an explicit answer/skip/close action or source-authoritative
resolution. Completion SHALL NOT place Send or Skip into the former Stop touch
area. A refused stale Skip callback SHALL neither cancel audio nor close the form.

#### Scenario: Stop and repeat a touch after transcription
- **WHEN** a user stops recording and touches the same screen area again after text insertion
- **THEN** the answer remains editable in the same question, no reply or dismissal is produced and the main draft/selected choice remain unchanged.

#### Scenario: Edit and dictate more
- **WHEN** the user edits the inserted text and records another answer fragment
- **THEN** the new transcript appends to the current answer without restoring old text or submitting it.

#### Scenario: A retained Skip callback arrives during recording work
- **WHEN** an earlier enabled Skip callback runs during starting, recording, finishing or transcription
- **THEN** it is rejected without cancelling audio or closing/advancing the question; explicit Skip is available after recording review.
