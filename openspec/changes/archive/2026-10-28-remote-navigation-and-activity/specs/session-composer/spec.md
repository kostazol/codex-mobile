## MODIFIED Requirements

### Requirement: Supported composer catalog
The BFF SHALL expose actual supported model and plugin choices with explicit
capabilities; Android SHALL not represent unsupported actions as working controls.
New Android messages SHALL omit an explicit collaboration mode and inherit the
existing owner's mode. Legacy pending requests SHALL retain their exact payload.

#### Scenario: Select a model
- **WHEN** the user chooses an advertised model and supported options
- **THEN** those choices are retained for that chat and validated at submission.

#### Scenario: Upgrade with a saved Plan selection
- **WHEN** a user creates a new message after upgrading
- **THEN** the obsolete stored selection does not silently force a mode.

#### Scenario: Upgrade with an unresolved legacy request
- **WHEN** a pending request with an explicit mode is reviewed and retried
- **THEN** its operation ID and payload remain unchanged for durable deduplication.
