## ADDED Requirements

### Requirement: Durable mobile follow-up queue
New native messages SHALL default to a bounded PC-backed FIFO when the capability
is available. The UI SHALL identify it as the Mobile queue and offer inspection,
text editing, reordering, removal and explicit immediate sending. Mutations SHALL
use revisions and durable operation receipts. Existing Desktop queue state SHALL
never be replaced. Dispatch SHALL require an observed idle existing owner and
SHALL never replay a dispatch with an unknown outcome.

#### Scenario: Stop with queued follow-ups
- **WHEN** the user stops the turn from Mobile while follow-ups remain
- **THEN** that mobile queue is paused before interrupt dispatch and requires
  explicit Resume before delivering its remaining entries.

#### Scenario: Send two follow-ups during work
- **WHEN** the user submits two messages while the existing owner is working
- **THEN** both remain queued in order without being injected into the active turn.

#### Scenario: Lost queue response or restart
- **WHEN** an enqueue or edit acknowledgement is lost and the same operation retries
- **THEN** one mutation is retained and unknown dispatches are not sent again.

#### Scenario: Concurrent queue edit
- **WHEN** an edit refers to an obsolete queue revision
- **THEN** it is rejected without replacing a newer queue.

### Requirement: Current questions and local dismissal
Only provably pending questions in the current active turn SHALL be offered.
Skip SHALL persist the exact local dismissal; Close SHALL only hide the modal.
Question dictation SHALL edit that answer without changing the main draft or sending.

#### Scenario: Skip and reopen
- **WHEN** the user skips a question and the app refreshes or restarts
- **THEN** the same question does not reappear for that local account and chat.

#### Scenario: Dictate an answer
- **WHEN** recognition completes for an open question
- **THEN** the text remains editable in that exact answer until explicit submission.
