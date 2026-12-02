## ADDED Requirements

### Requirement: Consistent chat options
The native chat overflow menu SHALL use the same leading-icon slot, label style
and row padding for status, New chat, Subagents and refresh. The creation label
SHALL be New chat while retaining current-project membership and capability guards.
Subagents SHALL have an independent outline robot icon.

#### Scenario: Identify quota at a glance
- **WHEN** current quota is available in the chat menu
- **THEN** its icon shows the smallest remaining balance from the summarized windows in four quarters, one quarter per started 25 percent
- **AND** zero is empty, unavailable quota is explicitly unknown, and the menu text retains exact balances without reset text or context usage; reset countdowns belong in details.

#### Scenario: Use an existing menu action
- **WHEN** the user opens status details, creates a project chat, opens Subagents or refreshes
- **THEN** the existing action, draft isolation and scope protections remain available with aligned icons and readable large-font labels.
