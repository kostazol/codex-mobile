## ADDED Requirements

### Requirement: Lazy active conversation groups
An advertised Desktop view SHALL return visible commentary and compact action
descriptors for active work. Closed bodies SHALL stay on the PC. Opening a group
SHALL load its ordered children; append SHALL preserve its disclosure key and
unchanged siblings without fetching closed groups. Current progress and pending
questions SHALL remain available independently of the grouped transcript.

#### Scenario: Follow active work without expanding it
- **WHEN** a running agent appends tools and published reasoning summaries
- **THEN** the phone receives updated group descriptors and a separate compact
  progress snapshot, without hidden command previews or reasoning headings.

#### Scenario: Expand, refresh, collapse and complete
- **WHEN** a reader expands a growing action group
- **THEN** only that body loads, changed references refresh only expanded rows,
  unchanged bodies remain reusable, tool outcomes stay in explicit details while
  questions/images stay distinct, and
  completion installs the completed hierarchy without duplicate event keys.
