## ADDED Requirements

### Requirement: Original Remote history presentation
The native history SHALL use source-traced original presentation: right-aligned
user text bubbles, separate image grids, native selectable assistant text with
underlined links, a copy action and reversible disclosure of preceding work.

#### Scenario: Read a completed response
- **WHEN** a completed turn has contiguous work before its last assistant message
- **THEN** that work is initially collapsed behind a preceding-messages control,
  while the user message and final response remain visible, and expanding restores
  the original event order and individual actions without starting execution.

#### Scenario: Read work while it is running
- **WHEN** the turn is running or its completion is unknown
- **THEN** published commentary, tool and participant rows remain visible in order.

#### Scenario: View multiple images
- **WHEN** a user message includes several source-proven images
- **THEN** image tiles appear outside the text bubble in two columns and each opens
  its own authenticated preview; failed loads retain a usable retry destination.

#### Scenario: Follow or copy response text
- **WHEN** the user selects a supported HTTPS link or copies the response
- **THEN** the link opens its exact destination and copying preserves the response
  source text; rendering never executes HTML or turns arbitrary local paths into URLs.

#### Scenario: Read an imported user hyperlink
- **WHEN** a user message contains a Markdown HTTPS link and an encoded space
- **THEN** its bubble shows a single underlined link label and the decoded space,
  tapping opens the exact destination in either theme, and stored source text and
  literal code remain unchanged; unsupported URI schemes do not become actions.
