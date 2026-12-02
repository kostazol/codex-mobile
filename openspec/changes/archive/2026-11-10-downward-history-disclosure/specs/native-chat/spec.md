## ADDED Requirements

### Requirement: Downward preceding-work disclosure
The native conversation SHALL place its preceding-work control before the work
it reveals. Expansion SHALL show those events below the control in source order,
before the final response. Expansion and collapse SHALL retain the clicked
control's viewport position subject to content boundaries, without tail-follow
scrolling, source mutation or implicit execution. Existing user/question boundaries,
stable keys, partial counts and saved expansion state SHALL remain intact.

#### Scenario: Expand work in a long conversation
- **WHEN** the user taps a visible collapsed preceding-work control
- **THEN** its first revealed event appears below that control, subsequent events
  retain source order, and the control stays at the same reading position.

#### Scenario: Collapse revealed work
- **WHEN** the user taps the expanded control
- **THEN** its work is hidden, the final response remains, and the control stays
  reachable at the reading position subject to content boundaries.
