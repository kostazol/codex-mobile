## ADDED Requirements

### Requirement: Continuous history with a single top paging boundary
The native conversation SHALL show a contiguous source window with a single top
load/progress boundary. Failed reads SHALL share the conversation's single bottom
recovery surface, per the user's later 2026-11-01 correction. It SHALL NOT show older summaries across unloaded
events or place paging controls between readable messages. Button and actual
edge gesture SHALL request the nearest missing page, at most one per gesture.

#### Scenario: A long turn has missing earlier events
- **WHEN** the user loads earlier messages from the upper boundary
- **THEN** its missing event page is prepended before crossing into earlier turns.

#### Scenario: The source turn is complete
- **WHEN** the next older turn has no loaded event page
- **THEN** its page is requested from the same top control, before exposing its
  predecessors; older metadata is requested only after known gaps are filled.

#### Scenario: Swipe or retry at the top
- **WHEN** the user reaches the upper edge with a gesture or presses its button
- **THEN** at most one page per gesture is requested, the top shows progress, and
  a failure leaves readable messages intact with explicit retry in the one bottom
  recovery surface.

### Requirement: Safe anchored history prepending
Prepending SHALL preserve source identity, order and viewport anchor. Requests
SHALL remain bounded, authenticated, read-only and deduplicated, with guards
against replies from a previous selection. Errors SHALL preserve readable content.

#### Scenario: Navigation during a pending page
- **WHEN** a page completes after the selected chat changes
- **THEN** it cannot populate the new selection or change its reading position.

#### Scenario: A new tail arrives while older history is being read
- **WHEN** the next newer turn has no complete event page
- **THEN** the contiguous segment containing the reading anchor stays visible
  and an explicit latest action is offered without jumping across that gap.
