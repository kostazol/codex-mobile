## ADDED Requirements

### Requirement: Explicit pending question interaction
The BFF SHALL expose bounded questions actually awaiting user input on the existing
owner. Android SHALL show a persistent entry point and native answer form. Submission
SHALL target the exact outstanding question and retain durable replay protection.

#### Scenario: Reply to a pending question
- **WHEN** a user selects an offered answer or enters supported free text and submits
- **THEN** the existing owner receives that question reply exactly once and Android
  reflects its acknowledgement without creating an ordinary chat message.

#### Scenario: Question changes before submission
- **WHEN** a pending question has already been answered or replaced
- **THEN** submission cannot answer a different question and the client refreshes the
  current state while retaining an understandable outcome.

### Requirement: Honest command rejection
Confirmed owner rejection SHALL be distinguishable from an unknown transport outcome.
The BFF MUST preserve uncertain operation records and MUST NOT silently redispatch them.

#### Scenario: Owner rejects a command
- **WHEN** the owner returns a confirmed error before accepting a message
- **THEN** Android receives an actionable rejection and retains the draft, rather
  than forcing repeated delivery-review confirmations for that known rejection.
