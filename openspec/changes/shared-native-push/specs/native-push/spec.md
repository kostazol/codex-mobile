## ADDED Requirements

### Requirement: Shared native delivery without per-user Firebase setup
The public APK SHALL use a maintainer-operated FCM relay. Customer BFFs SHALL NOT
receive Firebase sending credentials. The APK SHALL show native notifications
only after permission, authenticated pairing and confirmed push enrollment.

#### Scenario: New user enables notifications
- **WHEN** a paired user grants notification permission and enables delivery
- **THEN** registration completes using a delivered challenge without a Firebase console account.

### Requirement: Scoped authenticated enrollment and encrypted events
The relay SHALL verify signed requests, possession of the target FCM registration,
host binding, event limits and replay bounds before sending. Event content SHALL
be encrypted for the phone. It SHALL NOT expose an arbitrary notification endpoint.

#### Scenario: Caller claims another device token
- **WHEN** a caller cannot confirm the delivered registration challenge
- **THEN** the relay rejects notification sends to that token.

#### Scenario: Token rotates
- **WHEN** Android receives a replacement FCM token
- **THEN** the new token is confirmed without replacing permanent PC pairing.

#### Scenario: Delivery preference changes during enrollment or revocation
- **WHEN** the user changes the delivery preference while background work is in flight
- **THEN** the next reconciliation uses the last saved preference and the previous response cannot overwrite it.
- **AND** an unfinished revocation remains eligible for reconciliation after the application restarts.

### Requirement: Honest lifecycle and navigation
The PC SHALL observe working sessions independently of the phone's foreground
state. A successful completed turn or a new known input request SHALL produce a
bounded notification event. Missing state, reconnection baselines and interrupted
turns SHALL NOT be labelled completed. Tapping SHALL open only the matching paired
server and session and SHALL NOT navigate Desktop.

#### Scenario: Background receipt
- **WHEN** an enabled phone receives a valid unexpired encrypted event
- **THEN** Android shows a native notification and suppresses duplicate event IDs.

#### Scenario: Stale server or ciphertext
- **WHEN** a notification belongs to another pairing, was modified or expired
- **THEN** Android discards it without changing chats.

#### Scenario: Phone clock slightly behind the PC
- **WHEN** a valid event's remaining one-hour lifetime appears up to two minutes longer because the phone clock is behind
- **THEN** Android accepts the bounded skew, while still rejecting expired events and lifetimes beyond that bound.

### Requirement: Explicit deployment acceptance
The release SHALL distinguish local transport tests from live FCM and physical
device evidence. Push capability SHALL remain disabled without product relay
configuration. No Firebase secret SHALL appear in source, APK or logs.

#### Scenario: Unconfigured checkout
- **WHEN** public Firebase and relay settings are empty
- **THEN** the APK remains usable and displays notifications as unconfigured.
