## ADDED Requirements

### Requirement: Render linked answers once with separated question details
Android SHALL show an answer once inside its source question card when that
card belongs to the readable render plan and its exact identity, prompt and
answer match the structured source reply. The source transcript and native
response protocol SHALL remain unchanged.

#### Scenario: Replace a duplicate reply with its visible source card
- **WHEN** a loaded question card already displays the exact structured reply
- **THEN** the separate duplicate text bubble is absent, while source data and attachments remain available.

#### Scenario: Preserve a reply without its readable source card
- **WHEN** the source is missing, beyond an unread gap or in a closed group, or its identity/content is uncertain
- **THEN** the answer remains readable; ordinary identical text is not hidden and a partial batch retains unmatched answers.

#### Scenario: Open answered question details
- **WHEN** the user taps an answered question card
- **THEN** read-only details show separately labeled question/choices and answer paragraphs with a visible divider, including after relaunch, without sending another answer or changing drafts.