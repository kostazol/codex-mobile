## ADDED Requirements

### Requirement: Explicit project navigation
The BFF SHALL expose authenticated bounded project metadata and filtered chat pages
using explicit source membership. Android SHALL offer projects and projectless
chats separately from its compact recent-chat switcher.

#### Scenario: Open a project with older chats
- **WHEN** a user selects a project not represented in the first recent page
- **THEN** the client loads that project's chats through a bounded server filter
  and can request subsequent pages without inventing membership from a directory.

#### Scenario: Project metadata is unavailable
- **WHEN** the source cannot supply explicit project metadata
- **THEN** the client shows an unavailable/retry state rather than an empty success.

### Requirement: Familiar composer and navigation
Android SHALL put device settings in full navigation, keep the conversation header
compact, expose named selected plugins and offer model/effort in a combined picker.
The same editable draft SHALL survive expanding/collapsing and opening menus.

#### Scenario: Select plugins while drafting
- **WHEN** a user searches and selects enabled plugins
- **THEN** selected names remain visible and individually removable without sending.

### Requirement: Visible source activity
Android SHALL display current source activity and expand available bounded per-turn
reasoning summaries/tool status, including explicit truncation and failures.
Historical detail absent from summary reads SHALL NOT be fabricated or claimed
as fully available.
The BFF MUST NOT expose raw private reasoning content or infer thoughts.

#### Scenario: Observe an active tool operation
- **WHEN** the existing owner reports activity and available items change
- **THEN** the visible chat updates source summaries/status without starting,
  resuming, acquiring ownership or marking that chat read.

#### Scenario: Activity transport fails
- **WHEN** refresh fails after activity was displayed
- **THEN** shown content remains available with an honest stale/unavailable state.
