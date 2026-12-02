## ADDED Requirements

### Requirement: System-language interface resources
App-owned visible labels and action descriptions SHALL use Android resources.
English SHALL be the default and Russian SHALL provide matching translations.
The application SHALL inherit Android's language selection without a forced locale.

#### Scenario: Russian system language
- **WHEN** Android selects Russian resources
- **THEN** the composer menu, plugin picker and shared interface labels use Russian while preserving the draft and all actions.

#### Scenario: Unsupported system language
- **WHEN** Android selects a language without a supported translation
- **THEN** the same interface consistently falls back to English.

### Requirement: Attachment-first add menu
The native add menu SHALL order Attach files, Goal, then Plugins, independently
of the selected locale. Other accepted send/stop choices SHALL remain available.

#### Scenario: Add an attachment before selecting goal intent
- **WHEN** the add menu opens
- **THEN** file picking precedes Goal and Plugins without changing the ordinary draft or queued messages.

### Requirement: Explicit unavailable goal continuation
An unavailable command connection SHALL explain where a user can continue or
change the goal. A blocked status alone SHALL NOT disable resume on a supported
connection. Ordinary-Desktop goal control acceptance SHALL remain open until
authenticated owner forwarding is proven without restart, navigation or takeover.

#### Scenario: Blocked Desktop-owned goal
- **WHEN** a blocked goal belongs to the current unsupported ordinary Desktop owner
- **THEN** its state remains visible with localized guidance to open Codex Desktop on the PC to resume/change the goal and an explicit current implementation limitation, and Mobile does not substitute a prompt or acquire the writer.

#### Scenario: Fork workaround is deferred
- **WHEN** the current unsupported connection cannot resume the goal
- **THEN** Mobile keeps the existing chat and goal, without a goal fork action or automatic replacement, until the user explicitly requests that fallback.
