## ADDED Requirements

### Requirement: Question request and answer history
History SHALL preserve source question identities and choices. A source question
SHALL appear as a native card that opens the exact currently pending form.
Confirmed answers SHALL appear as readable user content and remain linked to the
question. Transport wrappers and arrays SHALL NOT appear as ordinary answer text.
Historical cards SHALL NOT authorize resubmission of answered or stale questions.

#### Scenario: User answers from history
- **WHEN** a user taps a currently pending question card and explicitly submits an answer
- **THEN** the exact question receives the authenticated reply and the history reflects its readable answer.

#### Scenario: Desktop answers multiple questions
- **WHEN** an accepted native receipt contains a batch of question answers
- **THEN** each answer retains its source identity and readable text without showing the envelope.

#### Scenario: Skip and explicit reopen
- **WHEN** the user skips a question and later explicitly taps its pending history card
- **THEN** the form reopens with its draft; refresh alone does not undo the dismissal.

#### Scenario: Old saved history
- **WHEN** an older cached user message contains a valid native reply envelope
- **THEN** display shows the answer without modifying the stored source, and an online refresh requests the current projection.

#### Scenario: Literal or malformed example
- **WHEN** ordinary prose or code includes an example or malformed question envelope
- **THEN** the text remains literal and cannot become a pending form.

#### Scenario: Answer acknowledgement precedes persistence
- **WHEN** an exact answer is accepted while the source transcript has not yet persisted it
- **THEN** the scoped acknowledgement keeps the question answered and prevents accidental duplicate submission.
