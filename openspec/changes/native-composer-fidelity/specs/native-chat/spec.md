## MODIFIED Requirements

### Requirement: Compact Remote conversation presentation
Android SHALL provide a black dark-theme conversation canvas, compact floating
navigation and readable assistant paragraphs. The entire bottom block SHALL keep
model and reasoning controls discoverable alongside the editor, attachment,
dictation, delivery and queue controls. Its layout SHALL adapt to keyboard and
draft expansion without obscuring the full send/stop touch target.

#### Scenario: Read with an empty draft
- **WHEN** the keyboard is hidden and no attachments or selected plugin chips need space
- **THEN** the composer remains compact, current model and effort are discoverable,
  and the current chat remains readable.

#### Scenario: Keyboard and queue compete for vertical space
- **WHEN** a long draft, attachments and queued follow-ups are visible with the IME
- **THEN** the queue is bounded and scrollable, model/effort remain reachable, and
  the entire send/stop target is visible above the keyboard.
