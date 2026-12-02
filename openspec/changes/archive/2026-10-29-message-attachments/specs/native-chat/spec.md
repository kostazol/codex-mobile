## ADDED Requirements

### Requirement: Source-linked message attachments
Mobile SHALL show the actual user text and source-proven attachment cards for
messages sent from Desktop and Mobile. Images SHALL have bounded native previews;
files SHALL have an explicit Open action. Generated transport wrappers SHALL NOT
be presented as the request when their matching attachment structure is verified.

#### Scenario: Desktop clipboard image and short request
- **WHEN** a user message contains a verified file wrapper, a local image part and
  the user's short request
- **THEN** Mobile shows that request and an image card, without generated headings
  or a raw PC path in the bubble.

#### Scenario: Literal Markdown resembles a file wrapper
- **WHEN** the user writes similar headings without matching attachment evidence
- **THEN** their text remains unchanged.

#### Scenario: Source file is unavailable
- **WHEN** the selected source attachment is missing or exceeds the read budget
- **THEN** its card remains visible and reports the specific unavailable state.

#### Scenario: Upgrade a saved text-only projection
- **WHEN** an older APK persisted a revision without attachment metadata
- **THEN** the new APK preserves readable offline text and requests fresh metadata
  before trusting that revision.
