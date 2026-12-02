## ADDED Requirements

### Requirement: Bounded authenticated attachment inspection
The BFF SHALL serve media only for a verified source user-message attachment under
the requested thread, turn and item. It SHALL NOT accept arbitrary filesystem paths
or fetch remote URLs. The response SHALL require current device/account authority,
fit 8 MiB and remain unavailable after revocation or identity change.

#### Scenario: Wrong attachment identity
- **WHEN** a client changes the thread, turn, item or opaque attachment ID
- **THEN** a missing source match does not expose file bytes.

#### Scenario: Account changes during a read
- **WHEN** device authority is revoked or the account changes while bytes load
- **THEN** the old request cannot return private media under the new identity.

#### Scenario: Inspect an attachment
- **WHEN** an authorized client requests a proven image/file
- **THEN** only that bounded attachment is read, without resuming execution,
  changing Desktop selection or marking the conversation read.

### Requirement: Preserve submitted upload sources
The BFF SHALL retain an uploaded file referenced by an accepted or uncertain
submission at its existing path. Retained files SHALL count toward existing
storage bounds. Unsubmitted uploads and confirmed refusals SHALL retain their
ordinary twenty-four-hour expiry. Legacy submitted files SHALL be preserved only
with source evidence; the upgrade SHALL NOT silently expire proven attachments.

#### Scenario: Accepted upload ages past the draft expiry
- **WHEN** a submitted attachment is older than twenty-four hours
- **THEN** its source file remains available after maintenance and restart.

#### Scenario: Refused or unsubmitted upload expires
- **WHEN** an upload is unused or its only submission was definitively refused
- **THEN** ordinary expiry can remove it without affecting retained attachments.
