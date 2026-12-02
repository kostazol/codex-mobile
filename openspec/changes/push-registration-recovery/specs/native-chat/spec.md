## MODIFIED Requirements

### Requirement: Focused navigation and notification UI contracts
Status/menu/subagent views and create/branch dialogs SHALL receive focused display
data and feature actions rather than a controller or private credentials. Push
settings SHALL separate Android permission/runtime wiring from its stateless
controls, preserving permanent host/device scope.

#### Scenario: Codex credentials change on the same paired host
- **WHEN** account epoch or access/refresh tokens change
- **THEN** public push binding remains the same host/device binding, while quota
  freshness and source capabilities are retained in their own UI projections.

#### Scenario: Notification recovery controls are rendered
- **WHEN** notification registration is pending, active or permission-disabled
- **THEN** narrow UI actions expose registration recovery only after a setup
  failure, server-confirmed registration loss or expiration of its verification
  window; healthy/pending states hide recovery, and Android permission failures
  lead to system settings without private session data.

## ADDED Requirements

### Requirement: Push registration recovery
While notification settings are resumed, Android SHALL read the current paired
server registration on entry and at most once per thirty-second polling cycle.
A failed status read SHALL preserve the last known registration and SHALL NOT
imply that a confirmed device needs re-enrollment. Test-send errors SHALL remain
separate from registration errors. Neither a status read nor a hidden recovery
action SHALL rotate notification keys or permanently paired credentials.

#### Scenario: A server-confirmed device loses its registration
- **WHEN** a fresh server status reports that a locally confirmed registration is inactive
- **THEN** settings show an explicit retry-setup action for the current pairing.

#### Scenario: A verification message is delayed
- **WHEN** registration is inactive within the ten-minute proof window plus the bounded PC request allowance
- **THEN** settings continue waiting without recovery; after expiry recovery becomes available.

#### Scenario: The owner retries a failed registration
- **WHEN** the owner invokes retry setup for a failed or expired current registration
- **THEN** Android requests a fresh notification key/proof and fences old queued intents, while preserving permanent pairing and seen-event deduplication.

#### Scenario: Registration works but status or test delivery fails
- **WHEN** registration remains confirmed and a status read or test-send fails
- **THEN** settings show the specific failure without offering re-registration; the test action remains separate.

