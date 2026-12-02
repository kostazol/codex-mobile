## MODIFIED Requirements

### Requirement: Authenticated device boundary
The BFF SHALL require a valid device session for all private resources and SHALL
support one-use registration, short access expiry, permanent device refresh and immediate revocation. Pairing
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

#### Scenario: Long offline period or lost refresh response
- **WHEN** a paired phone returns after years offline or retries a lost refresh response after BFF restart
- **THEN** its unchanged device credential obtains short-lived access without new pairing.

#### Scenario: Recoverable authorization failure on Android
- **WHEN** refresh fails or a resource returns generic HTTP 401 without explicit revocation
- **THEN** Android retains the encrypted credential, draft and saved view, preserves the refresh operation and allows bounded retry.

#### Scenario: Legacy registration migration
- **WHEN** schema-1 state contains a non-revoked device past its former expiry
- **THEN** upgrade preserves its identity and credential hash with permanent validity, while revoked records remain revoked.
