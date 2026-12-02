## ADDED Requirements

### Requirement: Optional direct mobile socket
The portable C# server SHALL default to loopback-only hosting. An explicitly
configured extra unicast listener SHALL admit only configured immediate peers,
using actual local/remote socket addresses rather than forwarding headers.
Windows Bridge and direct console hosting SHALL use the same implementation.

#### Scenario: Enrolled phone through a trusted HTTPS edge
- **WHEN** the router forwards a mobile request to the configured interface
- **THEN** existing mobile Bearer authentication and source/operation fences apply.
- **AND** pairing, refresh, conditional reads and revocation retain their behavior.

#### Scenario: External administrative or forged-peer request
- **WHEN** a non-loopback caller targets a PC administrative path, spoofs forwarding
  headers, or arrives from an unconfigured peer/interface
- **THEN** the server returns404 before the administrative/source handler runs.
- **AND** PC administration still requires both socket ends on loopback and the
  existing PC credential; mobile requests do not carry web cookies or PC headers.
