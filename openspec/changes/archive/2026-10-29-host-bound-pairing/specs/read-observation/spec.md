## MODIFIED Requirements

### Requirement: Authenticated device boundary
The BFF SHALL require a valid device session for all private resources and SHALL
support one-use registration, expiry, refresh and immediate revocation. Pairing
SHALL authorize the PC host independently of the current Codex account; source
changes SHALL NOT delete credentials, change their scope or replay operations.

#### Scenario: Unauthenticated access
- **WHEN** a caller requests private data without a valid device token
- **THEN** no private content is returned and the request fails with HTTP 401.

#### Scenario: Revoked device
- **WHEN** a paired device is explicitly revoked on the PC
- **THEN** its access and refresh requests fail and Android clears private state.

#### Scenario: Source changes or BFF restarts
- **WHEN** the signed-in Codex source changes while running or before startup
- **THEN** existing pairing, refresh credentials and receipts remain valid,
  source caches are invalidated and saved mobile queue rows are paused.

#### Scenario: Source changes during automatic dispatch selection
- **WHEN** a queue worker already selected a row before detecting a source change
- **THEN** it rechecks the persisted pause before dispatch and retains the row.

### Requirement: Bounded authenticated attachment inspection
The BFF SHALL serve media only for a verified source user-message attachment under
the requested thread, turn and item. It SHALL NOT accept arbitrary filesystem paths
or fetch remote URLs. The response SHALL require a current device session, fit
8 MiB and validate that the source did not change while the request was pending.

#### Scenario: Wrong attachment identity
- **WHEN** a client changes the thread, turn, item or opaque attachment ID
- **THEN** a missing source match does not expose file bytes.

#### Scenario: Account changes during a read
- **WHEN** the native account changes while attachment bytes load
- **THEN** the pending response returns 409 source_changed without those bytes,
  and the existing device pairing remains valid for a fresh request.

#### Scenario: Device revoked during a read
- **WHEN** device access is revoked while bytes load
- **THEN** the request returns 401 without private media.

#### Scenario: Inspect an attachment
- **WHEN** an authorized client requests a proven image/file
- **THEN** only that bounded attachment is read, without resuming execution,
  changing Desktop selection or marking the conversation read.
