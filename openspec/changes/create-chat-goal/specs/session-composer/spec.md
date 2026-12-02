## ADDED Requirements

### Requirement: Explicit goal creation
The client SHALL provide a Goal entry in the composer Plus menu even if no goal is set.
The 2026-11-01 user correction selects the existing message editor for goal input
instead of the previous chat-options entry and separate goal form.
A writable known-empty session SHALL advertise creation separately from existing
goal actions. Creation SHALL use the authenticated goal API with the current
empty-goal revision, explicit user origin and a durable operation ID.

#### Scenario: Set a goal in an empty chat
- **WHEN** the user enters an objective and presses Set goal
- **THEN** the goal becomes active with the current session settings, while the
  independent message draft, queue and attachments remain unchanged.

#### Scenario: Another client creates a goal first
- **WHEN** creation refers to an obsolete empty-goal revision
- **THEN** it cannot overwrite the newly existing goal and the entered text remains available for review.

#### Scenario: Missing transport handler or old backend
- **WHEN** goal creation is not advertised by the current connection
- **THEN** the goal screen offers readable state and its limitation without sending a prompt, taking over the writer or inventing capability support.
