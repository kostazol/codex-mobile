## ADDED Requirements

### Requirement: Source-ordered work timeline
The native conversation SHALL preserve source order between messages, tools and
subagent lifecycle events. Running commands SHALL be visible without expanding
completed work. Subagent events SHALL show the source task label and offer
navigation only to the proven child session.

#### Scenario: A child finishes between two comments
- **WHEN** source events contain a comment, a named child completion, another
  comment and a running command
- **THEN** the mobile timeline shows those entries in the same order with the
  child label and current command visible.

#### Scenario: Adjacent subagents report the same lifecycle event
- **WHEN** different linked children publish adjacent events of the same kind
  within one turn and disclosure
- **THEN** the native timeline SHALL show one line with distinct colored badges
  and a shared lifecycle label, with each child separately selectable
- **AND** messages, tool rows, disclosure boundaries and another event for the
  same child SHALL keep their source position.

#### Scenario: A long turn exceeds the initial event window
- **WHEN** earlier events exist outside the bounded initial timeline
- **THEN** the app offers explicit source-cursor paging and can open details for
  an older visible command without inventing omitted history.

### Requirement: Compact queued-message presentation
The queue SHALL render individual right-aligned compact pills above the composer
with a list glyph, bounded text and reachable overflow actions. The normal waiting
state SHALL NOT add a persistent full-width queue header or model/settings card.
Sending, failure, stale data and recovery SHALL remain distinguishable. A fallback
queue SHALL disclose its actual source instead of claiming native synchronization.

#### Scenario: A short queued message
- **WHEN** a current queued item contains short text
- **THEN** its pill wraps the content at the right edge, its overflow keeps a full
  touch target, and full text/settings/actions are available from that menu.

#### Scenario: Delete the last paused fallback item
- **WHEN** the last item is removed while the fallback queue is paused
- **THEN** Resume remains available without requiring another message to be added.
